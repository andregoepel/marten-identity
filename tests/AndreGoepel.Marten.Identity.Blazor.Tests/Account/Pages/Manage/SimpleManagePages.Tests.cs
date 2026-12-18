using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages.Manage;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages.Manage;

public sealed class SimpleManagePagesTests : BunitContext
{
    private readonly User _user = new() { Email = "alice@example.com" };

    [Fact]
    public void PersonalData_UnknownUser_RedirectsToLogin()
    {
        // Arrange
        this.UseSignedInUser(null);

        // Act
        Render<PersonalData>();

        // Assert
        Assert.EndsWith("/Account/Login", this.CurrentUri());
    }

    [Fact]
    public async Task PersonalData_Delete_NavigatesToDeletePage()
    {
        // Arrange
        this.UseSignedInUser(_user);
        var cut = Render<PersonalData>();

        // Act
        await cut.Find("button.rz-danger").ClickAsync(new());

        // Assert
        Assert.EndsWith("/Account/Manage/DeletePersonalData", this.CurrentUri());
        Assert.NotNull(cut.Find("form[action='/Account/Manage/DownloadPersonalData']"));
    }

    [Fact]
    public async Task ResetAuthenticator_Cancel_NavigatesToTwoFactorOverview()
    {
        // Arrange
        this.UseSignedInUser(_user);
        var cut = Render<ResetAuthenticator>();

        // Act
        await cut.Find("button.rz-secondary").ClickAsync(new());

        // Assert
        Assert.EndsWith("/Account/Manage/TwoFactorAuthentication", this.CurrentUri());
        Assert.NotNull(cut.Find("form[action='/Account/Manage/ResetAuthenticator/ConfirmReset']"));
    }

    [Fact]
    public void PasskeyCreate_UnknownUser_RedirectsToLogin()
    {
        // Arrange
        this.UseSignedInUser(null);

        // Act
        Render<PasskeyCreate>();

        // Assert
        Assert.EndsWith("/Account/Login", this.CurrentUri());
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
    }

    [Fact]
    public async Task PasskeyCreate_Cancel_NavigatesToPasskeys()
    {
        // Arrange
        this.UseSignedInUser(_user);
        var cut = Render<PasskeyCreate>();

        // Act
        await cut.Find("button.rz-secondary").ClickAsync(new());

        // Assert
        Assert.EndsWith("/Account/Manage/Passkeys", this.CurrentUri());
    }
}
