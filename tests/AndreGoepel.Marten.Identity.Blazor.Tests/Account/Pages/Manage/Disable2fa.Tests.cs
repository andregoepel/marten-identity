using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages.Manage;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Identity;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages.Manage;

public sealed class Disable2faTests : BunitContext
{
    private readonly User _user = new() { Email = "alice@example.com" };

    #region Helpers

    private static Task ClickDisableAsync(IRenderedComponent<Disable2fa> cut) =>
        cut.Find("button.rz-danger").ClickAsync(new());

    #endregion

    [Fact]
    public void OnInit_UnknownUser_ShowsError()
    {
        // Arrange
        this.UseSignedInUser(null);

        // Act
        Render<Disable2fa>();

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
    }

    [Fact]
    public async Task Submit_UnknownUser_DoesNotDisableTwoFactor()
    {
        // Arrange
        var um = this.UseSignedInUser(null);
        var cut = Render<Disable2fa>();

        // Act
        await ClickDisableAsync(cut);

        // Assert
        await um.DidNotReceive().SetTwoFactorEnabledAsync(Arg.Any<User>(), Arg.Any<bool>());
        Assert.Equal(2, this.Notifications().Messages.Count);
    }

    [Fact]
    public async Task Submit_Succeeds_NavigatesToTwoFactorOverview()
    {
        // Arrange
        var um = this.UseSignedInUser(_user);
        um.SetTwoFactorEnabledAsync(_user, false).Returns(IdentityResult.Success);
        var cut = Render<Disable2fa>();

        // Act
        await ClickDisableAsync(cut);

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Info
        );
        Assert.EndsWith("/Account/Manage/TwoFactorAuthentication", this.CurrentUri());
    }

    [Fact]
    public async Task Submit_Fails_ShowsError()
    {
        // Arrange
        var um = this.UseSignedInUser(_user);
        um.SetTwoFactorEnabledAsync(_user, false)
            .Returns(IdentityResult.Failed(new IdentityError { Description = "nope" }));
        var cut = Render<Disable2fa>();

        // Act
        await ClickDisableAsync(cut);

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
        Assert.DoesNotContain("TwoFactorAuthentication", this.CurrentUri());
    }

    [Fact]
    public async Task Submit_Throws_ShowsError()
    {
        // Arrange
        var um = this.UseSignedInUser(_user);
        um.SetTwoFactorEnabledAsync(_user, false).ThrowsAsync(new InvalidOperationException());
        var cut = Render<Disable2fa>();

        // Act
        await ClickDisableAsync(cut);

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
    }
}
