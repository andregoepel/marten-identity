using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Http;
using AndreGoepel.Marten.Identity.Security;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages;

public class LoginFormTests : BunitContext
{
    #region Helpers

    private static UserManager<User> BuildUserManager() =>
        Substitute.For<UserManager<User>>(
            Substitute.For<IUserStore<User>>(),
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!
        );

    private static SignInManager<User> BuildSignInManager(UserManager<User> userManager) =>
        Substitute.For<SignInManager<User>>(
            userManager,
            Substitute.For<IHttpContextAccessor>(),
            Substitute.For<IUserClaimsPrincipalFactory<User>>(),
            Options.Create(new IdentityOptions()),
            Substitute.For<ILogger<SignInManager<User>>>(),
            Substitute.For<IAuthenticationSchemeProvider>(),
            Substitute.For<IUserConfirmation<User>>()
        );

    private ILoginAttemptLimiter _limiter = default!;

    private (IRenderedComponent<LoginForm> Cut, UserManager<User> Um) Render(
        Action<UserManager<User>, SignInManager<User>>? configure = null
    )
    {
        this.UseLooseJSInterop();
        var um = BuildUserManager();
        var sm = BuildSignInManager(um);
        configure?.Invoke(um, sm);
        Services.AddSingleton(um);
        Services.AddSingleton(sm);
        Services.AddSingleton(new NotificationService());
        Services.AddSingleton(Substitute.For<ILogger<Login>>());
        Services.AddSingleton(new LoginTokenProtector(DataProtectionProvider.Create("Tests")));
        Services.AddSingleton<IPasswordHasher<User>>(new PasswordHasher<User>());
        _limiter = Services.AddLoginThrottling(clientAddress: "203.0.113.5");
        var cut = Render<LoginForm>();
        return (cut, um);
    }

    private NotificationService Notifications => Services.GetRequiredService<NotificationService>();

    private NavigationManager Nav => Services.GetRequiredService<NavigationManager>();

    private static async Task SubmitAsync(
        IRenderedComponent<LoginForm> cut,
        string email = "alice@example.com",
        string password = "pw"
    )
    {
        await cut.Find("input[name=Email]").ChangeAsync(email);
        await cut.Find("input[name=Password]").ChangeAsync(password);
        await cut.Find("form").SubmitAsync();
    }

    #endregion

    [Fact]
    public void LoginForm_OnRender_ShowsEmailPasswordRememberMeAndSubmitFields()
    {
        // Arrange / Act
        var (cut, _) = Render();

        // Assert
        Assert.NotNull(cut.Find("input[name=Email]"));
        Assert.NotNull(cut.Find("input[name=Password]"));
        Assert.NotNull(cut.Find("input[name=RememberMe]"));
    }

    [Fact]
    public async Task Submit_UnknownEmail_ShowsErrorNotificationWithoutNavigating()
    {
        // Arrange
        var startUri = "http://localhost/";
        var (cut, _) = Render(
            (um, _) => um.FindByEmailAsync(Arg.Any<string>()).Returns((User?)null)
        );

        // Act
        await SubmitAsync(cut);

        // Assert
        Assert.Single(Notifications.Messages);
        Assert.Equal(startUri, Nav.Uri);
    }

    [Fact]
    public async Task Submit_LockedOutUser_NavigatesToLockout()
    {
        // Arrange
        var user = new User { Email = "alice@example.com" };
        var (cut, _) = Render(
            (um, sm) =>
            {
                um.FindByEmailAsync(Arg.Any<string>()).Returns(user);
                sm.CanSignInAsync(user).Returns(true);
                um.IsLockedOutAsync(user).Returns(true);
            }
        );

        // Act
        await SubmitAsync(cut);

        // Assert
        Assert.EndsWith("Account/Lockout", Nav.Uri);
    }

