using AndreGoepel.Marten.Identity.IntegrationTests.Infrastructure;
using AndreGoepel.Marten.Identity.IntegrationTests.Users;
using AndreGoepel.Marten.Identity.Roles;
using AndreGoepel.Marten.Identity.Roles.Events;
using AndreGoepel.Marten.Identity.Services;
using AndreGoepel.Marten.Identity.Users;
using Marten;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;

namespace AndreGoepel.Marten.Identity.IntegrationTests.Roles;

/// <summary>
/// Defence-in-depth authorization enforced inside <see cref="RoleStore{TRole}"/>, plus the
/// diagnostics that make the fail-closed rejection self-explanatory (#101). The rejection
/// must distinguish "not an administrator" from "nobody is authenticated" so a consumer
/// running a first-run bootstrap is steered to <see cref="IIdentityAuthorizer.BeginSystemScope"/>
/// instead of hunting for a missing role assignment on a user that does not exist yet.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class RoleStoreAuthorizationTests(MartenFixture fixture) : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await fixture.ResetAsync(Ct);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task CreateAsync_NonAdminActor_ReturnsNotAuthorizedWithoutBootstrapHint()
    {
        // Arrange
        var (store, _) = BuildEnforcing(UserId.New()); // identified, but not an admin

        // Act
        var result = await store.CreateAsync(new Role { Name = "Member" }, Ct);

        // Assert
        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Errors, e => e.Code == "NotAuthorized");
        Assert.Contains("administrator authority", error.Description);
        Assert.DoesNotContain("BeginSystemScope", error.Description);
    }

    [Fact]
    public async Task CreateAsync_AnonymousActor_ReturnsNotAuthorizedNamingBeginSystemScope()
    {
        // Arrange
        var (store, _) = BuildEnforcing(default); // Guid.Empty — the first-run bootstrap trap

        // Act
        var result = await store.CreateAsync(new Role { Name = "Member" }, Ct);

        // Assert
        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Errors, e => e.Code == "NotAuthorized");
        Assert.Contains("No user is authenticated", error.Description);
        Assert.Contains("BeginSystemScope", error.Description);
    }

    [Fact]
    public async Task CreateAsync_AdminActor_Succeeds()
    {
        // Arrange
        var admin = await SeedAdminAsync();
        var (store, _) = BuildEnforcing(admin);

        // Act
        var result = await store.CreateAsync(new Role { Name = "Member" }, Ct);

        // Assert
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task CreateAsync_WithinSystemScope_Succeeds()
    {
        // Arrange
        var (store, authorizer) = BuildEnforcing(default); // no authenticated caller

        // Act
        IdentityResult result;
        using (authorizer.BeginSystemScope())
        {
            result = await store.CreateAsync(new Role { Name = "Member" }, Ct);
        }

        // Assert
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task CreateAsync_WithinSystemScopeNoRazorCircuit_Succeeds()
    {
        // The headless-seeding case (e.g. a consumer creating default roles at startup): with no
        // Razor circuit the real CurrentUserService cannot resolve a user, so it must not throw.
        // BeginSystemScope grants authority; the creator is stamped as the empty (system) UserId.
        // Arrange
        var currentUserService = new CurrentUserService(new ThrowingAuthStateProvider());
        var authorizer = new IdentityAuthorizer(currentUserService, fixture.Store.QuerySession());
        var store = new RoleStore<Role>(
            fixture.Store.LightweightSession(),
            currentUserService,
            authorizer,
            NullLogger<RoleStore<Role>>.Instance
        );

        // Act
        IdentityResult result;
        using (authorizer.BeginSystemScope())
        {
            result = await store.CreateAsync(new Role { Name = "Member" }, Ct);
        }

        // Assert
        Assert.True(result.Succeeded);
        var created = await fixture
            .Store.QuerySession()
            .Query<Role>()
            .FirstOrDefaultAsync(r => r.NormalizedName == "MEMBER", Ct);
        Assert.NotNull(created);
    }

    private (RoleStore<Role> Store, IIdentityAuthorizer Authorizer) BuildEnforcing(UserId actor)
    {
        var currentUserService = UserStoreTestHelpers.CurrentUserServiceFor(actor);
        var authorizer = new IdentityAuthorizer(currentUserService, fixture.Store.QuerySession());
        var store = new RoleStore<Role>(
            fixture.Store.LightweightSession(),
            currentUserService,
            authorizer,
            NullLogger<RoleStore<Role>>.Instance
        );
        return (store, authorizer);
    }

    private async Task<UserId> SeedAdminAsync()
    {
        // Root creation auto-assigns Administrator via direct event append (not the guarded
        // path), so it needs no existing admin.
        var store = UserStoreTestHelpers.BuildStore(fixture.Store);
        var root = UserStoreTestHelpers.NewUser("root@example.com");
        root.RootUser = true;
        await store.CreateAsync(root, Ct);
        return root.UserId;
    }

    // Mirrors the server AuthenticationStateProvider's behaviour when resolved with no Razor
    // component in scope — as during headless startup seeding.
    private sealed class ThrowingAuthStateProvider : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            throw new InvalidOperationException(
                "Do not call GetAuthenticationStateAsync outside of the DI scope for a Razor component."
            );
    }
}
