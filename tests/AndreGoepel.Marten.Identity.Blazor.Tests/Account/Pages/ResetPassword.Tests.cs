using System.Text;
using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Security;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages;

public class ResetPasswordTests : BunitContext
{
    #region Helpers

    private static UserManager<User> BuildUserManager()
    {
        var store = Substitute.For<IUserStore<User>>();
        return Substitute.For<UserManager<User>>(
            store,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!
        );
    }

    private static string Encode(string token) =>
        WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    private ILoginAttemptLimiter _limiter = default!;

    private IRenderedComponent<ResetPassword> Render(UserManager<User> userManager, string? code)
    {
        this.UseLooseJSInterop();
        Services.AddSingleton(userManager);
        Services.AddSingleton(new NotificationService());
        _limiter = Services.AddLoginThrottling();

        var nav = Services.GetRequiredService<NavigationManager>();
        var url =
            "/Account/ResetPassword"
            + (code is not null ? $"?Code={Uri.EscapeDataString(Encode(code))}" : "");
        nav.NavigateTo(url);

        return Render<ResetPassword>();
    }

    #endregion

    #region Missing code

    [Fact]
    public void ResetPassword_MissingCode_ShowsInvalidLinkAlert()
    {
        // Arrange / Act
        var cut = Render(BuildUserManager(), code: null);

        // Assert
        Assert.Contains("invalid", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResetPassword_MissingCode_ShowsRequestNewLinkButton()
    {
        // Arrange / Act
        var cut = Render(BuildUserManager(), code: null);

        // Assert
        Assert.Contains("Request new link", cut.Markup);
    }

    [Fact]
    public void ResetPassword_MissingCodeRequestNewLinkButtonClick_NavigatesToForgotPassword()
    {
        // Arrange
        var cut = Render(BuildUserManager(), code: null);

        // Act
        cut.Find("button").Click();

        // Assert
        var nav = Services.GetRequiredService<NavigationManager>();
        Assert.Equal("http://localhost/Account/ForgotPassword", nav.Uri);
    }

    #endregion

    #region Valid code

    [Fact]
    public void ResetPassword_ValidCode_ShowsForm()
    {
        // Arrange / Act
        var cut = Render(BuildUserManager(), code: "valid-reset-token");

        // Assert
        Assert.Contains("Reset password", cut.Markup);
        Assert.DoesNotContain("invalid", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    #endregion
    #region Submit

    private const string NewPassword = "Fresh-Passw0rd!";

    private static async Task SubmitAsync(IRenderedComponent<ResetPassword> cut)
    {
        await cut.Find("input[name=Email]").ChangeAsync("alice@example.com");
        await cut.Find("input[name=Password]").ChangeAsync(NewPassword);
        await cut.Find("input[name=ConfirmPassword]").ChangeAsync(NewPassword);
        await cut.Find("form").SubmitAsync();
    }

    [Fact]
    public async Task Submit_UnknownEmail_NavigatesToConfirmationWithoutReset()
    {
        // Arrange
        var um = BuildUserManager();
        var cut = Render(um, code: "valid-reset-token");

        // Act
        await SubmitAsync(cut);

        // Assert
        await um.DidNotReceiveWithAnyArgs().ResetPasswordAsync(default!, default!, default!);
        Assert.EndsWith(
            "/Account/ResetPasswordConfirmation",
            Services.GetRequiredService<NavigationManager>().Uri
        );
    }

    [Fact]
    public async Task Submit_ResetSucceeds_NavigatesToConfirmation()
    {
        // Arrange
        var um = BuildUserManager();
        var user = new User { Email = "alice@example.com" };
        um.FindByEmailAsync("alice@example.com").Returns(user);
        um.ResetPasswordAsync(user, "valid-reset-token", NewPassword)
            .Returns(IdentityResult.Success);
        var cut = Render(um, code: "valid-reset-token");

        // Act
        await SubmitAsync(cut);

        // Assert
        await um.Received(1).ResetPasswordAsync(user, "valid-reset-token", NewPassword);
        Assert.EndsWith(
            "/Account/ResetPasswordConfirmation",
            Services.GetRequiredService<NavigationManager>().Uri
        );
    }

    [Fact]
    public async Task Submit_ResetFailsWithInvalidToken_NavigatesToConfirmationWithoutRevealing()
    {
        // Arrange
        // An existing address with a bad/expired token must be indistinguishable from an
        // unknown address, which already redirects to the confirmation page (MIB-8). An
        // inline error here would otherwise confirm the account exists.
        var um = BuildUserManager();
        var user = new User { Email = "alice@example.com" };
        um.FindByEmailAsync("alice@example.com").Returns(user);
        um.ResetPasswordAsync(user, Arg.Any<string>(), Arg.Any<string>())
            .Returns(
                IdentityResult.Failed(
                    new IdentityError { Code = "InvalidToken", Description = "token expired" }
                )
            );
        var cut = Render(um, code: "valid-reset-token");

        // Act
        await SubmitAsync(cut);

        // Assert
        var notifications = Services.GetRequiredService<NotificationService>();
        Assert.Empty(notifications.Messages);
        Assert.EndsWith(
            "/Account/ResetPasswordConfirmation",
            Services.GetRequiredService<NavigationManager>().Uri
        );
    }

    [Fact]
    public async Task Submit_ResetFailsWithPasswordPolicy_ShowsErrors()
    {
        // Arrange
        // Password-policy errors describe the submitted password, not whether the account
        // exists, so they are surfaced to help a legitimate reset succeed.
        var um = BuildUserManager();
        var user = new User { Email = "alice@example.com" };
        um.FindByEmailAsync("alice@example.com").Returns(user);
        um.ResetPasswordAsync(user, Arg.Any<string>(), Arg.Any<string>())
            .Returns(
                IdentityResult.Failed(
                    new IdentityError { Code = "PasswordTooShort", Description = "too short" }
                )
            );
        var cut = Render(um, code: "valid-reset-token");

        // Act
        await SubmitAsync(cut);

        // Assert
        var notifications = Services.GetRequiredService<NotificationService>();
        Assert.Contains(notifications.Messages, m => m.Detail == "too short");
    }

    [Fact]
    public async Task Submit_WhenThrottled_NavigatesToConfirmationWithoutResetting()
    {
        // Arrange — the limiter blocks the reset submission.
        var um = BuildUserManager();
        var user = new User { Email = "alice@example.com" };
        um.FindByEmailAsync("alice@example.com").Returns(user);
        var cut = Render(um, code: "valid-reset-token");
        _limiter.Block();

        // Act
        await SubmitAsync(cut);

        // Assert — same confirmation page as the unknown-address path, no reset attempted, no
        // enumeration oracle (MIB-8).
        await um.DidNotReceiveWithAnyArgs().ResetPasswordAsync(default!, default!, default!);
        Assert.Empty(Services.GetRequiredService<NotificationService>().Messages);
        Assert.EndsWith(
            "/Account/ResetPasswordConfirmation",
            Services.GetRequiredService<NavigationManager>().Uri
        );
    }

    [Fact]
    public async Task Submit_ResetSucceeds_RegistersSuccessWithLimiter()
    {
        // Arrange
        var um = BuildUserManager();
        var user = new User { Email = "alice@example.com" };
        um.FindByEmailAsync("alice@example.com").Returns(user);
        um.ResetPasswordAsync(user, "valid-reset-token", NewPassword)
            .Returns(IdentityResult.Success);
        var cut = Render(um, code: "valid-reset-token");

        // Act
        await SubmitAsync(cut);

        // Assert
        _limiter.Received(1).RegisterSuccess(Arg.Any<LoginAttemptKey>());
    }

    #endregion
}
