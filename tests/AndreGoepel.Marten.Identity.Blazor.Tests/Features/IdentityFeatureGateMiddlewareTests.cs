using AndreGoepel.Marten.Identity.Blazor.Features;
using Microsoft.AspNetCore.Http;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Features;

public class IdentityFeatureGateMiddlewareTests
{
    [Theory]
    [InlineData("/Account/Register")]
    [InlineData("/Account/RegisterConfirmation")]
    [InlineData("/Account/ResendEmailConfirmation")]
    public async Task RegistrationDisabled_PageNavigation_RedirectsToLogin(string path)
    {
        // Arrange
        var (mw, ctx, called) = Build(path, secFetchDest: "document");

        // Act
        await mw.Invoke(ctx, Provider(new() { UserRegistration = false }));

        // Assert
        Assert.Equal("/Account/Login", ctx.Response.Headers.Location.ToString());
        Assert.False(called.Value);
    }

    [Fact]
    public async Task RegistrationDisabled_FetchRequest_Returns404()
    {
        // Arrange
        var (mw, ctx, called) = Build("/Account/Register", secFetchDest: "empty");

        // Act
        await mw.Invoke(ctx, Provider(new() { UserRegistration = false }));

        // Assert
        Assert.Equal(StatusCodes.Status404NotFound, ctx.Response.StatusCode);
        Assert.False(called.Value);
    }

    [Fact]
    public async Task Registration_Enabled_PassesThrough()
    {
        // Arrange
        var (mw, ctx, called) = Build("/Account/Register", secFetchDest: "document");

        // Act
        await mw.Invoke(ctx, Provider(new() { UserRegistration = true }));

        // Assert
        Assert.True(called.Value);
    }

    [Theory]
    [InlineData("/Account/Manage/TwoFactorAuthentication")]
    [InlineData("/Account/Manage/EnableAuthenticator")]
    [InlineData("/Account/Manage/Disable2fa")]
    [InlineData("/Account/Manage/GenerateRecoveryCodes")]
    [InlineData("/Account/Manage/ResetAuthenticator")]
    [InlineData("/Account/Manage/ResetAuthenticator/ConfirmReset")]
    public async Task TwoFactorSetup_Disabled_IsBlocked(string path)
    {
        // Arrange
        var (mw, ctx, called) = Build(path, secFetchDest: "empty");

        // Act
        await mw.Invoke(ctx, Provider(new() { TwoFactor = false }));

        // Assert
        Assert.Equal(StatusCodes.Status404NotFound, ctx.Response.StatusCode);
        Assert.False(called.Value);
    }

    [Theory]
    [InlineData("/Account/LoginWith2fa")]
    [InlineData("/Account/LoginWithRecoveryCode")]
    public async Task TwoFactorLoginChallenge_NotGated_EvenWhenDisabled(string path)
    {
        // Arrange
        // Graceful gating (#66): a user who already enrolled must still be able to complete
        // the login-time 2FA challenge even after the feature is turned off.
        var (mw, ctx, called) = Build(path, secFetchDest: "document");

        // Act
        await mw.Invoke(ctx, Provider(new() { TwoFactor = false }));

        // Assert
        Assert.True(called.Value);
    }

    [Theory]
    [InlineData("/Account/Manage/Passkeys")]
    [InlineData("/Account/Manage/Passkeys/Create")]
    [InlineData("/Account/Manage/Passkeys/Rename/abc")]
    [InlineData("/Account/Manage/PasskeyAttestation")]
    [InlineData("/Account/PasskeyCreationOptions")]
    [InlineData("/Account/PasskeyRequestOptions")]
    [InlineData("/Account/PasskeyAssertion")]
    public async Task Passkey_Disabled_IsBlocked(string path)
    {
        // Arrange
        var (mw, ctx, called) = Build(path, secFetchDest: "empty");

        // Act
        await mw.Invoke(ctx, Provider(new() { Passkey = false }));

        // Assert
        Assert.Equal(StatusCodes.Status404NotFound, ctx.Response.StatusCode);
        Assert.False(called.Value);
    }

    [Theory]
    [InlineData("/Account/Register/", false)]
    [InlineData("/Account/RegisterConfirmation/", false)]
    [InlineData("/Account/PasskeyAssertion/", true)]
    [InlineData("/Account/Manage/EnableAuthenticator/", true)]
    [InlineData("/Account/Manage/Passkeys/", true)]
    public async Task TrailingSlash_DisabledFeature_StillBlocked(string path, bool passkey)
    {
        // Arrange
        // Endpoint and interactive routing ignore a trailing slash, so the gate must match
        // slash-insensitively — an exact comparison let "/Account/Register/" slip past (MIB-2).
        var (mw, ctx, called) = Build(path, secFetchDest: "empty");
        var flags = passkey
            ? new IdentityFeatureFlags { Passkey = false, TwoFactor = false }
            : new IdentityFeatureFlags { UserRegistration = false };

        // Act
        await mw.Invoke(ctx, Provider(flags));

        // Assert
        Assert.Equal(StatusCodes.Status404NotFound, ctx.Response.StatusCode);
        Assert.False(called.Value);
    }

    [Fact]
    public async Task TrailingSlash_RegistrationDisabled_PageNavigation_RedirectsToLogin()
    {
        // Arrange
        var (mw, ctx, called) = Build("/Account/Register/", secFetchDest: "document");

        // Act
        await mw.Invoke(ctx, Provider(new() { UserRegistration = false }));

        // Assert
        Assert.Equal("/Account/Login", ctx.Response.Headers.Location.ToString());
        Assert.False(called.Value);
    }

    [Theory]
    [InlineData("/Account/Login")]
    [InlineData("/Account/ForgotPassword")]
    [InlineData("/Account/Manage/Profile")]
    [InlineData("/dashboard")]
    // AcceptInvitation is the admin-invite counterpart to Register. It must stay reachable
    // precisely when registration is off, or disabling self-service signup would also
    // disable the only supported way to add a user (#100).
    [InlineData("/Account/AcceptInvitation")]
    public async Task UngatedPaths_AllFeaturesDisabled_AlwaysPassThrough(string path)
    {
        // Arrange
        var (mw, ctx, called) = Build(path, secFetchDest: "document");

        // Act
        // Everything off, but these paths are not feature-gated.
        await mw.Invoke(
            ctx,
            Provider(
                new()
                {
                    UserRegistration = false,
                    TwoFactor = false,
                    Passkey = false,
                }
            )
        );

        // Assert
        Assert.True(called.Value);
    }

    private static (
        IdentityFeatureGateMiddleware Middleware,
        DefaultHttpContext Context,
        Box<bool> Called
    ) Build(string path, string? secFetchDest)
    {
        var called = new Box<bool>();
        var middleware = new IdentityFeatureGateMiddleware(_ =>
        {
            called.Value = true;
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        if (secFetchDest is not null)
            context.Request.Headers["Sec-Fetch-Dest"] = secFetchDest;
        return (middleware, context, called);
    }

    private static StubProvider Provider(IdentityFeatureFlags flags) => new StubProvider(flags);

    private sealed class StubProvider(IdentityFeatureFlags flags) : IIdentityFeatureProvider
    {
        public ValueTask<IdentityFeatureFlags> GetAsync(
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult(flags);
    }

    private sealed class Box<T>
    {
        public T Value { get; set; } = default!;
    }
}
