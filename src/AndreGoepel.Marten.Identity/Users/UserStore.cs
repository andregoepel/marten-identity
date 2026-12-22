using System.Security.Cryptography;
using System.Text;
using AndreGoepel.Marten.Identity.Roles;
using AndreGoepel.Marten.Identity.Roles.Events;
using AndreGoepel.Marten.Identity.Services;
using AndreGoepel.Marten.Identity.UserRoles;
using AndreGoepel.Marten.Identity.Users.Events;
using Marten;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RoleNames = AndreGoepel.Marten.Identity.Roles.Roles;

namespace AndreGoepel.Marten.Identity.Users;

public class UserStore<TUser>(
    IDocumentStore documentStore,
    IQuerySession querySession,
    IDataProtectionProvider dataProtectionProvider,
    ICurrentUserService currentUserService,
    IIdentityAuthorizer authorizer,
    IOptions<IdentityOptions> identityOptions,
    ILogger<UserStore<TUser>> logger
)
    : IUserPasswordStore<TUser>,
        IUserEmailStore<TUser>,
        IUserPhoneNumberStore<TUser>,
        IUserTwoFactorStore<TUser>,
        IUserAuthenticatorKeyStore<TUser>,
        IUserTwoFactorRecoveryCodeStore<TUser>,
        IUserSecurityStampStore<TUser>,
        IQueryableUserStore<TUser>,
        IUserPasskeyStore<TUser>,
        IUserRoleStore<TUser>,
        IUserLockoutStore<TUser>
    where TUser : User
{
    private const string UserDataProtectionPurpose = "UserDataProtection";

    // Appended when the caller is unidentified rather than merely non-admin, because that
    // almost always means an unscoped first-run bootstrap (e.g. assigning the Administrator
    // role to the first user before signing them in). Points at the escape hatch so the
    // fail-closed rejection is self-diagnosing (#101).
    private const string BootstrapHint =
        " No user is authenticated; if this is a system or first-run operation, "
        + "wrap it in IIdentityAuthorizer.BeginSystemScope().";

    private static IdentityResult NotAuthorized(string description) =>
        IdentityResult.Failed(
            new IdentityError { Code = IdentityErrorCodes.NotAuthorized, Description = description }
        );

    // Builds an authorization-failure message that names the bootstrap escape hatch when
    // the caller is unidentified rather than merely lacking administrator authority (#101).
    private async Task<string> AdminRequiredMessageAsync(
        string baseMessage,
        CancellationToken cancellationToken
    )
    {
        var actor = await currentUserService.GetCurrentUserIdAsync(cancellationToken);
        var unidentified = actor.Value == Guid.Empty;
        if (logger.IsEnabled(LogLevel.Warning))
        {
            logger.LogWarning(
                "Identity operation rejected: {BaseMessage} (caller {CallerState}).",
                baseMessage,
                unidentified ? "unidentified" : "non-administrator"
            );
        }
        return unidentified ? baseMessage + BootstrapHint : baseMessage;
    }

    private static IdentityResult ConcurrencyFailure() =>
        IdentityResult.Failed(
            new IdentityError
            {
                Code = IdentityErrorCodes.ConcurrencyFailure,
                Description = "The user was modified concurrently; reload and try again.",
            }
        );

    // An opaque, high-entropy token the auth cookie carries and revalidation compares on a
    // timer; rotating it to a fresh value invalidates every cookie issued against the old
    // one. Used when deleting a user (to end their sessions) and when restoring one (never
    // revive a pre-deletion stamp) — see DeleteAsync/RestoreAsync (#69, MID-1).
    private static string GenerateSecurityStamp() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(20));

    public IQueryable<TUser> Users => querySession.Query<TUser>();

    public Task<string> GetUserIdAsync(TUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.Id);

    public Task<string?> GetUserNameAsync(TUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.UserName);

    public Task SetUserNameAsync(TUser user, string? userName, CancellationToken cancellationToken)
    {
        user.UserName = userName;
        return Task.CompletedTask;
    }

    public Task<string?> GetNormalizedUserNameAsync(
        TUser user,
        CancellationToken cancellationToken
    ) => Task.FromResult(user.NormalizedUserName);

    public Task SetNormalizedUserNameAsync(
        TUser user,
        string? normalizedName,
        CancellationToken cancellationToken
    )
    {
        user.NormalizedUserName = normalizedName;
        return Task.CompletedTask;
    }

    public async Task<IdentityResult> CreateAsync(TUser user, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var userId = UserId.Parse(user.Id);

            if (user.RootUser)
            {
                // Safeguard: at most one root user may ever exist. The root account is
                // privileged (non-deletable, always administrator); allowing a second
                // one would let the frontend mint another all-powerful account and
                // bypass the guarantees below (#41).
                var rootAlreadyExists = await querySession
                    .Query<TUser>()
                    .AnyAsync(u => u.RootUser && !u.Deleted, cancellationToken);
                if (rootAlreadyExists)
                {
                    return IdentityResult.Failed(
                        new IdentityError
                        {
                            Code = IdentityErrorCodes.RootUserAlreadyExists,
                            Description = "A root user already exists; only one is permitted.",
                        }
                    );
                }
            }

            // Enable lockout for newly created accounts so that brute-force
            // protection (SignInManager's lockoutOnFailure) actually engages.
            // Honour the host's policy via Lockout.AllowedForNewUsers.
            // The root user (created during first-run setup) is exempt: locking
            // it out would lock the only administrator out of the application.
            user.LockoutEnabled =
                !user.RootUser && identityOptions.Value.Lockout.AllowedForNewUsers;

            // Domain-layer invariant (#41): the root user must be non-deletable so it can
            // never be removed (which would orphan administration). User.Deletable defaults
            // to true, so a host that sets RootUser but leaves Deletable at its default
            // would otherwise mint a *deletable* root. Force it here, mirroring the same
            // guard on the UpdateAsync path — the guarantee must not depend on host code.
            if (user.RootUser)
                user.Deletable = false;

            using var session = documentStore.LightweightSession();

            session.Events.Append(
                userId.Value,
                new UserCreated(userId, user.UserName, user.Email, user.PasswordHash)
                {
                    RootUser = user.RootUser,
                    Deletable = user.Deletable,
                    EmailConfirmed = user.EmailConfirmed,
                    LockoutEnabled = user.LockoutEnabled,
                    SecurityStamp = user.SecurityStamp,
                }
            );

            if (user.RootUser)
            {
                // The root user is always an administrator. Ensure the Administrator
                // role exists and assign it in the same transaction, so a root account
                // can never exist without administrative authority — regardless of what
                // the frontend setup flow does (#41). The assignment is idempotent
                // (UserRoleAssignment is keyed by user:role), so a host that also assigns
                // the role causes no duplication.
                var administratorRoleId = await EnsureAdministratorRoleAsync(
                    session,
                    userId,
                    cancellationToken
                );
                session.Events.Append(
                    userId.Value,
                    new RoleAssigned(userId, administratorRoleId, userId)
                );
            }

            await session.SaveChangesAsync(cancellationToken);
            return IdentityResult.Success;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to create the user in Marten.");
            return IdentityResult.Failed(
                new IdentityError
                {
                    Code = IdentityErrorCodes.UserSaveFailed,
                    Description = "Something went wrong saving the user.",
                }
            );
        }
    }

    /// <summary>
    /// Returns the id of the (non-deleted) Administrator role, creating it as a
    /// protected, non-deletable role in the supplied session if it does not yet
    /// exist. If it already exists but is (incorrectly) deletable — e.g. a host
    /// setup flow created it manually before assigning the root user — it is
    /// hardened to non-deletable. Used to guarantee the root user is always an
    /// administrator anchored by a role that can never be removed.
    /// </summary>
    private async Task<RoleId> EnsureAdministratorRoleAsync(
        IDocumentSession session,
        UserId createdBy,
        CancellationToken cancellationToken
    )
    {
        var normalizedName = RoleNames.Administrator.ToUpperInvariant();
        var existing = await querySession
            .Query<Role>()
            .FirstOrDefaultAsync(
                r => r.NormalizedName == normalizedName && !r.Deleted,
                cancellationToken
            );
        if (existing is not null)
        {
            // The Administrator role that anchors the root user must be non-deletable.
            // A host that created it manually (as the sample setup flow historically did)
            // leaves it at the default Deletable = true; upgrade it here so the guarantee
            // holds regardless of how the role first came to exist (#41).
            if (existing.Deletable)
            {
                session.Events.Append(
                    existing.RoleId.Value,
                    new RoleChanged(existing.RoleId, existing.Name!, createdBy)
                    {
                        Deletable = false,
                    }
                );
            }

            return existing.RoleId;
        }

        var roleId = RoleId.New();
        session.Events.Append(
            roleId.Value,
            new RoleCreated(roleId, RoleNames.Administrator, createdBy) { Deletable = false }
        );
        return roleId;
    }

    public async Task<IdentityResult> UpdateAsync(TUser user, CancellationToken cancellationToken)
    {
        try
        {
            var userId = UserId.Parse(user.Id);

            using var session = documentStore.LightweightSession();

            // Serialize the whole read-modify-write on the stream. Taking the exclusive
            // stream lock *before* reading current state (rather than reading from an
            // earlier, unlocked query) closes the window in which a concurrent lockout
            // increment could land between the read and this full-state append and be
            // silently overwritten — the same accumulation race guarded on the atomic
            // lockout path (#22, #70). The re-read below therefore observes the latest
            // committed state under the lock.
            await session.Events.AppendExclusive(userId.Value, cancellationToken);

            var existingUser = await session.LoadAsync<User>(userId.Value, cancellationToken);

            // A soft-deleted (or hard-removed) user must never be resurrected by a stale,
            // pre-deletion snapshot: Apply(UserDeleted) masks the content fields and bumps the
            // version, so an unguarded diff against the caller's old instance would re-emit the
            // old name/email/password and clear Deleted. Reject it like any other stale write
            // (#69/#70, MID-2).
            if (existingUser is null || existingUser.Deleted)
                return ConcurrencyFailure();

            // Lockout state (AccessFailedCount / LockoutEnd) is owned exclusively by the atomic
            // IUserLockoutStore methods. The generic update path carries the caller's
            // request-start snapshot, so it must never write a stale lockout value back into the
            // stream — doing so would resurrect the failed-login accumulation race (#22). Treat
            // the just-read committed values as authoritative here.
            user.AccessFailedCount = existingUser.AccessFailedCount;
            user.LockoutEnd = existingUser.LockoutEnd;

            // Domain-layer invariant (#41): the root user must stay non-deletable so it can
            // never be removed (which would orphan administration). Don't let a generic update
            // flip Deletable, regardless of who initiates it.
            if (existingUser.RootUser)
                user.Deletable = false;

            var changes = user.DiffAgainst(existingUser);

            // Nothing changed — release the lock without churning the stream. Keep the caller's
            // content version in step with the projection so a follow-up update on this same
            // instance is not spuriously rejected.
            if (!changes.Any)
            {
                user.ContentVersion = existingUser.ContentVersion;
                return IdentityResult.Success;
            }

            // Optimistic concurrency (#70): the non-lockout content is versioned. If it advanced
            // since the caller loaded, this diff-based write is based on a stale snapshot and
            // would silently revert the concurrent change (e.g. a 2FA toggle overwritten by a
            // stale profile save) — reject so the caller reloads and retries. Lockout increments
            // do not bump ContentVersion, so concurrent failed-login counting never triggers a
            // spurious conflict here.
            if (user.ContentVersion != existingUser.ContentVersion)
                return ConcurrencyFailure();

            // Fine-grained events since v2.0.0 (#138): each changed field gets its own event
            // instead of a full-state UserUpdated, so an update only ever touches what it
            // actually changed. LockoutEnd/AccessFailedCount never appear here — the
            // authoritative-lockout read-back above means they can't diverge from the committed
            // state on this path; that state is owned exclusively by PersistLockoutStateAsync.
            var events = new List<object>();

            if (changes.Email)
                events.Add(
                    new EmailChanged(userId, user.Email, user.EmailConfirmed) { ChangedBy = userId }
                );
            else if (changes.EmailConfirmed)
                events.Add(
                    new EmailConfirmationChanged(userId, user.EmailConfirmed) { ChangedBy = userId }
                );

            if (changes.UserName)
                events.Add(new UserNameChanged(userId, user.UserName) { ChangedBy = userId });

            if (changes.PhoneNumber)
                events.Add(new PhoneNumberChanged(userId, user.PhoneNumber) { ChangedBy = userId });

            if (changes.PasswordHash)
                events.Add(new PasswordChanged(userId, user.PasswordHash) { ChangedBy = userId });

            if (changes.SecurityStamp)
                events.Add(
                    new SecurityStampRotated(userId, user.SecurityStamp) { ChangedBy = userId }
                );

            if (changes.TwoFactorEnabled || changes.AuthenticatorKey || changes.RecoveryCodes)
            {
                events.Add(
                    new TwoFactorChanged(userId, user.TwoFactorEnabled)
                    {
                        AuthenticatorKey = user.AuthenticatorKey,
                        RecoveryCodes = user.RecoveryCodes,
                        ChangedBy = userId,
                    }
                );
            }

            if (changes.Deletable)
                events.Add(new DeletabilityChanged(userId, user.Deletable) { ChangedBy = userId });

            if (changes.LockoutEnabled)
                events.Add(
                    new LockoutEnablementChanged(userId, user.LockoutEnabled) { ChangedBy = userId }
                );

            if (events.Count == 0)
                return IdentityResult.Success;

            session.Events.Append(userId.Value, events.ToArray());
            await session.SaveChangesAsync(cancellationToken);

            // The inline projection just advanced the persisted content version by exactly
            // one per appended content event; mirror it so repeated updates on the same
            // instance (some ASP.NET Identity flows call UpdateAsync more than once) keep
            // matching instead of self-conflicting (§4.3).
            user.ContentVersion = existingUser.ContentVersion + events.Count;
            return IdentityResult.Success;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to update the user in Marten.");
            return IdentityResult.Failed(
                new IdentityError
                {
                    Code = IdentityErrorCodes.UserSaveFailed,
                    Description = "Something went wrong saving the user.",
                }
            );
        }
    }

    public async Task<IdentityResult> DeleteAsync(TUser user, CancellationToken cancellationToken)
    {
        try
        {
            // Defence in depth (#69/#41): deleting an account requires administrator
            // authority or account ownership, independent of any UI [Authorize] guard.
            var actor = await currentUserService.GetCurrentUserIdAsync(cancellationToken);
            var isSelf = actor.Value != Guid.Empty && actor.Value == user.StreamId;
            if (!isSelf && !await authorizer.IsCurrentUserAdministratorAsync(cancellationToken))
                return NotAuthorized(
                    "Deleting a user requires administrator authority or account ownership."
                );

            if (!user.Deletable)
            {
                return IdentityResult.Failed(
                    new IdentityError
                    {
                        Code = IdentityErrorCodes.UserNotDeletable,
                        Description = "This user cannot be deleted.",
                    }
                );
            }

            var userId = UserId.Parse(user.Id);

            using var session = documentStore.LightweightSession();

            // Rotate the security stamp in the same append as the deletion so every auth
            // cookie already issued to this account is rejected at the next revalidation.
            // Without this a soft-deleted user keeps a live session — and, if they were an
            // administrator, their admin authority — until the cookie would have expired on
            // its own (#69, MID-1).
            session.Events.Append(
                userId.Value,
                new UserDeleted(userId),
                new SecurityStampRotated(userId, GenerateSecurityStamp())
            );
            await session.SaveChangesAsync(cancellationToken);
            return IdentityResult.Success;
        }
        catch (Exception ex)
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(ex, "Failed to delete the user in Marten.");
            }
            return IdentityResult.Failed(
                new IdentityError
                {
                    Code = IdentityErrorCodes.UserDeleteFailed,
                    Description = "Something went wrong deleting the user.",
                }
            );
        }
    }

    public async Task<IdentityResult> RestoreAsync(
        TUser user,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            // Defence in depth (#69/#41): restoring a soft-deleted account is an
            // administrator-only operation.
            if (!await authorizer.IsCurrentUserAdministratorAsync(cancellationToken))
                return NotAuthorized(
                    await AdminRequiredMessageAsync(
                        "Restoring a user requires administrator authority.",
                        cancellationToken
                    )
                );

            var userId = UserId.Parse(user.Id);

            var stream = await querySession.Events.FetchStreamAsync(
                userId.Value,
                token: cancellationToken
            );

            var deletionVersion = stream.LastOrDefault(e => e.Data is UserDeleted)?.Version
                ?? stream.Count;

            // Recover the account fields UserRestored carries by scanning the pre-deletion
            // stream backwards for the most recent value of each, instead of replaying the
            // full projection through a hand-maintained switch over every event type that has
            // ever touched the stream. That switch was a silent-data-loss trap: a new event
            // type missing from it would restore the user with a stale email/password and
            // nothing — no compiler error, no failing test — would say so (#138). The security
            // stamp is deliberately NOT recovered: a restored account is issued a fresh stamp
            // below, so a cookie captured while it was live cannot be revalidated after restore
            // (#69, MID-1).
            string? userName = null;
            string? email = null;
            string? passwordHash = null;

            foreach (var e in stream.Where(e => e.Version < deletionVersion).Reverse())
            {
                userName ??= e.Data switch
                {
                    UserCreated ev => ev.UserName,
                    UserUpdated ev => ev.UserName,
                    UserNameChanged ev => ev.UserName,
                    UserRestored ev => ev.UserName,
                    _ => null,
                };
                email ??= e.Data switch
                {
                    UserCreated ev => ev.Email,
                    UserUpdated ev => ev.Email,
                    EmailChanged ev => ev.Email,
                    UserRestored ev => ev.Email,
                    _ => null,
                };
                passwordHash ??= e.Data switch
                {
                    UserCreated ev => ev.PasswordHash,
                    UserUpdated ev => ev.PasswordHash,
                    PasswordChanged ev => ev.PasswordHash,
                    UserRestored ev => ev.PasswordHash,
                    _ => null,
                };

                if (userName is not null && email is not null && passwordHash is not null)
                    break;
            }

            using var session = documentStore.LightweightSession();

            session.Events.Append(
                userId.Value,
                new UserRestored(
                    userId,
                    await currentUserService.GetCurrentUserIdAsync(cancellationToken)
                )
                {
                    UserName = userName,
                    Email = email,
                    PasswordHash = passwordHash,
                    SecurityStamp = GenerateSecurityStamp(),
                }
            );
            await session.SaveChangesAsync(cancellationToken);
            return IdentityResult.Success;
        }
        catch (Exception ex)
        {
            if (logger.IsEnabled(LogLevel.Error))
            {
                logger.LogError(ex, "Failed to restore the user in Marten.");
            }
            return IdentityResult.Failed(
                new IdentityError
                {
                    Code = IdentityErrorCodes.UserRestoreFailed,
                    Description = "Something went wrong restoring the user.",
                }
            );
        }
    }

    // A soft-deleted account must resolve to "no such user" when identity looks one up by id —
    // notably UserManager.GetUserAsync, the choke point circuit revalidation relies on (#69,
    // MID-1). FindByName/FindByEmail need no guard: UserDeleted masks the normalized name and
    // email to null, so a deleted user is already unreachable through them.
    public async Task<TUser?> FindByIdAsync(string userId, CancellationToken cancellationToken) =>
        await querySession
            .Query<TUser>()
            .FirstOrDefaultAsync(x => x.Id == userId && !x.Deleted, cancellationToken);

    public async Task<TUser?> FindByNameAsync(
        string normalizedUserName,
        CancellationToken cancellationToken
    ) =>
        await querySession
            .Query<TUser>()
            .FirstOrDefaultAsync(
                x => x.NormalizedUserName == normalizedUserName,
                cancellationToken
            );

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    #region IUserPasswordStore

    public Task SetPasswordHashAsync(
        TUser user,
        string? passwordHash,
        CancellationToken cancellationToken
    )
    {
        user.PasswordHash = passwordHash;
        return Task.CompletedTask;
    }

    public Task<string?> GetPasswordHashAsync(TUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.PasswordHash);

    public Task<bool> HasPasswordAsync(TUser user, CancellationToken cancellationToken)
    {
        bool hasPassword = !string.IsNullOrEmpty(user.PasswordHash);
        return Task.FromResult(hasPassword);
    }

    #endregion IUserPasswordStore

    #region IUserSecurityStampStore

    public Task SetSecurityStampAsync(TUser user, string stamp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        user.SecurityStamp = stamp;
        return Task.CompletedTask;
    }

    public Task<string?> GetSecurityStampAsync(TUser user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        return Task.FromResult(user.SecurityStamp);
    }

    #endregion IUserSecurityStampStore

    #region IUserEmailStore

    public Task SetEmailAsync(TUser user, string? email, CancellationToken cancellationToken)
    {
        user.Email = email;
        return Task.CompletedTask;
    }

    public Task<string?> GetEmailAsync(TUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.Email);

    public Task<bool> GetEmailConfirmedAsync(TUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.EmailConfirmed);

    public Task SetEmailConfirmedAsync(
        TUser user,
        bool confirmed,
        CancellationToken cancellationToken
    )
    {
        user.EmailConfirmed = confirmed;
        return Task.CompletedTask;
    }

    public async Task<TUser?> FindByEmailAsync(
        string normalizedEmail,
        CancellationToken cancellationToken
    ) =>
        await querySession
            .Query<TUser>()
            .FirstOrDefaultAsync(x => x.NormalizedEmail == normalizedEmail, cancellationToken);

    public Task<string?> GetNormalizedEmailAsync(TUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.NormalizedEmail);

    public Task SetNormalizedEmailAsync(
        TUser user,
        string? normalizedEmail,
        CancellationToken cancellationToken
    )
    {
        user.NormalizedEmail = normalizedEmail;
        return Task.CompletedTask;
    }

    #endregion IUserEmailStore

    #region IUserPhoneNumberStore

    public Task SetPhoneNumberAsync(
        TUser user,
        string? phoneNumber,
        CancellationToken cancellationToken
    )
    {
        user.PhoneNumber = phoneNumber;
        return Task.CompletedTask;
    }

    public Task<string?> GetPhoneNumberAsync(TUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.PhoneNumber);

    public Task<bool> GetPhoneNumberConfirmedAsync(
        TUser user,
        CancellationToken cancellationToken
    ) => Task.FromResult(user.PhoneNumberConfirmed);

    public Task SetPhoneNumberConfirmedAsync(
        TUser user,
        bool confirmed,
        CancellationToken cancellationToken
    )
    {
        user.PhoneNumberConfirmed = confirmed;
        return Task.CompletedTask;
    }

    #endregion IUserPhoneNumberStore

    #region IUserTwoFactorStore

    public Task SetTwoFactorEnabledAsync(
        TUser user,
        bool enabled,
        CancellationToken cancellationToken
    )
    {
        user.TwoFactorEnabled = enabled;
        return Task.CompletedTask;
    }

    public Task<bool> GetTwoFactorEnabledAsync(TUser user, CancellationToken cancellationToken)
    {
        return Task.FromResult(user.TwoFactorEnabled);
    }

    #endregion IUserTwoFactorStore

    #region IUserAuthenticatorKeyStore

    public Task SetAuthenticatorKeyAsync(
        TUser user,
        string key,
        CancellationToken cancellationToken
    )
    {
        var protector = dataProtectionProvider.CreateProtector(UserDataProtectionPurpose);

        user.AuthenticatorKey = protector.Protect(key);
        return Task.CompletedTask;
    }

    public Task<string?> GetAuthenticatorKeyAsync(TUser user, CancellationToken cancellationToken)
    {
        var protector = dataProtectionProvider.CreateProtector(UserDataProtectionPurpose);
        return Task.FromResult(
            user.AuthenticatorKey == null ? null : protector.Unprotect(user.AuthenticatorKey)
        );
    }

    #endregion IUserAuthenticatorKeyStore

    #region IUserTwoFactorRecoveryCodeStore

    public Task ReplaceCodesAsync(
        TUser user,
        IEnumerable<string> recoveryCodes,
        CancellationToken cancellationToken
    )
    {
        var protector = dataProtectionProvider.CreateProtector(UserDataProtectionPurpose);

        user.RecoveryCodes = protector.Protect(string.Join(';', recoveryCodes));
        return Task.CompletedTask;
    }

    public Task<bool> RedeemCodeAsync(TUser user, string code, CancellationToken cancellationToken)
    {
        var protector = dataProtectionProvider.CreateProtector(UserDataProtectionPurpose);

        var codes = (user.RecoveryCodes == null ? "" : protector.Unprotect(user.RecoveryCodes))
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .ToList();

        var idx = codes.FindIndex(c => FixedTimeEquals(c, code));
        if (idx >= 0)
        {
            codes.RemoveAt(idx);
            user.RecoveryCodes = protector.Protect(string.Join(";", codes));
            return Task.FromResult(true);
        }

        return Task.FromResult(false);
    }

    /// <summary>
    /// Compares two recovery codes in length-constant time to avoid leaking a
    /// per-character timing signal (#9, CWE-208).
    /// </summary>
    private static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(a),
            Encoding.UTF8.GetBytes(b)
        );

    public Task<int> CountCodesAsync(TUser user, CancellationToken cancellationToken)
    {
        var protector = dataProtectionProvider.CreateProtector(UserDataProtectionPurpose);
        var recoveryCodes = (
            user.RecoveryCodes == null ? "" : protector.Unprotect(user.RecoveryCodes)
        );

        var count = string.IsNullOrEmpty(recoveryCodes)
            ? 0
            : recoveryCodes.Split(';', StringSplitOptions.RemoveEmptyEntries).Length;
        return Task.FromResult(count);
    }

    #endregion IUserTwoFactorRecoveryCodeStore

    public async Task AddOrUpdatePasskeyAsync(
        TUser user,
        UserPasskeyInfo passkey,
        CancellationToken cancellationToken
    )
    {
        var userId = UserId.Parse(user.Id);
        var credentialId = Convert.ToBase64String(passkey.CredentialId);

        var userEntity = await querySession
            .Query<TUser>()
            .FirstOrDefaultAsync(x => x.Id == user.Id, cancellationToken)
            ?? throw new InvalidOperationException("User not found");

        var isUpdate = userEntity.Passkeys.ContainsKey(credentialId);

        if (isUpdate)
        {
            var existing = userEntity.Passkeys[credentialId].PasskeyInfo;

            // Persist counter advances. Previously a counter-only change returned
            // early and was never written, so the WebAuthn signature counter froze
            // and counter-regression clone detection was impossible (#10). Skip only
            // when nothing changed at all — including the signature counter — so an
            // advancing authenticator's counter is recorded via a PasskeyUpdated.
            if (existing.OnlyCountChanged(passkey) && existing.SignCount == passkey.SignCount)
                return;
        }

        using var session = documentStore.LightweightSession();

        session.Events.Append(
            userId.Value,
            isUpdate ? new PasskeyUpdated(userId, passkey) : new PasskeyCreated(userId, passkey)
        );

        await session.SaveChangesAsync(cancellationToken);
    }

    public async Task<IList<UserPasskeyInfo>> GetPasskeysAsync(
        TUser user,
        CancellationToken cancellationToken
    )
    {
        var userEntity = await querySession
            .Query<TUser>()
            .FirstOrDefaultAsync(x => x.Id == user.Id, cancellationToken)
            ?? throw new InvalidOperationException("User not found");

        return [.. userEntity.Passkeys.Select(kvp => kvp.Value.PasskeyInfo)];
    }

    // UserDeleted does not clear stored passkeys, so without the !Deleted guard a soft-deleted
    // account could still authenticate by passkey (#69, MID-1).
    public async Task<TUser?> FindByPasskeyIdAsync(
        byte[] credentialId,
        CancellationToken cancellationToken
    ) =>
        await querySession
            .Query<TUser>()
            .FirstOrDefaultAsync(
                x => x.Passkeys.Keys.Contains(Convert.ToBase64String(credentialId)) && !x.Deleted,
                cancellationToken
            );

    public async Task<UserPasskeyInfo?> FindPasskeyAsync(
        TUser user,
        byte[] credentialId,
        CancellationToken cancellationToken
    )
    {
        var userEntity = await querySession
            .Query<TUser>()
            .FirstOrDefaultAsync(x => x.Id == user.Id, cancellationToken)
            ?? throw new InvalidOperationException("User not found");

        return userEntity.Passkeys.TryGetValue(
            Convert.ToBase64String(credentialId),
            out var passkey
        )
            ? passkey.PasskeyInfo
            : null;
    }

    public async Task RemovePasskeyAsync(
        TUser user,
        byte[] credentialId,
        CancellationToken cancellationToken
    )
    {
        using var session = documentStore.LightweightSession();
        session.Events.Append(user.UserId.Value, new PasskeyDeleted(user.UserId, credentialId));
        await session.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Assigns a role, returning a failed <see cref="IdentityResult"/> (matching the
    /// CreateAsync/DeleteAsync/RestoreAsync contract) rather than throwing when the caller
    /// lacks authority. This is the overload our own call sites use; the
    /// <see cref="IUserRoleStore{TUser}"/> explicit implementation below adapts a failure
    /// back into a throw only for hosts driving role assignment through
    /// <c>UserManager</c>, which has no channel to surface an <see cref="IdentityResult"/>
    /// from this operation.
    /// </summary>
    public async Task<IdentityResult> AddToRoleAsync(
        TUser user,
        string roleName,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(user);

        if (string.IsNullOrWhiteSpace(roleName))
            throw new ArgumentException("Role name cannot be null or empty.", nameof(roleName));

        // Defence in depth (#69/#41): assigning a role is an administrator-only operation,
        // independent of any UI [Authorize] guard. This is the primary escalation vector
        // (self-assigning Administrator), so it is refused for any non-admin caller —
        // including one reaching the store directly.
        if (!await authorizer.IsCurrentUserAdministratorAsync(cancellationToken))
            return NotAuthorized(
                await AdminRequiredMessageAsync(
                    "Assigning a role requires administrator authority.",
                    cancellationToken
                )
            );

        var normalizedRoleName = roleName.ToUpperInvariant();
        var role = await querySession
            .Query<Role>()
            .FirstOrDefaultAsync(
                role => role.NormalizedName == normalizedRoleName,
                cancellationToken
            )
            ?? throw new InvalidOperationException($"Role '{roleName}' does not exist.");

        using var session = documentStore.LightweightSession();
        session.Events.Append(
            user.StreamId,
            new RoleAssigned(
                user.UserId,
                role.RoleId,
                await currentUserService.GetCurrentUserIdAsync(cancellationToken)
            )
        );
        await session.SaveChangesAsync(cancellationToken);
        return IdentityResult.Success;
    }

    // IUserRoleStore<TUser> can only return Task, so a Failed result from the overload
    // above is adapted back into a throw here — the only channel UserManager understands.
    async Task IUserRoleStore<TUser>.AddToRoleAsync(
        TUser user,
        string roleName,
        CancellationToken cancellationToken
    )
    {
        var result = await AddToRoleAsync(user, roleName, cancellationToken);
        if (!result.Succeeded)
            throw new IdentityAuthorizationException(result.Errors.First().Description);
    }

    /// <summary>
    /// Removes a role assignment; see <see cref="AddToRoleAsync"/> for why this overload
    /// returns <see cref="IdentityResult"/> while the <see cref="IUserRoleStore{TUser}"/>
    /// explicit implementation below still throws.
    /// </summary>
    public async Task<IdentityResult> RemoveFromRoleAsync(
        TUser user,
        string roleName,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(user);

        if (string.IsNullOrWhiteSpace(roleName))
            throw new ArgumentException("Role name cannot be null or empty.", nameof(roleName));

        // Defence in depth (#69/#41): removing a role is an administrator-only operation,
        // independent of any UI [Authorize] guard.
        if (!await authorizer.IsCurrentUserAdministratorAsync(cancellationToken))
            return NotAuthorized(
                await AdminRequiredMessageAsync(
                    "Removing a role requires administrator authority.",
                    cancellationToken
                )
            );

        // Domain-layer invariant (defence in depth, independent of any UI [Authorize]):
        // the root user is the un-removable administrator anchor created during setup.
        // Stripping its Administrator role would orphan all admin access, so refuse it
        // here regardless of who initiates the call (#41).
        if (
            user.RootUser
            && string.Equals(roleName, RoleNames.Administrator, StringComparison.OrdinalIgnoreCase)
        )
        {
            throw new InvalidOperationException(
                "The root administrator cannot have the Administrator role removed."
            );
        }

        var normalizedRoleName = roleName.ToUpperInvariant();
        var role = await querySession
            .Query<Role>()
            .FirstOrDefaultAsync(
                role => role.NormalizedName == normalizedRoleName,
                cancellationToken
            )
            ?? throw new InvalidOperationException($"Role '{roleName}' does not exist.");

        using var session = documentStore.LightweightSession();
        session.Events.Append(
            user.StreamId,
            new RoleUnassigned(
                user.UserId,
                role.RoleId,
                await currentUserService.GetCurrentUserIdAsync(cancellationToken)
            )
        );
        await session.SaveChangesAsync(cancellationToken);
        return IdentityResult.Success;
    }

    // IUserRoleStore<TUser> can only return Task, so a Failed result from the overload
    // above is adapted back into a throw here — the only channel UserManager understands.
    async Task IUserRoleStore<TUser>.RemoveFromRoleAsync(
        TUser user,
        string roleName,
        CancellationToken cancellationToken
    )
    {
        var result = await RemoveFromRoleAsync(user, roleName, cancellationToken);
        if (!result.Succeeded)
            throw new IdentityAuthorizationException(result.Errors.First().Description);
    }

    public async Task<IList<string>> GetRolesAsync(TUser user, CancellationToken cancellationToken)
    {
        if (user.Roles.Count == 0)
            return [];

        var streamIds = user.Roles.Select(r => r.Value).ToArray();
        var roles = await querySession
            .Query<Role>()
            .Where(r => streamIds.Contains(r.StreamId))
            .ToListAsync(cancellationToken);

        return [.. roles.Select(r => r.Name).OfType<string>()];
    }

    public async Task<bool> IsInRoleAsync(
        TUser user,
        string roleName,
        CancellationToken cancellationToken
    )
    {
        var normalizedRoleName = roleName.ToUpperInvariant();
        var role = await querySession
            .Query<Role>()
            .FirstOrDefaultAsync(
                role => role.NormalizedName == normalizedRoleName,
                cancellationToken
            )
            ?? throw new InvalidOperationException($"Role '{roleName}' does not exist.");

        return user.Roles.Any(r => r == role.RoleId);
    }

    #region IUserLockoutStore

    public Task<DateTimeOffset?> GetLockoutEndDateAsync(
        TUser user,
        CancellationToken cancellationToken
    ) => Task.FromResult(user.LockoutEnd);

    public Task SetLockoutEndDateAsync(
        TUser user,
        DateTimeOffset? lockoutEnd,
        CancellationToken cancellationToken
    ) =>
        PersistLockoutStateAsync(
            user,
            current => (current.AccessFailedCount, lockoutEnd),
            cancellationToken
        );

    public async Task<int> IncrementAccessFailedCountAsync(
        TUser user,
        CancellationToken cancellationToken
    )
    {
        await PersistLockoutStateAsync(
            user,
            current => (current.AccessFailedCount + 1, current.LockoutEnd),
            cancellationToken
        );
        return user.AccessFailedCount;
    }

    public Task ResetAccessFailedCountAsync(TUser user, CancellationToken cancellationToken) =>
        PersistLockoutStateAsync(user, current => (0, current.LockoutEnd), cancellationToken);

    /// <summary>
    /// Atomically mutates the lockout state (failed-access counter and lockout
    /// window) on the user's event stream under an exclusive stream lock.
    /// <para>
    /// ASP.NET Identity splits a failed-login into an in-memory increment followed
    /// by a separate persist, so concurrent failures would otherwise each read the
    /// same counter and write the same value (last-writer-wins), never reaching the
    /// lockout threshold (#22). <c>AppendExclusive</c> takes a transaction-scoped
    /// advisory lock on the stream; the re-read below therefore observes the latest
    /// committed counter (the inline projection commits in the same transaction),
    /// so increments serialize and accumulate.
    /// </para>
    /// </summary>
    private async Task PersistLockoutStateAsync(
        TUser user,
        Func<User, (int AccessFailedCount, DateTimeOffset? LockoutEnd)> next,
        CancellationToken cancellationToken
    )
    {
        var userId = UserId.Parse(user.Id);

        using var session = documentStore.LightweightSession();

        await session.Events.AppendExclusive(userId.Value, cancellationToken);

        var current = await session.LoadAsync<User>(userId.Value, cancellationToken) ?? user;
        var (accessFailedCount, lockoutEnd) = next(current);

        user.AccessFailedCount = accessFailedCount;
        user.LockoutEnd = lockoutEnd;

        // Nothing actually changed — release the lock without churning the stream.
        if (accessFailedCount == current.AccessFailedCount && lockoutEnd == current.LockoutEnd)
            return;

        // Fine-grained events since v2.0.0 (#138): no more foreign-field echoing (the old
        // UserUpdated carried EmailConfirmed/TwoFactorEnabled/Deletable/LockoutEnabled only
        // because the projection applied them unconditionally) and no ContentVersion bump —
        // lockout counting is auto-managed, so it must never spuriously conflict with a
        // concurrent profile update (#70), same guarantee the old LockoutOnly flag gave.
        var events = new List<object>(2);

        if (accessFailedCount != current.AccessFailedCount)
            events.Add(
                new AccessFailedCountChanged(userId, accessFailedCount) { ChangedBy = userId }
            );

        if (lockoutEnd != current.LockoutEnd)
        {
            events.Add(
                lockoutEnd is { } end
                    ? new LockedOut(userId, end) { ChangedBy = userId }
                    : new LockoutCleared(userId) { ChangedBy = userId }
            );
        }

        session.Events.Append(userId.Value, events.ToArray());
        await session.SaveChangesAsync(cancellationToken);
    }

    public Task<int> GetAccessFailedCountAsync(TUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.AccessFailedCount);

    public Task<bool> GetLockoutEnabledAsync(TUser user, CancellationToken cancellationToken) =>
        Task.FromResult(user.LockoutEnabled);

    public Task SetLockoutEnabledAsync(
        TUser user,
        bool enabled,
        CancellationToken cancellationToken
    )
    {
        user.LockoutEnabled = enabled;
        return Task.CompletedTask;
    }

    #endregion IUserLockoutStore

    public async Task<IList<TUser>> GetUsersInRoleAsync(
        string roleName,
        CancellationToken cancellationToken
    )
    {
        var normalizedRoleName = roleName.ToUpperInvariant();
        var role = await querySession
            .Query<Role>()
            .FirstOrDefaultAsync(
                role => role.NormalizedName == normalizedRoleName,
                cancellationToken
            )
            ?? throw new InvalidOperationException($"Role '{roleName}' does not exist.");
        var roleId = role.RoleId;

        var userIds = (
            await querySession
                .Query<UserRoleAssignment>()
                .Where(userRole => userRole.RoleGuid == roleId)
                .Select(ura => ura.UserGuid)
                .ToListAsync(cancellationToken)
        ).ToArray();

        return
        [
            .. await querySession
                .Query<TUser>()
                .Where(user => userIds.Contains(user.StreamId))
                .ToListAsync(cancellationToken),
        ];
    }
}
