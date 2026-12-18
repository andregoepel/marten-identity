using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages.Manage;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Identity;
using NSubstitute;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages.Manage;

public sealed class EnableAuthenticatorTests : BunitContext
{
    private readonly User _user = new() { Email = "alice@example.com" };

    #region Helpers

    private (IRenderedComponent<EnableAuthenticator> Cut, UserManager<User> Um) Render(
        string? storedKey = "ABCDEFGHIJKLMNOPQ",
        int remainingRecoveryCodes = 0
    )
    {
        var um = this.UseSignedInUser(_user);
        um.GetAuthenticatorKeyAsync(_user).Returns(storedKey, "RESETKEY12345678");
        um.GetEmailAsync(_user).Returns(_user.Email);
        um.CountRecoveryCodesAsync(_user).Returns(remainingRecoveryCodes);
        um.GenerateNewTwoFactorRecoveryCodesAsync(_user, 10).Returns(["code-1", "code-2"]);
        return (Render<EnableAuthenticator>(), um);
    }

    private static async Task SubmitCodeAsync(IRenderedComponent<EnableAuthenticator> cut)
    {
        await cut.Find("input[name=VerificationCode]").ChangeAsync("123 456");
        await cut.Find("form").SubmitAsync();
    }

    #endregion

    [Fact]
    public void OnInit_StoredKey_ShowsFormattedSharedKey()
    {
        // Arrange / Act
        var (cut, _) = Render();

        // Assert
        Assert.Contains("abcd efgh ijkl mnop q", cut.Markup);
    }

    [Fact]
    public async Task OnInit_NoStoredKey_ResetsAuthenticatorKey()
    {
        // Arrange / Act
        var (cut, um) = Render(storedKey: null);

        // Assert
        await um.Received(1).ResetAuthenticatorKeyAsync(_user);
        Assert.Contains("rese tkey 1234 5678", cut.Markup);
    }

    [Fact]
    public void OnInit_UnknownUser_NavigatesToInvalidUser()
    {
        // Arrange
        this.UseSignedInUser(null);

        // Act
        Render<EnableAuthenticator>();

        // Assert
        Assert.EndsWith("/Account/InvalidUser", this.CurrentUri());
    }

    [Fact]
    public async Task Submit_InvalidCode_ShowsErrorAndKeepsTwoFactorDisabled()
    {
        // Arrange
        var (cut, um) = Render();
        um.VerifyTwoFactorTokenAsync(_user, Arg.Any<string>(), "123456").Returns(false);

        // Act
        await SubmitCodeAsync(cut);

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
        await um.DidNotReceive().SetTwoFactorEnabledAsync(_user, true);
    }

    [Fact]
    public async Task Submit_ValidCodeWithoutRecoveryCodes_ShowsNewRecoveryCodes()
    {
        // Arrange
        var (cut, um) = Render(remainingRecoveryCodes: 0);
        um.VerifyTwoFactorTokenAsync(_user, Arg.Any<string>(), "123456").Returns(true);

        // Act
        await SubmitCodeAsync(cut);

        // Assert
        await um.Received(1).SetTwoFactorEnabledAsync(_user, true);
        Assert.Contains("code-1", cut.Markup);
    }

    [Fact]
    public async Task Submit_ValidCodeWithRecoveryCodes_NavigatesToTwoFactorOverview()
    {
        // Arrange
        var (cut, um) = Render(remainingRecoveryCodes: 5);
        um.VerifyTwoFactorTokenAsync(_user, Arg.Any<string>(), "123456").Returns(true);

        // Act
        await SubmitCodeAsync(cut);

        // Assert
        Assert.EndsWith("/Account/Manage/TwoFactorAuthentication", this.CurrentUri());
        await um.DidNotReceive().GenerateNewTwoFactorRecoveryCodesAsync(_user, Arg.Any<int>());
    }
}
