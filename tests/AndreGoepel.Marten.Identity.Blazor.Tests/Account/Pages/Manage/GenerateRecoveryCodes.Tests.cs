using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages.Manage;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using NSubstitute;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages.Manage;

public sealed class GenerateRecoveryCodesTests : BunitContext
{
    private readonly User _user = new() { Email = "alice@example.com" };

    [Fact]
    public void OnInit_UnknownUser_ShowsError()
    {
        // Arrange
        this.UseSignedInUser(null);

        // Act
        Render<GenerateRecoveryCodes>();

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
    }

    [Fact]
    public void OnInit_TwoFactorDisabled_ShowsError()
    {
        // Arrange
        var um = this.UseSignedInUser(_user);
        um.GetTwoFactorEnabledAsync(_user).Returns(false);

        // Act
        Render<GenerateRecoveryCodes>();

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
    }

    [Fact]
    public async Task Generate_TwoFactorEnabled_ShowsNewCodes()
    {
        // Arrange
        var um = this.UseSignedInUser(_user);
        um.GetTwoFactorEnabledAsync(_user).Returns(true);
        um.GenerateNewTwoFactorRecoveryCodesAsync(_user, 10).Returns(["fresh-1", "fresh-2"]);
        var cut = Render<GenerateRecoveryCodes>();

        // Act
        await cut.Find("button.rz-danger").ClickAsync(new());

        // Assert
        Assert.Contains("fresh-1", cut.Markup);
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Success
        );
    }

    [Fact]
    public async Task Generate_UnknownUser_GeneratesNothing()
    {
        // Arrange
        var um = this.UseSignedInUser(null);
        var cut = Render<GenerateRecoveryCodes>();

        // Act
        await cut.Find("button.rz-danger").ClickAsync(new());

        // Assert
        await um.DidNotReceive()
            .GenerateNewTwoFactorRecoveryCodesAsync(Arg.Any<User>(), Arg.Any<int>());
    }
}