    [Fact]
    public async Task Submit_WrongPassword_NotifiesAndCallsAccessFailed()
    {
        // Arrange
        var user = new User { Email = "alice@example.com" };
        var (cut, um) = Render(
            (um, sm) =>
            {
                um.FindByEmailAsync(Arg.Any<string>()).Returns(user);
                sm.CanSignInAsync(user).Returns(true);
                um.IsLockedOutAsync(user).Returns(false);
                um.CheckPasswordAsync(user, Arg.Any<string>()).Returns(false);
            }
        );

        // Act
        await SubmitAsync(cut);

        // Assert
        Assert.Single(Notifications.Messages);
        await um.Received(1).AccessFailedAsync(user);
    }

    [Fact]
    public async Task Submit_ValidCreds_PostsHandoffTokenWithoutExposingItInUrl()
    {
        // Arrange
        var user = new User { Email = "alice@example.com" };
        var (cut, _) = Render(
            (um, sm) =>
            {
                um.FindByEmailAsync(Arg.Any<string>()).Returns(user);
                sm.CanSignInAsync(user).Returns(true);
                um.IsLockedOutAsync(user).Returns(false);
                um.CheckPasswordAsync(user, Arg.Any<string>()).Returns(true);
            }
        );

        // Act
        await SubmitAsync(cut);

        // Assert — the handoff is a POST to /login carrying the handle in the body (#40)
        var form = cut.Find("form[action='/login']");
        Assert.Equal("post", form.GetAttribute("method"));

        var tokenInput = form.QuerySelector("input[name=token]");
        Assert.NotNull(tokenInput);
        Assert.False(string.IsNullOrEmpty(tokenInput.GetAttribute("value")));

        // and the handle never appears in the URL
        Assert.DoesNotContain("token=", Nav.Uri);
    }

    [Fact]
    public async Task Submit_WrongPassword_RegistersFailureWithLimiter()
    {
        // Arrange
        var user = new User { Email = "alice@example.com" };
        var (cut, _) = Render(
            (um, sm) =>
            {
                um.FindByEmailAsync(Arg.Any<string>()).Returns(user);
                sm.CanSignInAsync(user).Returns(true);
                um.IsLockedOutAsync(user).Returns(false);
                um.CheckPasswordAsync(user, Arg.Any<string>()).Returns(false);
            }
        );

        // Act
        await SubmitAsync(cut);

        // Assert
        _limiter.Received(1).RegisterFailure(Arg.Any<LoginAttemptKey>());
        _limiter.DidNotReceive().RegisterSuccess(Arg.Any<LoginAttemptKey>());
    }

    [Fact]
    public async Task Submit_ValidCreds_RegistersSuccessWithLimiter()
    {
        // Arrange
        var user = new User { Email = "alice@example.com" };
        var (cut, _) = Render(
            (um, sm) =>
            {
                um.FindByEmailAsync(Arg.Any<string>()).Returns(user);
                sm.CanSignInAsync(user).Returns(true);
                um.IsLockedOutAsync(user).Returns(false);
                um.CheckPasswordAsync(user, Arg.Any<string>()).Returns(true);
            }
        );

        // Act
        await SubmitAsync(cut);

        // Assert
        _limiter.Received(1).RegisterSuccess(Arg.Any<LoginAttemptKey>());
    }

    [Fact]
    public async Task Submit_WhenThrottled_ShowsGenericErrorAndNeverTouchesStore()
    {
        // Arrange — the limiter reports the attempt as blocked before any store lookup.
        var (cut, um) = Render();
        _limiter.Block();

        // Act
        await SubmitAsync(cut);

        // Assert — same generic error as every other failure (non-enumerating), no store hit,
        // and no sign-in handoff produced.
        Assert.Single(Notifications.Messages);
        Assert.Equal(NotificationSeverity.Error, Notifications.Messages[0].Severity);
        await um.DidNotReceive().FindByEmailAsync(Arg.Any<string>());
        _limiter.DidNotReceive().RegisterFailure(Arg.Any<LoginAttemptKey>());
        Assert.Empty(cut.FindAll("input[name=token]"));
    }
}
