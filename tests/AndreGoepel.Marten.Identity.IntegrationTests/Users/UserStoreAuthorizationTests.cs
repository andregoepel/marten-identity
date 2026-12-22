using AndreGoepel.Marten.Identity.IntegrationTests.Infrastructure;
using AndreGoepel.Marten.Identity.Roles;
using AndreGoepel.Marten.Identity.Roles.Events;
using AndreGoepel.Marten.Identity.Services;
using AndreGoepel.Marten.Identity.Users;

namespace AndreGoepel.Marten.Identity.IntegrationTests.Users;

/// <summary>
/// Defence-in-depth authorization enforced inside the store, independent of any UI
/// <c>[Authorize]</c> guard (#69/#41). The guarded operations — role assignment, delete,
/// restore — must refuse a caller that is neither an administrator nor (for delete) the
/// account owner, and a trusted <see cref="IIdentityAuthorizer.BeginSystemScope"/> must
/// bypass the checks for seeding/bootstrap.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class UserStoreAuthorizationTests(MartenFixture fixture) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync(Ct);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // --- Role assignment (returns IdentityResult) ---

    [Fact]
    public async Task AddToRoleAsync_NonAdminActor_ReturnsNotAuthorized()
    {
        // Arrange
        var target = await SeedUserAsync("target@example.com");
        await SeedRoleAsync("Member");
        var (store, _) = BuildEnforcing(UserId.New());
        var user = await store.FindByIdAsync(target.ToString(), Ct);

        // Act
        var result = await store.AddToRoleAsync(user!, "MEMBER", Ct);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == "NotAuthorized");
    }

    [Fact]
    public async Task AddToRoleAsync_AnonymousActor_ReturnsNotAuthorized()
    {
        // Arrange
        var target = await SeedUserAsync("target@example.com");
        await SeedRoleAsync("Member");
        var (store, _) = BuildEnforcing(default); // Guid.Empty — fails closed
        var user = await store.FindByIdAsync(target.ToString(), Ct);

        // Act
        var result = await store.AddToRoleAsync(user!, "MEMBER", Ct);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == "NotAuthorized");
    }

    [Fact]
    public async Task AddToRoleAsync_AdminActor_Succeeds()
    {
        // Arrange
        var admin = await SeedAdminAsync();
        var target = await SeedUserAsync("target@example.com");
        await SeedRoleAsync("Member");
        var (store, _) = BuildEnforcing(admin);
        var user = await store.FindByIdAsync(target.ToString(), Ct);

        // Act
        await store.AddToRoleAsync(user!, "MEMBER", Ct);

        // Assert
        var after = await store.FindByIdAsync(target.ToString(), Ct);
        Assert.Contains("Member", await store.GetRolesAsync(after!, Ct));
    }

    [Fact]
    public async Task RemoveFromRoleAsync_NonAdminActor_ReturnsNotAuthorized()
    {
        // Arrange
        var target = await SeedUserAsync("target@example.com");
        await SeedRoleAsync("Member");
        await AssignRoleAsSystemAsync(target, "MEMBER");
        var (store, _) = BuildEnforcing(UserId.New());
        var user = await store.FindByIdAsync(target.ToString(), Ct);

        // Act
        var result = await store.RemoveFromRoleAsync(user!, "MEMBER", Ct);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == "NotAuthorized");
    }

    // --- Delete (self-or-admin; returns IdentityResult) ---

    [Fact]
    public async Task DeleteAsync_NonOwnerNonAdmin_ReturnsNotAuthorized()
    {
        // Arrange
        var target = await SeedUserAsync("victim@example.com");
        var (store, _) = BuildEnforcing(UserId.New());
        var user = await store.FindByIdAsync(target.ToString(), Ct);

        // Act
        var result = await store.DeleteAsync(user!, Ct);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == "NotAuthorized");
        var persisted = await store.FindByIdAsync(target.ToString(), Ct);
        Assert.False(persisted!.Deleted);
    }

    [Fact]
    public async Task DeleteAsync_Owner_Succeeds()
    {
        // Arrange
        var target = await SeedUserAsync("self@example.com");
        var (store, _) = BuildEnforcing(target); // actor == target
        var user = await store.FindByIdAsync(target.ToString(), Ct);

        // Act
        var result = await store.DeleteAsync(user!, Ct);

        // Assert
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task DeleteAsync_AdminActor_Succeeds()
    {
        // Arrange
        var admin = await SeedAdminAsync();
        var target = await SeedUserAsync("victim@example.com");
        var (store, _) = BuildEnforcing(admin);
        var user = await store.FindByIdAsync(target.ToString(), Ct);

        // Act
        var result = await store.DeleteAsync(user!, Ct);

        // Assert
        Assert.True(result.Succeeded);
    }

    // --- Restore (admin only) ---

    [Fact]
    public async Task RestoreAsync_NonAdminActor_ReturnsNotAuthorized()
    {
        // Arrange
        var admin = await SeedAdminAsync();
        var target = await SeedUserAsync("victim@example.com");
        var (adminStore, _) = BuildEnforcing(admin);
        var toDelete = await adminStore.FindByIdAsync(target.ToString(), Ct);
        await adminStore.DeleteAsync(toDelete!, Ct);

        var (store, _) = BuildEnforcing(UserId.New());

        // Act — a non-admin attempts to restore the now-deleted account. Reuse the snapshot
        // captured before deletion, since FindByIdAsync no longer resolves deleted users (MID-1).
        var result = await store.RestoreAsync(toDelete!, Ct);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == "NotAuthorized");
    }

    [Fact]
    public async Task IsCurrentUserAdministratorAsync_DeletedAdministrator_LosesAuthority()
    {
        // MID-1: deleting an administrator must revoke their authority immediately. The
        // historical role assignment still resolves in the projection, so the authorizer must
        // additionally reject a caller whose own account has been deleted.
        // Arrange — a non-root admin (root is non-deletable), granted Administrator as system.
        await SeedRoleAsync("Administrator");
        var adminUser = await SeedUserAsync("admin@example.com");
        await AssignRoleAsSystemAsync(adminUser, "ADMINISTRATOR");
        var (store, authorizer) = BuildEnforcing(adminUser);
        Assert.True(await authorizer.IsCurrentUserAdministratorAsync(Ct)); // sanity: has authority

        var self = await store.FindByIdAsync(adminUser.ToString(), Ct);
        await store.DeleteAsync(self!, Ct); // self-delete is permitted

        // Act — the same, now-deleted admin re-checks their authority.
        var stillAdmin = await authorizer.IsCurrentUserAdministratorAsync(Ct);

        // Assert
        Assert.False(stillAdmin);
    }

    [Fact]
    public async Task RestoreAsync_DeletedAdministratorActor_IsRefused()
    {
        // MID-1 end-to-end: once an administrator is deleted they lose admin authority, so an
        // admin-only operation refuses them — they cannot even restore their own account.
        // Arrange
        await SeedRoleAsync("Administrator");
        var adminUser = await SeedUserAsync("admin@example.com");
        await AssignRoleAsSystemAsync(adminUser, "ADMINISTRATOR");
        var (store, _) = BuildEnforcing(adminUser);
        var selfSnapshot = await store.FindByIdAsync(adminUser.ToString(), Ct); // captured while live
        await store.DeleteAsync(selfSnapshot!, Ct);

        // Act — the now-deleted admin tries to restore their own account.
        var result = await store.RestoreAsync(selfSnapshot!, Ct);

        // Assert
        Assert.False(result.Succeeded);
        Assert.Contains(result.Errors, e => e.Code == "NotAuthorized");
    }

    // --- System scope bypasses the checks ---

    [Fact]
    public async Task SystemScope_BypassesAuthorization()
    {
        // Arrange
        var target = await SeedUserAsync("target@example.com");
        await SeedRoleAsync("Member");
        var (store, authorizer) = BuildEnforcing(UserId.New()); // non-admin actor
        var user = await store.FindByIdAsync(target.ToString(), Ct);

        // Act
        using (authorizer.BeginSystemScope())
        {
            await store.AddToRoleAsync(user!, "MEMBER", Ct);
        }

        // Assert
        var after = await store.FindByIdAsync(target.ToString(), Ct);
        Assert.Contains("Member", await store.GetRolesAsync(after!, Ct));
    }

    // --- Helpers ---

    private (UserStore<User> Store, IIdentityAuthorizer Authorizer) BuildEnforcing(UserId actor)
    {
        var authorizer = new IdentityAuthorizer(
            UserStoreTestHelpers.CurrentUserServiceFor(actor),
            fixture.Store.QuerySession()
        );
        var store = UserStoreTestHelpers.BuildStore(
            fixture.Store,
            currentUser: actor,
            authorizer: authorizer
        );
        return (store, authorizer);
    }

    private async Task<UserId> SeedAdminAsync()
    {
        // Root creation auto-assigns Administrator via direct event append (not the
        // guarded AddToRoleAsync), so it needs no existing admin.
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var root = UserStoreTestHelpers.NewUser("root@example.com");
        root.RootUser = true;
        await store.CreateAsync(root, Ct);
        return root.UserId;
    }

    private async Task<UserId> SeedUserAsync(string email)
    {
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var user = UserStoreTestHelpers.NewUser(email);
        await store.CreateAsync(user, Ct);
        return user.UserId;
    }

    private async Task SeedRoleAsync(string name)
    {
        await using var session = fixture.Store.LightweightSession();
        var roleId = RoleId.New();
        session.Events.Append(roleId.Value, new RoleCreated(roleId, name, UserId.New()));
        await session.SaveChangesAsync(Ct);
    }

    private async Task AssignRoleAsSystemAsync(UserId target, string normalizedRoleName)
    {
        var store = UserStoreTestHelpers.BuildStore(fixture.Store); // permissive
        var user = await store.FindByIdAsync(target.ToString(), Ct);
        await store.AddToRoleAsync(user!, normalizedRoleName, Ct);
    }
}
