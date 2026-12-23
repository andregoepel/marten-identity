using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AndreGoepel.Marten.Identity.Blazor.Components.Account;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account;

public sealed class IdentityComponentsEndpointRouteBuilderExtensionsTests : IAsyncDisposable
{
    private readonly User _user = new() { Email = "alice@example.com", UserName = "alice" };
    private readonly UserManager<User> _userManager = AuthenticatedUserContext.BuildUserManager();
    private readonly SignInManager<User> _signInManager;
    private readonly IAntiforgery _antiforgery = Substitute.For<IAntiforgery>();
    private readonly WebApplication _app;

    public IdentityComponentsEndpointRouteBuilderExtensionsTests()
    {
        _signInManager = Substitute.For<SignInManager<User>>(
            _userManager,
            Substitute.For<IHttpContextAccessor>(),
            Substitute.For<IUserClaimsPrincipalFactory<User>>(),
            Options.Create(new IdentityOptions()),
            Substitute.For<ILogger<SignInManager<User>>>(),
            Substitute.For<IAuthenticationSchemeProvider>(),
            Substitute.For<IUserConfirmation<User>>()
        );

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(_userManager);
        builder.Services.AddSingleton(_signInManager);
        builder.Services.AddSingleton(_antiforgery);
        builder.Services.AddSingleton(Substitute.For<AuthenticationStateProvider>());
        _app = builder.Build();
        _app.MapAdditionalIdentityEndpoints();
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    #region Helpers

    private async Task<HttpContext> InvokeAsync(
        string method,
        string path,
        Action<HttpContext>? configure = null
    )
    {
        var endpoint = ((IEndpointRouteBuilder)_app)
            .DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(e =>
                string.Equals(
                    "/" + e.RoutePattern.RawText?.TrimStart('/'),
                    path,
                    StringComparison.OrdinalIgnoreCase
                ) && e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains(method)
            );

        var context = new DefaultHttpContext { RequestServices = _app.Services };
        context.Request.Method = method;
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        context.User = new ClaimsPrincipal(
            new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, _user.Id)], "test")
        );
        configure?.Invoke(context);

        await endpoint.RequestDelegate!(context);
        return context;
    }

    private static string ReadBody(HttpContext context)
    {
        context.Response.Body.Position = 0;
        return new StreamReader(context.Response.Body).ReadToEnd();
    }

    private static void WithBody(HttpContext context, string body)
    {
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Request.ContentType = "application/json";
    }

    private void UserIsResolved() =>
        _userManager.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(_user);

    #endregion

    [Fact]
    public async Task Logout_UnsafeReturnUrl_SignsOutAndRedirectsHome()
    {
        // Act
        var context = await InvokeAsync("POST", "/Account/Logout", c =>
        {
            c.Request.ContentType = "application/x-www-form-urlencoded";
            c.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("returnUrl=%2F%2Fevil.com"));
        });

        // Assert
        await _signInManager.Received(1).SignOutAsync();
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.Equal("/", context.Response.Headers.Location.ToString());
    }

    [Fact]
    public async Task SignOutAndRedirect_CrossSiteRequest_DoesNotSignOut()
    {
        // Act
        var context = await InvokeAsync("GET", "/Account/SignOutAndRedirect", c =>
            c.Request.Headers["Sec-Fetch-Site"] = "cross-site"
        );

        // Assert
        await _signInManager.DidNotReceive().SignOutAsync();
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
    }

    [Fact]
    public async Task SignOutAndRedirect_SameOriginRequest_SignsOut()
    {
        // Act
        var context = await InvokeAsync("GET", "/Account/SignOutAndRedirect", c =>
            c.Request.Headers["Sec-Fetch-Site"] = "same-origin"
        );

        // Assert
        await _signInManager.Received(1).SignOutAsync();
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
    }

    [Fact]
    public async Task PasskeyCreationOptions_UnknownUser_ReturnsNotFound()
    {
        // Act
        var context = await InvokeAsync("POST", "/Account/PasskeyCreationOptions");

        // Assert
        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
    }

    [Fact]
    public async Task PasskeyCreationOptions_KnownUser_ReturnsOptionsJson()
    {
        // Arrange
        UserIsResolved();
        _userManager.GetUserIdAsync(_user).Returns(_user.Id);
        _userManager.GetUserNameAsync(_user).Returns("alice");
        _signInManager
            .MakePasskeyCreationOptionsAsync(Arg.Any<PasskeyUserEntity>())
            .Returns("{\"challenge\":\"abc\"}");

        // Act
        var context = await InvokeAsync("POST", "/Account/PasskeyCreationOptions");

        // Assert
        Assert.Equal("application/json", context.Response.ContentType);
        Assert.Equal("{\"challenge\":\"abc\"}", ReadBody(context));
        await _signInManager
            .Received(1)
            .MakePasskeyCreationOptionsAsync(
                Arg.Is<PasskeyUserEntity>(e => e.Id == _user.Id && e.Name == "alice")
            );
    }

    [Fact]
    public async Task PasskeyRequestOptions_WithUsername_IssuesGenericOptions()
    {
        // Arrange
        _signInManager.MakePasskeyRequestOptionsAsync(null).Returns("{\"generic\":true}");

        // Act
        var context = await InvokeAsync("POST", "/Account/PasskeyRequestOptions", c =>
            c.Request.QueryString = new QueryString("?username=alice")
        );

        // Assert
        Assert.Equal("{\"generic\":true}", ReadBody(context));
        await _userManager.DidNotReceive().FindByNameAsync(Arg.Any<string>());
    }

    [Theory]
    [InlineData("succeeded", "/Account/Manage")]
    [InlineData("lockedout", "/Account/Lockout")]
    [InlineData("twofactor", "/Account/LoginWith2fa?returnUrl=%2FAccount%2FManage")]
    public async Task PasskeyAssertion_SignInResult_ReturnsNextLocation(
        string outcome,
        string expected
    )
    {
        // Arrange
        var result = outcome switch
        {
            "succeeded" => SignInResult.Success,
            "lockedout" => SignInResult.LockedOut,
            _ => SignInResult.TwoFactorRequired,
        };
        _signInManager.PasskeySignInAsync("{\"id\":\"cred\"}").Returns(result);

        // Act
        var context = await InvokeAsync("POST", "/Account/PasskeyAssertion", c =>
        {
            WithBody(c, "{\"id\":\"cred\"}");
            c.Request.QueryString = new QueryString("?returnUrl=%2FAccount%2FManage");
        });

        // Assert
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal(expected, ReadBody(context));
    }

    [Fact]
    public async Task PasskeyAssertion_Failed_ReturnsBadRequest()
    {
        // Arrange
        _signInManager.PasskeySignInAsync(Arg.Any<string>()).Returns(SignInResult.Failed);

        // Act
        var context = await InvokeAsync("POST", "/Account/PasskeyAssertion", c =>
            WithBody(c, "{}")
        );

        // Assert
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
    }

    [Fact]
    public async Task PasskeyAttestation_UnknownUser_ReturnsUnauthorized()
    {
        // Act
        var context = await InvokeAsync("POST", "/Account/Manage/PasskeyAttestation", c =>
            WithBody(c, "{}")
        );

        // Assert
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    [Fact]
    public async Task PasskeyAttestation_FailedAttestation_ReturnsBadRequestWithMessage()
    {
        // Arrange
        UserIsResolved();
        _signInManager
            .PerformPasskeyAttestationAsync(Arg.Any<string>())
            .Returns(PasskeyAttestationResult.Fail(new PasskeyException("bad attestation")));

        // Act
        var context = await InvokeAsync("POST", "/Account/Manage/PasskeyAttestation", c =>
            WithBody(c, "{}")
        );

        // Assert
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        Assert.Equal("bad attestation", ReadBody(context));
    }

    [Fact]
    public async Task ResetAuthenticator_UnknownUser_ReturnsNotFound()
    {
        // Act
        var context = await InvokeAsync("POST", "/Account/Manage/ResetAuthenticator/ConfirmReset");

        // Assert
        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
    }

    [Fact]
    public async Task ResetAuthenticator_KnownUser_DisablesTwoFactorAndResetsKey()
    {
        // Arrange
        UserIsResolved();
        _userManager.GetUserIdAsync(_user).Returns(_user.Id);

        // Act
        var context = await InvokeAsync("POST", "/Account/Manage/ResetAuthenticator/ConfirmReset");

        // Assert
        await _userManager.Received(1).SetTwoFactorEnabledAsync(_user, false);
        await _userManager.Received(1).ResetAuthenticatorKeyAsync(_user);
        await _signInManager.Received(1).RefreshSignInAsync(_user);
        Assert.Equal(StatusCodes.Status302Found, context.Response.StatusCode);
        Assert.EndsWith(
            "Account/Manage/EnableAuthenticator",
            context.Response.Headers.Location.ToString()
        );
    }

    [Fact]
    public async Task DownloadPersonalData_UnknownUser_ReturnsNotFound()
    {
        // Act
        var context = await InvokeAsync("POST", "/Account/Manage/DownloadPersonalData");

        // Assert
        Assert.Equal(StatusCodes.Status404NotFound, context.Response.StatusCode);
    }

    [Fact]
    public async Task DownloadPersonalData_KnownUser_ExportsStatusInsteadOfAuthenticatorKey()
    {
        // Arrange
        UserIsResolved();
        _user.AuthenticatorKey = "SECRETSEED";
        _userManager.GetUserIdAsync(_user).Returns(_user.Id);
        _userManager.GetTwoFactorEnabledAsync(_user).Returns(true);

        // Act
        var context = await InvokeAsync("POST", "/Account/Manage/DownloadPersonalData");

        // Assert
        var body = ReadBody(context);
        var data = JsonSerializer.Deserialize<Dictionary<string, string>>(body)!;
        Assert.Equal("application/json", context.Response.ContentType);
        Assert.Equal("enabled", data["Two-factor authentication"]);
        Assert.DoesNotContain("SECRETSEED", body, StringComparison.Ordinal);
    }

    private void AntiforgeryRejects() =>
        _antiforgery
            .ValidateRequestAsync(Arg.Any<HttpContext>())
            .Returns(Task.FromException(new AntiforgeryValidationException("Missing token.")));

    [Fact]
    public async Task ResetAuthenticator_InvalidAntiforgeryToken_RejectsWithoutResetting()
    {
        // Arrange
        UserIsResolved();
        AntiforgeryRejects();

        // Act
        var context = await InvokeAsync("POST", "/Account/Manage/ResetAuthenticator/ConfirmReset");

        // Assert
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        await _userManager
            .DidNotReceive()
            .SetTwoFactorEnabledAsync(Arg.Any<User>(), Arg.Any<bool>());
        await _userManager.DidNotReceive().ResetAuthenticatorKeyAsync(Arg.Any<User>());
    }

    [Fact]
    public async Task DownloadPersonalData_InvalidAntiforgeryToken_RejectsWithoutExporting()
    {
        // Arrange
        UserIsResolved();
        AntiforgeryRejects();

        // Act
        var context = await InvokeAsync("POST", "/Account/Manage/DownloadPersonalData");

        // Assert
        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        await _userManager.DidNotReceive().GetUserIdAsync(Arg.Any<User>());
    }

    [Fact]
    public async Task DownloadPersonalData_ValidAntiforgeryToken_IsValidatedThenExports()
    {
        // Arrange
        UserIsResolved();
        _userManager.GetUserIdAsync(_user).Returns(_user.Id);

        // Act
        var context = await InvokeAsync("POST", "/Account/Manage/DownloadPersonalData");

        // Assert
        await _antiforgery.Received(1).ValidateRequestAsync(Arg.Any<HttpContext>());
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }
}
