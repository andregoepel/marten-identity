using AndreGoepel.Marten.Identity.IntegrationTests.Infrastructure;
using AndreGoepel.Marten.Identity.Roles;
using AndreGoepel.Marten.Identity.Roles.Events;
using AndreGoepel.Marten.Identity.Users;
using AndreGoepel.Marten.Identity.Users.Events;
using Marten;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using RoleNames = AndreGoepel.Marten.Identity.Roles.Roles;

namespace AndreGoepel.Marten.Identity.IntegrationTests.Users;

[Collection(IntegrationCollection.Name)]
public sealed class UserStoreTests(MartenFixture fixture) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync(Ct);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    #region CreateAsync / UpdateAsync

    [Fact]
    public async Task CreateAsync_PersistsUser_ProjectionWritesDocument()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();

        // Act
        var result = await store.CreateAsync(user, Ct);

        // Assert
        Assert.True(result.Succeeded);
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.NotNull(persisted);
        Assert.Equal("alice@example.com", persisted.Email);
        Assert.False(persisted.Deleted);
    }

    [Fact]
    public async Task UpdateAsync_PhoneNumberChanged_PersistsValue()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        // Act
        user.PhoneNumber = "+49 123 4567890";
        var result = await store.UpdateAsync(user, Ct);

        // Assert
        Assert.True(result.Succeeded);
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.Equal("+49 123 4567890", persisted!.PhoneNumber);

        // Fine-grained event since v2.0.0 (#138): a single-field change appends exactly
        // that field's event, not a full-state UserUpdated.
        var stream = await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct);
        var changed = Assert.Single(stream.Select(e => e.Data).OfType<PhoneNumberChanged>());
        Assert.Equal("+49 123 4567890", changed.PhoneNumber);
    }

    [Fact]
    public async Task UpdateAsync_NoChange_DoesNotAppendSecondEvent()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        // Act
        var result = await store.UpdateAsync(user, Ct);

        // Assert
        Assert.True(result.Succeeded);
        await using var session = fixture.Store.QuerySession();
        var stream = await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct);
        var created = Assert.Single(stream);
        Assert.IsType<UserCreated>(created.Data);
        Assert.DoesNotContain(stream, e => e.Data is IUserAuditedEvent);
    }

    [Fact]
    public async Task UpdateAsync_EmailChanged_AppendsEmailChangedOnly()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        // Act
        user.Email = "changed@example.com";
        var result = await store.UpdateAsync(user, Ct);

        // Assert
        Assert.True(result.Succeeded);
        await using var session = fixture.Store.QuerySession();
        var stream = await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct);
        Assert.Equal(2, stream.Count);
        var emailChanged = Assert.IsType<EmailChanged>(stream[1].Data);
        Assert.Equal("changed@example.com", emailChanged.Email);
    }

    [Fact]
    public async Task UpdateAsync_PasswordAndStampChanged_AppendsPasswordChangedAndSecurityStampRotated()
    {
        // Mirrors what UserManager.ChangePasswordAsync does under the hood: the hash and
        // the security stamp rotate together in one UpdateAsync call, but each field gets
        // its own event (#138) rather than one full-state UserUpdated.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        // Act
        user.PasswordHash = "new-hash";
        user.SecurityStamp = "new-stamp";
        var result = await store.UpdateAsync(user, Ct);

        // Assert
        Assert.True(result.Succeeded);
        await using var session = fixture.Store.QuerySession();
        var stream = await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct);
        var appended = stream.Skip(1).Select(e => e.Data).ToList();
        Assert.Equal(2, appended.Count);
        Assert.Contains(appended, e => e is PasswordChanged { PasswordHash: "new-hash" });
        Assert.Contains(appended, e => e is SecurityStampRotated { SecurityStamp: "new-stamp" });
    }

    [Fact]
    public async Task UpdateAsync_NeverAppendsUserUpdated()
    {
        // The assurance downstream subscribers rely on (#138): no matter how many fields
        // an update touches, across however many calls, it never appends UserUpdated.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        // Act
        user.Email = "changed@example.com";
        user.UserName = "changed";
        user.PhoneNumber = "+49 555 0000";
        user.PasswordHash = "changed-hash";
        user.SecurityStamp = "changed-stamp";
        user.TwoFactorEnabled = true;
        user.AuthenticatorKey = "auth-key";
        user.RecoveryCodes = "codes";
        Assert.True((await store.UpdateAsync(user, Ct)).Succeeded);

        user.Deletable = false;
        user.LockoutEnabled = false;
        Assert.True((await store.UpdateAsync(user, Ct)).Succeeded);

        // Assert
        await using var session = fixture.Store.QuerySession();
        var stream = await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct);
        Assert.DoesNotContain(stream, e => e.Data is UserUpdated);
    }

    #endregion

    #region Lockout enablement (brute-force protection)

    [Fact]
    public async Task CreateAsync_EnablesLockout_ByDefault()
    {
        // Regression for: new users were created with LockoutEnabled = false,
        // which silently disabled brute-force lockout despite lockoutOnFailure.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();

        // Act
        await store.CreateAsync(user, Ct);

        // Assert
        Assert.True(user.LockoutEnabled);
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.True(persisted!.LockoutEnabled);
        Assert.True(await store.GetLockoutEnabledAsync(persisted, Ct));
    }

    [Fact]
    public async Task UpdateAsync_RootUser_StaysNonDeletable()
    {
        // #41 domain-layer invariant: a generic update must not be able to flip the
        // root user to Deletable (a precursor to deleting the admin anchor).
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        user.RootUser = true;
        user.Deletable = false;
        await store.CreateAsync(user, Ct);

        // Act — attempt to make it deletable (with another change so it is not a no-op)
        var loaded = await store.FindByIdAsync(user.Id, Ct);
        loaded!.Deletable = true;
        loaded.PhoneNumber = "+49 100 200300";
        await store.UpdateAsync(loaded, Ct);

        // Assert
        var reloaded = await store.FindByIdAsync(user.Id, Ct);
        Assert.False(reloaded!.Deletable);
    }

    [Fact]
    public async Task CreateAsync_RootUser_IsSubjectToLockout()
    {
        // MID-7: the root admin must NOT be exempt from lockout. It is created with
        // LockoutEnabled = true (honouring the host policy), the single flag that
        // UserManager.IsLockedOutAsync gates on for BOTH the password and the TOTP/2FA
        // sign-in paths. Lockout is temporary, so it self-heals and cannot permanently
        // orphan administration.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        user.RootUser = true;

        // Act
        await store.CreateAsync(user, Ct);

        // Assert
        Assert.True(user.LockoutEnabled);
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.True(persisted!.RootUser);
        Assert.True(persisted.LockoutEnabled);
        Assert.True(await store.GetLockoutEnabledAsync(persisted, Ct));
    }

    [Fact]
    public async Task CreateAsync_RootUser_FollowsAllowedForNewUsersPolicy()
    {
        // Root is no longer special-cased: when the host disables lockout for new users,
        // root follows the same policy as any other account (no hidden exemption).
        // Arrange
        var options = new IdentityOptions();
        options.Lockout.AllowedForNewUsers = false;
        var store = UserStoreTestHelpers.BuildStore(fixture.Store, identityOptions: options);
        var user = UserStoreTestHelpers.NewUser();
        user.RootUser = true;

        // Act
        await store.CreateAsync(user, Ct);

        // Assert
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.False(persisted!.LockoutEnabled);
    }

    [Fact]
    public async Task CreateAsync_RootUser_IsAutomaticallyAdministrator()
    {
        // The root user is always an administrator — the store assigns the role on
        // creation so the frontend cannot create a root account without admin authority.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        user.RootUser = true;

        // Act
        var result = await store.CreateAsync(user, Ct);

        // Assert — root holds Administrator and exactly one such role exists
        Assert.True(result.Succeeded);
        var root = await store.FindByIdAsync(user.Id, Ct);
        Assert.Contains(RoleNames.Administrator, await store.GetRolesAsync(root!, Ct));
        Assert.Equal(1, await CountAdministratorRolesAsync());
    }

    [Fact]
    public async Task CreateAsync_RootUser_ReusesExistingAdministratorRole()
    {
        // If the Administrator role already exists, the root assignment reuses it
        // rather than creating a duplicate.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        await SeedRoleAsync(RoleNames.Administrator);
        var user = UserStoreTestHelpers.NewUser();
        user.RootUser = true;

        // Act
        await store.CreateAsync(user, Ct);

        // Assert
        var root = await store.FindByIdAsync(user.Id, Ct);
        Assert.Contains(RoleNames.Administrator, await store.GetRolesAsync(root!, Ct));
        Assert.Equal(1, await CountAdministratorRolesAsync());
    }

    [Fact]
    public async Task CreateAsync_RootUser_IsNonDeletable()
    {
        // #41 domain-layer invariant: the root user must be created non-deletable so the
        // admin anchor can never be removed. User.Deletable defaults to true, so a host
        // that sets RootUser but leaves Deletable at its default must NOT mint a deletable
        // root — CreateAsync forces it, mirroring the UpdateAsync guard.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        user.RootUser = true; // Deletable intentionally left at its default (true)

        // Act
        var result = await store.CreateAsync(user, Ct);

        // Assert
        Assert.True(result.Succeeded);
        Assert.False(user.Deletable);
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.False(persisted!.Deletable);
    }

    [Fact]
    public async Task CreateAsync_RootUser_HardensExistingDeletableAdministratorRole()
    {
        // If a host created the Administrator role manually first, it is deletable by
        // default. Assigning the root user must harden it to non-deletable so the role
        // that anchors administration can never be removed (#41).
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        await SeedRoleAsync(RoleNames.Administrator); // RoleCreated defaults Deletable = true
        var user = UserStoreTestHelpers.NewUser();
        user.RootUser = true;

        // Act
        await store.CreateAsync(user, Ct);

        // Assert
        var normalizedName = RoleNames.Administrator.ToUpperInvariant();
        await using var session = fixture.Store.QuerySession();
        var role = await session
            .Query<Role>()
            .SingleAsync(r => r.NormalizedName == normalizedName, Ct);
        Assert.False(role.Deletable);
    }

    [Fact]
    public async Task CreateAsync_SecondRootUser_IsRejected()
    {
        // Safeguard: only one root user may ever exist.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var first = UserStoreTestHelpers.NewUser("root1@example.com");
        first.RootUser = true;
        Assert.True((await store.CreateAsync(first, Ct)).Succeeded);

        var second = UserStoreTestHelpers.NewUser("root2@example.com");
        second.RootUser = true;

        // Act
        var result = await store.CreateAsync(second, Ct);

        // Assert — rejected and not persisted
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == "RootUserAlreadyExists");
        await using var session = fixture.Store.QuerySession();
        Assert.Null(await session.LoadAsync<User>(second.UserId.Value, Ct));
    }

    [Fact]
    public async Task CreateAsync_AllowedForNewUsersFalse_DisablesLockout()
    {
        // Arrange
        var options = new IdentityOptions();
        options.Lockout.AllowedForNewUsers = false;
        var store = UserStoreTestHelpers.BuildStore(fixture.Store, identityOptions: options);
        var user = UserStoreTestHelpers.NewUser();

        // Act
        await store.CreateAsync(user, Ct);

        // Assert
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.False(persisted!.LockoutEnabled);
    }

    [Fact]
    public async Task IncrementAccessFailedCount_Concurrent_AccumulatesWithoutLostUpdates()
    {
        // Regression for #22: lockout state is event-sourced with no optimistic
        // concurrency, so N parallel failed logins each read AccessFailedCount = 0,
        // computed 1, and wrote 1 (last-writer-wins) — the counter never accumulated
        // and the lockout threshold was never reached, defeating brute-force
        // protection. The increment must serialize on the stream and accumulate.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        const int attempts = 25;

        // Act — fire concurrent increments, each from its own freshly loaded snapshot
        // (as independent login requests would).
        await Task.WhenAll(
            Enumerable
                .Range(0, attempts)
                .Select(async _ =>
                {
                    await using var session = fixture.Store.QuerySession();
                    var snapshot = await session.LoadAsync<User>(user.UserId.Value, Ct);
                    await store.IncrementAccessFailedCountAsync(snapshot!, Ct);
                })
        );

        // Assert
        await using var verify = fixture.Store.QuerySession();
        var persisted = await verify.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.Equal(attempts, persisted!.AccessFailedCount);
    }

    [Fact]
    public async Task ResetAccessFailedCount_AfterFailedAttempts_PersistsZero()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await store.IncrementAccessFailedCountAsync(user, Ct);
        await store.IncrementAccessFailedCountAsync(user, Ct);

        // Act
        await store.ResetAccessFailedCountAsync(user, Ct);

        // Assert
        Assert.Equal(0, user.AccessFailedCount);
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.Equal(0, persisted!.AccessFailedCount);
    }

    [Fact]
    public async Task SetLockoutEndDate_AfterFailedAttempt_PersistsEndDateAndPreservesCounter()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await store.IncrementAccessFailedCountAsync(user, Ct);
        var lockoutEnd = DateTimeOffset.UtcNow.AddMinutes(15);

        // Act
        await store.SetLockoutEndDateAsync(user, lockoutEnd, Ct);

        // Assert — lockout window persisted, counter untouched.
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.Equal(1, persisted!.AccessFailedCount);
        Assert.NotNull(persisted.LockoutEnd);
        Assert.Equal(
            lockoutEnd.ToUnixTimeSeconds(),
            persisted.LockoutEnd!.Value.ToUnixTimeSeconds()
        );
    }

    [Fact]
    public async Task UpdateAsync_StaleSnapshotWithConcurrentIncrements_PreservesLockoutState()
    {
        // Regression for #22: a stale snapshot flowing through the generic update
        // path must not clobber lockout state that advanced in the meantime.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        // A second actor records several failed logins after `user` was snapshotted.
        await using (var session = fixture.Store.QuerySession())
        {
            var other = await session.LoadAsync<User>(user.UserId.Value, Ct);
            await store.IncrementAccessFailedCountAsync(other!, Ct);
            await store.IncrementAccessFailedCountAsync(other!, Ct);
            await store.IncrementAccessFailedCountAsync(other!, Ct);
        }

        // Act — the stale snapshot changes an unrelated field and persists.
        user.PhoneNumber = "+49 555 0000";
        await store.UpdateAsync(user, Ct);

        // Assert — the accumulated counter survives the unrelated update.
        await using var verify = fixture.Store.QuerySession();
        var persisted = await verify.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.Equal("+49 555 0000", persisted!.PhoneNumber);
        Assert.Equal(3, persisted.AccessFailedCount);
    }

    [Fact]
    public async Task UpdateAsync_ConcurrentWithLockoutIncrements_LosesNoIncrements()
    {
        // #70: the generic update path reads current state then appends a full-state
        // event. Without holding the exclusive stream lock across that read-modify-write,
        // a lockout increment landing in between would be silently overwritten by the
        // stale counter — the #22 race re-entering through UpdateAsync. Both paths now
        // serialize on the same stream lock, so no increment is lost even when profile
        // updates run concurrently with failed-login counting.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        const int increments = 15;
        const int updates = 15;

        // Act — interleave failed-login increments with unrelated profile updates,
        // each from its own freshly loaded snapshot (as independent requests would).
        var incrementTasks = Enumerable
            .Range(0, increments)
            .Select(async _ =>
            {
                await using var session = fixture.Store.QuerySession();
                var snapshot = await session.LoadAsync<User>(user.UserId.Value, Ct);
                await store.IncrementAccessFailedCountAsync(snapshot!, Ct);
            });

        var updateTasks = Enumerable
            .Range(0, updates)
            .Select(async i =>
            {
                await using var session = fixture.Store.QuerySession();
                var snapshot = await session.LoadAsync<User>(user.UserId.Value, Ct);
                snapshot!.PhoneNumber = $"+49 555 {i:0000}";
                await store.UpdateAsync(snapshot, Ct);
            });

        await Task.WhenAll(incrementTasks.Concat(updateTasks));

        // Assert — every increment accumulated despite the concurrent updates.
        await using var verify = fixture.Store.QuerySession();
        var persisted = await verify.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.Equal(increments, persisted!.AccessFailedCount);
    }

    #endregion

    #region Fine-grained lockout events (#138)

    [Fact]
    public async Task SetLockoutEndDate_WithValue_AppendsLockedOut()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        var lockoutEnd = DateTimeOffset.UtcNow.AddMinutes(15);

        // Act
        await store.SetLockoutEndDateAsync(user, lockoutEnd, Ct);

        // Assert
        await using var session = fixture.Store.QuerySession();
        var stream = await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct);
        var locked = Assert.Single(stream.Select(e => e.Data).OfType<LockedOut>());
        Assert.Equal(lockoutEnd.ToUnixTimeSeconds(), locked.LockoutEnd.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task SetLockoutEndDate_WithNull_AppendsLockoutCleared()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await store.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(15), Ct);

        // Act
        await store.SetLockoutEndDateAsync(user, null, Ct);

        // Assert
        await using var session = fixture.Store.QuerySession();
        var stream = await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct);
        Assert.Single(stream.Select(e => e.Data).OfType<LockoutCleared>());
    }

    [Fact]
    public async Task IncrementAccessFailedCount_AppendsAccessFailedCountChanged_NotUserUpdated()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        // Act
        await store.IncrementAccessFailedCountAsync(user, Ct);

        // Assert — the old UserUpdated{LockoutOnly=true} path is gone entirely (#138).
        await using var session = fixture.Store.QuerySession();
        var stream = await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct);
        var changed = Assert.Single(stream.Select(e => e.Data).OfType<AccessFailedCountChanged>());
        Assert.Equal(1, changed.AccessFailedCount);
        Assert.DoesNotContain(stream, e => e.Data is UserUpdated);
    }

    [Fact]
    public async Task LockoutEvents_DoNotBumpContentVersion_SoConcurrentUpdateStillSucceeds()
    {
        // #70 anchor for the fine-grained write path: lockout events must not advance
        // ContentVersion, or an unrelated profile update racing a failed-login increment
        // would spuriously conflict.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        await using var before = fixture.Store.QuerySession();
        var baseline = await before.LoadAsync<User>(user.UserId.Value, Ct);
        var baselineVersion = baseline!.ContentVersion;

        // Act — lockout writes only, no profile content change.
        await store.IncrementAccessFailedCountAsync(user, Ct);
        await store.IncrementAccessFailedCountAsync(user, Ct);
        await store.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddMinutes(15), Ct);

        // Assert — ContentVersion unchanged despite three appended lockout events.
        await using var after = fixture.Store.QuerySession();
        var persisted = await after.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.Equal(baselineVersion, persisted!.ContentVersion);
    }

    #endregion

    #region Optimistic concurrency (#70)

    [Fact]
    public async Task UpdateAsync_StaleSnapshot_IsRejectedWithConcurrencyFailure()
    {
        // A stale full-state update must not silently revert a change committed after the
        // caller loaded — it is rejected so the caller reloads and retries.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        var first = await store.FindByIdAsync(user.Id, Ct);
        var second = await store.FindByIdAsync(user.Id, Ct); // same content version

        // Act — the first update commits; the second is now stale.
        first!.PhoneNumber = "+49 111 1111";
        Assert.True((await store.UpdateAsync(first, Ct)).Succeeded);

        second!.PhoneNumber = "+49 222 2222";
        var result = await store.UpdateAsync(second, Ct);

        // Assert — rejected, and the first writer's change survives.
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == "ConcurrencyFailure");
        var persisted = await store.FindByIdAsync(user.Id, Ct);
        Assert.Equal("+49 111 1111", persisted!.PhoneNumber);
    }

    [Fact]
    public async Task UpdateAsync_StaleProfileEdit_DoesNotClobberConcurrent2faEnable()
    {
        // The headline scenario: a stale profile edit must not turn 2FA back off after it
        // was enabled concurrently.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        var editor = await store.FindByIdAsync(user.Id, Ct);
        var securitySnapshot = await store.FindByIdAsync(user.Id, Ct);

        // Act — 2FA is enabled; then the stale profile edit lands.
        securitySnapshot!.TwoFactorEnabled = true;
        Assert.True((await store.UpdateAsync(securitySnapshot, Ct)).Succeeded);

        editor!.PhoneNumber = "+49 555 5555";
        var result = await store.UpdateAsync(editor, Ct);

        // Assert — the stale edit is rejected and 2FA stays enabled.
        Assert.False(result.Succeeded);
        var persisted = await store.FindByIdAsync(user.Id, Ct);
        Assert.True(persisted!.TwoFactorEnabled);
    }

    [Fact]
    public async Task UpdateAsync_SequentialUpdatesOnSameInstance_BothSucceed()
    {
        // ASP.NET Identity flows (e.g. ResetAuthenticator) call UpdateAsync more than once
        // on the same in-memory instance without reloading; the content version must be
        // refreshed after each write so the second call is not self-rejected.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        var loaded = await store.FindByIdAsync(user.Id, Ct);

        // Act
        loaded!.TwoFactorEnabled = true;
        Assert.True((await store.UpdateAsync(loaded, Ct)).Succeeded);
        loaded.PhoneNumber = "+49 333 3333";
        Assert.True((await store.UpdateAsync(loaded, Ct)).Succeeded);

        // Assert
        var persisted = await store.FindByIdAsync(user.Id, Ct);
        Assert.True(persisted!.TwoFactorEnabled);
        Assert.Equal("+49 333 3333", persisted.PhoneNumber);
    }

    [Fact]
    public async Task UpdateAsync_AfterConcurrentLockoutIncrement_StillSucceeds()
    {
        // A concurrent failed-login increment must not be seen as a content conflict:
        // lockout-only updates do not advance the content version.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        var loaded = await store.FindByIdAsync(user.Id, Ct);

        await using (var session = fixture.Store.QuerySession())
        {
            var other = await session.LoadAsync<User>(user.UserId.Value, Ct);
            await store.IncrementAccessFailedCountAsync(other!, Ct);
        }

        // Act
        loaded!.PhoneNumber = "+49 444 4444";
        var result = await store.UpdateAsync(loaded, Ct);

        // Assert — the profile update commits, and the increment is preserved.
        Assert.True(result.Succeeded);
        var persisted = await store.FindByIdAsync(user.Id, Ct);
        Assert.Equal("+49 444 4444", persisted!.PhoneNumber);
        Assert.Equal(1, persisted.AccessFailedCount);
    }

    [Fact]
    public async Task UpdateAsync_MultipleFieldsChanged_ContentVersionMatchesProjection()
    {
        // §4.3 guard: ContentVersion must advance by the number of appended content
        // events, not always by exactly one, or a same-instance follow-up update would
        // be spuriously rejected as a stale write.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        // Act — three fields change in a single call, appending three events.
        user.Email = "changed@example.com";
        user.PhoneNumber = "+49 555 0000";
        user.PasswordHash = "changed-hash";
        var result = await store.UpdateAsync(user, Ct);

        // Assert
        Assert.True(result.Succeeded);
        var persisted = await store.FindByIdAsync(user.Id, Ct);
        Assert.Equal(persisted!.ContentVersion, user.ContentVersion);

        // Act — a follow-up update on the same instance must not self-conflict.
        user.PhoneNumber = "+49 555 1111";
        var secondResult = await store.UpdateAsync(user, Ct);

        // Assert
        Assert.True(secondResult.Succeeded);
    }

    #endregion

    #region Security stamp (session invalidation)

    [Fact]
    public void UserStore_Always_ImplementsSecurityStampStore()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);

        // Assert
        Assert.IsType<IUserSecurityStampStore<User>>(store, exactMatch: false);
    }

    [Fact]
    public async Task CreateAsync_WithSecurityStamp_PersistsStamp()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.SetSecurityStampAsync(user, "stamp-create", Ct);

        // Act
        await store.CreateAsync(user, Ct);

        // Assert
        var reloaded = await store.FindByIdAsync(user.Id, Ct);
        Assert.Equal("stamp-create", await store.GetSecurityStampAsync(reloaded!, Ct));
    }

    [Fact]
    public async Task UpdateAsync_SecurityStampRotated_PersistsNewStamp()
    {
        // A changed stamp is what invalidates previously issued auth cookies;
        // it must survive a round-trip through the event store.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.SetSecurityStampAsync(user, "stamp-initial", Ct);
        await store.CreateAsync(user, Ct);

        var loaded = await store.FindByIdAsync(user.Id, Ct);
        await store.SetSecurityStampAsync(loaded!, "stamp-rotated", Ct);

        // Act
        var result = await store.UpdateAsync(loaded!, Ct);

        // Assert
        Assert.True(result.Succeeded);
        var reloaded = await store.FindByIdAsync(user.Id, Ct);
        Assert.Equal("stamp-rotated", await store.GetSecurityStampAsync(reloaded!, Ct));
    }

    [Fact]
    public async Task RestoreAsync_AfterDelete_IssuesFreshSecurityStamp()
    {
        // A restored account must come back with a NEW security stamp, never the one it carried
        // before deletion: reviving the old stamp would revalidate any auth cookie captured
        // while the account was live, re-granting a session the deletion was meant to end (MID-1).
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.SetSecurityStampAsync(user, "stamp-before-delete", Ct);
        await store.CreateAsync(user, Ct);
        var loaded = await store.FindByIdAsync(user.Id, Ct);
        await store.DeleteAsync(loaded!, Ct);

        // Act
        await store.RestoreAsync(loaded!, Ct);

        // Assert
        var reloaded = await store.FindByIdAsync(user.Id, Ct);
        var restoredStamp = await store.GetSecurityStampAsync(reloaded!, Ct);
        Assert.False(string.IsNullOrEmpty(restoredStamp));
        Assert.NotEqual("stamp-before-delete", restoredStamp);
    }

    [Fact]
    public async Task UserManager_SupportsSecurityStamp_AndRotationPersists()
    {
        // End-to-end proof that the missing IUserSecurityStampStore is now wired:
        // UserManager reports support, and rotating the stamp (what password/2FA
        // changes do under the hood) is persisted through the event store.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        using var userManager = BuildUserManager(store);
        var user = UserStoreTestHelpers.NewUser();

        // Act
        var created = await userManager.CreateAsync(user);

        // Assert support + a stamp was assigned on create
        Assert.True(created.Succeeded);
        Assert.True(userManager.SupportsUserSecurityStamp);
        var originalStamp = await userManager.GetSecurityStampAsync(user);
        Assert.False(string.IsNullOrEmpty(originalStamp));

        // Act: rotate the stamp (mirrors what a password/2FA change triggers)
        var rotate = await userManager.UpdateSecurityStampAsync(user);

        // Assert the new stamp is different and durably persisted
        Assert.True(rotate.Succeeded);
        var reloaded = await store.FindByIdAsync(user.Id, Ct);
        var persistedStamp = await userManager.GetSecurityStampAsync(reloaded!);
        Assert.NotEqual(originalStamp, persistedStamp);
    }

    #endregion

    #region DeleteAsync / RestoreAsync

    [Fact]
    public async Task DeleteAsync_DeletableUser_SoftDeletes()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        // Act
        var result = await store.DeleteAsync(user, Ct);

        // Assert
        Assert.True(result.Succeeded);
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.True(persisted!.Deleted);
        Assert.Null(persisted.Email);
    }

    [Fact]
    public async Task DeleteAsync_NonDeletableUser_FailsAndAppendsNothing()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        user.Deletable = false;
        await store.CreateAsync(user, Ct);

        // Act
        var result = await store.DeleteAsync(user, Ct);

        // Assert
        Assert.False(result.Succeeded);
        await using var session = fixture.Store.QuerySession();
        var stream = await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct);
        Assert.DoesNotContain(stream, e => e.Data is UserDeleted);
    }

    [Fact]
    public async Task RestoreAsync_AfterDelete_RestoresEmailAndClearsDeleted()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await store.DeleteAsync(user, Ct);

        // Act
        var result = await store.RestoreAsync(user, Ct);

        // Assert
        Assert.True(result.Succeeded);
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.False(persisted!.Deleted);
        Assert.Equal("alice@example.com", persisted.Email);
        Assert.Equal("hash", persisted.PasswordHash);
    }

    [Fact]
    public async Task RestoreAsync_AfterFineGrainedEmailAndPasswordChange_RestoresLatestValues()
    {
        // §3.4 guard: restore no longer replays through a hand-maintained switch over
        // event types, so it must still recover the latest values after fine-grained
        // EmailChanged / PasswordChanged events — not just the legacy UserUpdated the old
        // switch knew about.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        user.Email = "changed@example.com";
        user.PasswordHash = "changed-hash";
        Assert.True((await store.UpdateAsync(user, Ct)).Succeeded);

        await store.DeleteAsync(user, Ct);

        // Act
        var result = await store.RestoreAsync(user, Ct);

        // Assert
        Assert.True(result.Succeeded);
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.False(persisted!.Deleted);
        Assert.Equal("changed@example.com", persisted.Email);
        Assert.Equal("changed-hash", persisted.PasswordHash);
    }

    [Fact]
    public async Task DeleteAsync_RotatesSecurityStamp_ToInvalidateExistingSessions()
    {
        // A deleted user's live auth cookies must stop validating at once: the stamp the cookie
        // carries is rotated as part of the deletion, so the next revalidation rejects it — a
        // deleted account keeps no session, and a deleted admin keeps no authority (MID-1).
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.SetSecurityStampAsync(user, "stamp-before-delete", Ct);
        await store.CreateAsync(user, Ct);

        // Act
        await store.DeleteAsync(user, Ct);

        // Assert — the stored (soft-deleted) stamp differs from the one cookies were issued against.
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.True(persisted!.Deleted);
        Assert.False(string.IsNullOrEmpty(persisted.SecurityStamp));
        Assert.NotEqual("stamp-before-delete", persisted.SecurityStamp);
    }

    [Fact]
    public async Task FindByIdAsync_DeletedUser_ReturnsNull()
    {
        // Circuit revalidation resolves the principal through UserManager.GetUserAsync →
        // FindByIdAsync; a soft-deleted account must look up as "no such user" so the session is
        // torn down rather than kept alive until the cookie expires (MID-1).
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await store.DeleteAsync(user, Ct);

        // Act
        var found = await store.FindByIdAsync(user.Id, Ct);

        // Assert
        Assert.Null(found);
    }

    [Fact]
    public async Task FindByPasskeyIdAsync_DeletedUser_ReturnsNull()
    {
        // UserDeleted does not clear stored passkeys, so without the !Deleted guard a deleted
        // account would stay passkey-findable — and could still authenticate by passkey (MID-1).
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await store.AddOrUpdatePasskeyAsync(user, TestPasskey([1, 2, 3, 4]), Ct);
        await store.DeleteAsync(user, Ct);

        // Act
        var found = await store.FindByPasskeyIdAsync([1, 2, 3, 4], Ct);

        // Assert
        Assert.Null(found);
    }

    [Fact]
    public async Task UpdateAsync_StaleSnapshotFromBeforeDeletion_IsRejected()
    {
        // The P1-C resurrection vector: an admin holding a pre-deletion snapshot saves an
        // unrelated edit after the account was deleted. Without the guard the diff re-emits the
        // masked name/email/password and clears Deleted, silently resurrecting the user (MID-2).
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        var staleSnapshot = await store.FindByIdAsync(user.Id, Ct); // captured while still live
        await store.DeleteAsync(user, Ct);

        // Act — the stale snapshot tries to persist a profile change.
        staleSnapshot!.PhoneNumber = "+49 555 0000";
        var result = await store.UpdateAsync(staleSnapshot, Ct);

        // Assert — rejected, and the account stays deleted (masked).
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == "ConcurrencyFailure");
        await using var session = fixture.Store.QuerySession();
        var persisted = await session.LoadAsync<User>(user.UserId.Value, Ct);
        Assert.True(persisted!.Deleted);
        Assert.Null(persisted.Email);
    }

    #endregion

    #region Authenticator key / recovery codes (data protection)

    [Fact]
    public async Task AuthenticatorKey_SetThenGet_RoundTripsThroughDataProtection()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();

        // Act
        await store.SetAuthenticatorKeyAsync(user, "totp-secret", Ct);
        var read = await store.GetAuthenticatorKeyAsync(user, Ct);

        // Assert
        Assert.NotEqual("totp-secret", user.AuthenticatorKey);
        Assert.Equal("totp-secret", read);
    }

    [Fact]
    public async Task RecoveryCodes_RedeemRemovesOneCode_KeepsOthers()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.ReplaceCodesAsync(user, ["AAA", "BBB", "CCC"], Ct);

        // Act
        var redeemed = await store.RedeemCodeAsync(user, "BBB", Ct);
        var remaining = await store.CountCodesAsync(user, Ct);

        // Assert
        Assert.True(redeemed);
        Assert.Equal(2, remaining);
        Assert.False(await store.RedeemCodeAsync(user, "BBB", Ct));
    }

    #endregion

    #region Passkeys

    [Fact]
    public async Task Passkey_AddFindRemove_RoundTrip()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        var passkey = TestPasskey([1, 2, 3, 4]);

        // Act
        await store.AddOrUpdatePasskeyAsync(user, passkey, Ct);
        var refreshed = await store.FindByIdAsync(user.Id, Ct);
        var found = await store.FindPasskeyAsync(refreshed!, [1, 2, 3, 4], Ct);
        await store.RemovePasskeyAsync(refreshed!, [1, 2, 3, 4], Ct);
        var afterRemoval = await store.FindByIdAsync(user.Id, Ct);
        var passkeys = await store.GetPasskeysAsync(afterRemoval!, Ct);

        // Assert
        Assert.NotNull(found);
        Assert.Empty(passkeys);
    }

    [Fact]
    public async Task Passkey_CounterAdvance_IsPersisted()
    {
        // Regression for #10: a counter-only update returned early and was never
        // persisted, freezing the WebAuthn signature counter and making
        // counter-regression clone detection impossible. Counter advances must be
        // recorded.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await store.AddOrUpdatePasskeyAsync(user, TestPasskey([1, 2, 3, 4], signCount: 5), Ct);

        // Act — the authenticator reports an advanced counter on the next assertion.
        var afterCreate = await store.FindByIdAsync(user.Id, Ct);
        await store.AddOrUpdatePasskeyAsync(
            afterCreate!,
            TestPasskey([1, 2, 3, 4], signCount: 9),
            Ct
        );

        // Assert
        var refreshed = await store.FindByIdAsync(user.Id, Ct);
        var passkey = await store.FindPasskeyAsync(refreshed!, [1, 2, 3, 4], Ct);
        Assert.Equal((uint)9, passkey!.SignCount);
    }

    [Fact]
    public async Task Passkey_NoChange_DoesNotAppendEvent()
    {
        // The early-skip must still hold when nothing changed at all (including the
        // counter), to avoid churning the stream on every assertion.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await store.AddOrUpdatePasskeyAsync(user, TestPasskey([1, 2, 3, 4], signCount: 3), Ct);

        // Act — identical passkey, identical counter.
        var afterCreate = await store.FindByIdAsync(user.Id, Ct);
        await store.AddOrUpdatePasskeyAsync(
            afterCreate!,
            TestPasskey([1, 2, 3, 4], signCount: 3),
            Ct
        );

        // Assert — only UserCreated + PasskeyCreated, no redundant PasskeyUpdated.
        await using var session = fixture.Store.QuerySession();
        var stream = await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct);
        Assert.Equal(2, stream.Count);
    }

    #endregion

    #region Roles

    [Fact]
    public async Task AddToRole_ExistingRole_PopulatesGetRoles()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await SeedRoleAsync("Administrator");
        var fresh = await store.FindByIdAsync(user.Id, Ct);

        // Act
        await store.AddToRoleAsync(fresh!, "ADMINISTRATOR", Ct);
        var afterAdd = await store.FindByIdAsync(user.Id, Ct);
        var roles = await store.GetRolesAsync(afterAdd!, Ct);

        // Assert
        Assert.Contains("Administrator", roles);
    }

    [Fact]
    public async Task RemoveFromRole_AssignedRole_RemovesFromGetRoles()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await SeedRoleAsync("Member");
        var fresh = await store.FindByIdAsync(user.Id, Ct);
        await store.AddToRoleAsync(fresh!, "MEMBER", Ct);

        // Act
        var withRole = await store.FindByIdAsync(user.Id, Ct);
        await store.RemoveFromRoleAsync(withRole!, "MEMBER", Ct);
        var after = await store.FindByIdAsync(user.Id, Ct);
        var roles = await store.GetRolesAsync(after!, Ct);

        // Assert
        Assert.Empty(roles);
    }

    [Fact]
    public async Task RemoveFromRole_RootUserAdministrator_IsRefused()
    {
        // #41 domain-layer invariant: the root admin anchor cannot lose its
        // Administrator role, even via a direct store call that bypasses the UI guard.
        // Arrange — the root user is automatically an administrator on creation.
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        user.RootUser = true;
        await store.CreateAsync(user, Ct);
        var root = await store.FindByIdAsync(user.Id, Ct);

        // Act / Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.RemoveFromRoleAsync(root!, RoleNames.Administrator, Ct)
        );

        var after = await store.FindByIdAsync(user.Id, Ct);
        Assert.Contains(RoleNames.Administrator, await store.GetRolesAsync(after!, Ct));
    }

    [Fact]
    public async Task RemoveFromRole_NonRootAdministrator_IsAllowed()
    {
        // Guard must be scoped to the root user only — ordinary admins are removable.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await SeedRoleAsync(RoleNames.Administrator);
        var fresh = await store.FindByIdAsync(user.Id, Ct);
        await store.AddToRoleAsync(fresh!, RoleNames.Administrator, Ct);

        // Act
        var withRole = await store.FindByIdAsync(user.Id, Ct);
        await store.RemoveFromRoleAsync(withRole!, RoleNames.Administrator, Ct);

        // Assert
        var after = await store.FindByIdAsync(user.Id, Ct);
        Assert.Empty(await store.GetRolesAsync(after!, Ct));
    }

    [Fact]
    public async Task GetUsersInRole_MixedMembership_ReturnsOnlyAssignedUsers()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var alice = UserStoreTestHelpers.NewUser();
        var bob = UserStoreTestHelpers.NewUser("bob@example.com");
        await store.CreateAsync(alice, Ct);
        await store.CreateAsync(bob, Ct);
        await SeedRoleAsync("Member");
        var freshAlice = await store.FindByIdAsync(alice.Id, Ct);
        await store.AddToRoleAsync(freshAlice!, "MEMBER", Ct);

        // Act
        var users = await store.GetUsersInRoleAsync("MEMBER", Ct);

        // Assert
        var user = Assert.Single(users);
        Assert.Equal("alice@example.com", user.Email);
    }

    #endregion

    #region Deleted roles (MID-4)

    [Fact]
    public async Task GetRolesAsync_DeletedRole_IsExcludedFromClaims()
    {
        // MID-4: RoleDeleted leaves the role's name populated, so a soft-deleted role must be
        // filtered out here — otherwise it still surfaces as a role claim and re-grants authority.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await SeedRoleAsync("Member");
        var fresh = await store.FindByIdAsync(user.Id, Ct);
        await store.AddToRoleAsync(fresh!, "MEMBER", Ct);

        // Act — the role is soft-deleted after assignment.
        await SoftDeleteRoleAsync("Member");
        var afterDelete = await store.FindByIdAsync(user.Id, Ct);
        var roles = await store.GetRolesAsync(afterDelete!, Ct);

        // Assert
        Assert.Empty(roles);
    }

    [Fact]
    public async Task IsInRoleAsync_DeletedRole_TreatedAsNonExistent()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await SeedRoleAsync("Member");
        var fresh = await store.FindByIdAsync(user.Id, Ct);
        await store.AddToRoleAsync(fresh!, "MEMBER", Ct);
        await SoftDeleteRoleAsync("Member");

        // Act / Assert — a deleted role resolves to "does not exist" (MID-4).
        var withRole = await store.FindByIdAsync(user.Id, Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.IsInRoleAsync(withRole!, "MEMBER", Ct)
        );
    }

    [Fact]
    public async Task GetUsersInRoleAsync_DeletedRole_TreatedAsNonExistent()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        await SeedRoleAsync("Member");
        await SoftDeleteRoleAsync("Member");

        // Act / Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.GetUsersInRoleAsync("MEMBER", Ct)
        );
    }

    [Fact]
    public async Task AddToRoleAsync_DeletedRole_TreatedAsNonExistent()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await SeedRoleAsync("Member");
        await SoftDeleteRoleAsync("Member");
        var fresh = await store.FindByIdAsync(user.Id, Ct);

        // Act / Assert — a soft-deleted role cannot be assigned (MID-4).
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.AddToRoleAsync(fresh!, "MEMBER", Ct)
        );
    }

    #endregion

    #region Stream-lock serialization (MID-5)

    [Fact]
    public async Task DeleteAsync_ConcurrentCalls_SoftDeleteAppendedExactlyOnce()
    {
        // MID-5: delete now serializes on the stream and reloads committed state, so a second
        // concurrent delete observes the deletion and no-ops instead of appending a duplicate.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        var snapshots = await Task.WhenAll(
            Enumerable.Range(0, 2).Select(_ => store.FindByIdAsync(user.Id, Ct))
        );

        // Act — two deletes race from independent snapshots.
        await Task.WhenAll(snapshots.Select(snapshot => store.DeleteAsync(snapshot!, Ct)));

        // Assert — exactly one UserDeleted event.
        await using var session = fixture.Store.QuerySession();
        var stream = await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct);
        Assert.Single(stream.Select(e => e.Data).OfType<UserDeleted>());
    }

    [Fact]
    public async Task AddToRoleAsync_ConcurrentlyDeletedUser_IsRejected()
    {
        // MID-5: the assignment reloads committed state under the stream lock, so a role is
        // never pinned onto a user that was deleted in the meantime.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        await SeedRoleAsync("Member");
        var staleSnapshot = await store.FindByIdAsync(user.Id, Ct);
        await store.DeleteAsync(staleSnapshot!, Ct);

        // Act — the caller holds a pre-deletion snapshot and tries to assign a role.
        var result = await store.AddToRoleAsync(staleSnapshot!, "MEMBER", Ct);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == "ConcurrencyFailure");
    }

    [Fact]
    public async Task RestoreAsync_ActiveUser_IsNoOpAndAppendsNothing()
    {
        // MID-5: restore reloads under the lock and skips a user that is not deleted, so it never
        // appends a spurious UserRestored (which would re-issue a security stamp for nothing).
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);

        // Act
        var result = await store.RestoreAsync(user, Ct);

        // Assert
        Assert.True(result.Succeeded);
        await using var session = fixture.Store.QuerySession();
        var stream = await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct);
        Assert.DoesNotContain(stream.Select(e => e.Data), e => e is UserRestored);
    }

    #endregion

    #region Password / phone removal (MID-9)

    [Fact]
    public async Task UpdateAsync_PasswordRemoved_ClearsHashAndAppendsPasswordRemoved()
    {
        // MID-9: a removal used to be emitted as PasswordChanged(null), which the projection
        // treats as "masked/unchanged" and ignores — so RemovePassword reported success while the
        // old hash stayed valid. A dedicated PasswordRemoved event must actually clear the hash.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser(); // PasswordHash = "hash"
        await store.CreateAsync(user, Ct);
        var loaded = await store.FindByIdAsync(user.Id, Ct);

        // Act
        loaded!.PasswordHash = null;
        var result = await store.UpdateAsync(loaded, Ct);

        // Assert — the hash is gone and the removal is recorded as its own event.
        Assert.True(result.Succeeded);
        var persisted = await store.FindByIdAsync(user.Id, Ct);
        Assert.Null(persisted!.PasswordHash);

        await using var session = fixture.Store.QuerySession();
        var appended = (await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct))
            .Select(e => e.Data)
            .ToList();
        Assert.Single(appended.OfType<PasswordRemoved>());
        Assert.DoesNotContain(appended, e => e is PasswordChanged);
    }

    [Fact]
    public async Task UpdateAsync_PhoneNumberRemoved_ClearsNumberAndAppendsPhoneNumberRemoved()
    {
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser();
        await store.CreateAsync(user, Ct);
        var loaded = await store.FindByIdAsync(user.Id, Ct);
        loaded!.PhoneNumber = "+49 123 4567890";
        Assert.True((await store.UpdateAsync(loaded, Ct)).Succeeded);

        // Act — clear the number.
        loaded.PhoneNumber = null;
        var result = await store.UpdateAsync(loaded, Ct);

        // Assert
        Assert.True(result.Succeeded);
        var persisted = await store.FindByIdAsync(user.Id, Ct);
        Assert.Null(persisted!.PhoneNumber);

        await using var session = fixture.Store.QuerySession();
        var appended = (await session.Events.FetchStreamAsync(user.UserId.Value, token: Ct))
            .Select(e => e.Data)
            .ToList();
        Assert.Single(appended.OfType<PhoneNumberRemoved>());
    }

    [Fact]
    public async Task UserManager_RemovePasswordAsync_InvalidatesStoredPassword()
    {
        // Behaviour-level proof of MID-9: after RemovePasswordAsync the stored hash is gone, so a
        // sign-in can no longer validate the old password.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        using var userManager = BuildUserManager(store);
        var user = UserStoreTestHelpers.NewUser();
        Assert.True((await userManager.CreateAsync(user, "C0rrectHorseBattery!")).Succeeded);
        var withPassword = await store.FindByIdAsync(user.Id, Ct);
        Assert.True(await store.HasPasswordAsync(withPassword!, Ct));

        // Act
        var removed = await userManager.RemovePasswordAsync(withPassword!);

        // Assert
        Assert.True(removed.Succeeded);
        var afterRemoval = await store.FindByIdAsync(user.Id, Ct);
        Assert.Null(afterRemoval!.PasswordHash);
        Assert.False(await store.HasPasswordAsync(afterRemoval, Ct));
    }

    [Fact]
    public async Task RestoreAsync_AfterPasswordRemoved_DoesNotResurrectOldPassword()
    {
        // MID-9 interaction with restore: once a password is removed, deleting and restoring the
        // account must not scan past the removal to an older hash and bring the password back.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser(); // PasswordHash = "hash"
        await store.CreateAsync(user, Ct);
        var loaded = await store.FindByIdAsync(user.Id, Ct);
        loaded!.PasswordHash = null;
        Assert.True((await store.UpdateAsync(loaded, Ct)).Succeeded);
        await store.DeleteAsync(loaded, Ct);

        // Act
        Assert.True((await store.RestoreAsync(loaded, Ct)).Succeeded);

        // Assert — the restored account still has no password.
        var persisted = await store.FindByIdAsync(user.Id, Ct);
        Assert.Null(persisted!.PasswordHash);
    }

    #endregion

    #region Unique identity (MID-6)

    [Fact]
    public async Task CreateAsync_DuplicateActiveEmail_IsRejected()
    {
        // MID-6: two active users must not share a normalized email. The unique index rejects the
        // second write; the store surfaces a failed result instead of persisting a duplicate.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var first = UserStoreTestHelpers.NewUser("dup@example.com");
        Assert.True((await store.CreateAsync(first, Ct)).Succeeded);

        var second = UserStoreTestHelpers.NewUser("dup@example.com");
        second.UserName = "someone-else"; // only the email collides

        // Act
        var result = await store.CreateAsync(second, Ct);

        // Assert — the second user is not persisted.
        Assert.False(result.Succeeded);
        await using var session = fixture.Store.QuerySession();
        Assert.Null(await session.LoadAsync<User>(second.UserId.Value, Ct));
    }

    [Fact]
    public async Task CreateAsync_DuplicateActiveUserName_IsRejected()
    {
        // MID-6: two active users must not share a normalized user name.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var first = UserStoreTestHelpers.NewUser("alice@example.com");
        Assert.True((await store.CreateAsync(first, Ct)).Succeeded);

        var second = UserStoreTestHelpers.NewUser("bob@example.com");
        second.UserName = first.UserName; // only the user name collides

        // Act
        var result = await store.CreateAsync(second, Ct);

        // Assert
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task CreateAsync_DeletedUserFreesEmail_SameAddressCanBeReused()
    {
        // The unique index must not block reuse of a *deleted* user's address: UserDeleted masks
        // the normalized fields to null, and Postgres treats nulls as distinct (MID-6).
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var original = UserStoreTestHelpers.NewUser("shared@example.com");
        await store.CreateAsync(original, Ct);
        await store.DeleteAsync(original, Ct);

        // Act — a fresh account reuses the now-freed address.
        var replacement = UserStoreTestHelpers.NewUser("shared@example.com");
        var result = await store.CreateAsync(replacement, Ct);

        // Assert
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task RestoreAsync_IdentityReusedWhileDeleted_IsRejectedAndStaysDeleted()
    {
        // MID-6 (runtime-verified in the audit): delete a user, recreate another with the same
        // address while the slot is free, then try to restore — it must be refused rather than
        // producing two active users with one identity.
        // Arrange
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var original = UserStoreTestHelpers.NewUser("shared@example.com");
        await store.CreateAsync(original, Ct);
        await store.DeleteAsync(original, Ct);
        var replacement = UserStoreTestHelpers.NewUser("shared@example.com");
        Assert.True((await store.CreateAsync(replacement, Ct)).Succeeded);

        // Act
        var result = await store.RestoreAsync(original, Ct);

        // Assert — refused; original stays deleted, replacement untouched.
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == "ActiveIdentityConflict");
        await using var session = fixture.Store.QuerySession();
        var originalDoc = await session.LoadAsync<User>(original.UserId.Value, Ct);
        Assert.True(originalDoc!.Deleted);
        var replacementDoc = await session.LoadAsync<User>(replacement.UserId.Value, Ct);
        Assert.False(replacementDoc!.Deleted);
        Assert.Equal("shared@example.com", replacementDoc.Email);
    }

    #endregion

    #region Helpers

    // Fixed timestamp so two passkeys built from the same credential differ only by
    // the fields we vary (e.g. the signature counter).
    private static readonly DateTimeOffset PasskeyCreatedAt = new(
        2026,
        1,
        1,
        0,
        0,
        0,
        TimeSpan.Zero
    );

    private static UserPasskeyInfo TestPasskey(byte[] credentialId, uint signCount = 0) =>
        new(
            credentialId,
            publicKey: [9, 9, 9],
            createdAt: PasskeyCreatedAt,
            signCount: signCount,
            transports: null,
            isUserVerified: false,
            isBackupEligible: false,
            isBackedUp: false,
            attestationObject: [],
            clientDataJson: []
        );

    private async Task SeedRoleAsync(string name)
    {
        await using var session = fixture.Store.LightweightSession();
        var roleId = RoleId.New();
        session.Events.Append(roleId.Value, new RoleCreated(roleId, name, UserId.New()));
        await session.SaveChangesAsync(Ct);
    }

    private async Task SoftDeleteRoleAsync(string name)
    {
        var normalized = name.ToUpperInvariant();
        await using var session = fixture.Store.LightweightSession();
        var role = await session.Query<Role>().SingleAsync(r => r.NormalizedName == normalized, Ct);
        session.Events.Append(role.StreamId, new RoleDeleted(role.RoleId, UserId.New()));
        await session.SaveChangesAsync(Ct);
    }

    private async Task<int> CountAdministratorRolesAsync()
    {
        var normalizedName = RoleNames.Administrator.ToUpperInvariant();
        await using var session = fixture.Store.QuerySession();
        return await session
            .Query<Role>()
            .Where(r => r.NormalizedName == normalizedName)
            .CountAsync(Ct);
    }

    private static UserManager<User> BuildUserManager(UserStore<User> store) =>
        new(
            store,
            Options.Create(new IdentityOptions()),
            new PasswordHasher<User>(),
            userValidators: [],
            passwordValidators: [],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            services: null!,
            NullLogger<UserManager<User>>.Instance
        );

    #endregion
}
