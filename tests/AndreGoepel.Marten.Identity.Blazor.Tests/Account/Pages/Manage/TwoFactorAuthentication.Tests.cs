using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages.Manage;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using NSubstitute;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages.Manage;

public sealed class TwoFactorAuthenticationTests : BunitContext
{
    private readonly User _user = new() { Email = "alice@example.com" };

    #region Helpers

    private IRenderedComponent<TwoFactorAuthentication> Render(
        bool enabled,
        int recoveryCodesLeft,
        string? authenticatorKey = "KEY"
    )
    {
        var um = this.UseSignedInUser(_user);
        um.GetAuthenticatorKeyAsync(_user).Returns(authenticatorKey);
        um.GetTwoFactorEnabledAsync(_user).Returns(enabled);
        um.CountRecoveryCodesAsync(_user).Returns(recoveryCodesLeft);
        return Render<TwoFactorAuthentication>();
    }

    #endregion

    [Fact]
    public void OnInit_UnknownUser_RedirectsToLogin()
    {
        // Arrange
        this.UseSignedInUser(null);

        // Act
        Render<TwoFactorAuthentication>();

        // Assert
        Assert.EndsWith("/Account/Login", this.CurrentUri());
    }

    [Fact]
    public void OnInit_Disabled_ShowsDisabledWarning()
    {
        // Arrange / Act
        var cut = Render(enabled: false, recoveryCodesLeft: 0, authenticatorKey: null);

        // Assert
        Assert.Empty(cut.FindAll(".rz-alert.rz-success"));
        Assert.NotEmpty(cut.FindAll(".rz-alert.rz-warning"));
    }

    [Fact]
    public void OnInit_EnabledWithoutRecoveryCodes_ShowsDangerAlert()
    {
        // Arrange / Act
        var cut = Render(enabled: true, recoveryCodesLeft: 0);

        // Assert
        Assert.NotEmpty(cut.FindAll(".rz-alert.rz-success"));
        Assert.NotEmpty(cut.FindAll(".rz-alert.rz-danger"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void OnInit_EnabledWithFewRecoveryCodes_ShowsWarning(int remaining)
    {
        // Arrange / Act
        var cut = Render(enabled: true, recoveryCodesLeft: remaining);

        // Assert
        Assert.Contains(
            remaining.ToString(System.Globalization.CultureInfo.InvariantCulture),
            cut.Markup
        );
        Assert.Empty(cut.FindAll(".rz-alert.rz-danger"));
    }

    [Fact]
    public async Task GenerateCodes_NoRecoveryCodes_NavigatesToGenerator()
    {
        // Arrange
        var cut = Render(enabled: true, recoveryCodesLeft: 0);

        // Act
        await cut.Find(".rz-alert.rz-danger button").ClickAsync(new());

        // Assert
        Assert.EndsWith("/Account/Manage/GenerateRecoveryCodes", this.CurrentUri());
    }

    [Fact]
    public async Task GenerateCodes_FewRecoveryCodes_NavigatesToGenerator()
    {
        // Arrange
        var cut = Render(enabled: true, recoveryCodesLeft: 2);

        // Act
        await cut.Find(".rz-alert.rz-warning button").ClickAsync(new());

        // Assert
        Assert.EndsWith("/Account/Manage/GenerateRecoveryCodes", this.CurrentUri());
    }
}
