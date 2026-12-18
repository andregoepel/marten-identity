using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages.Manage;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Identity;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages.Manage;

public sealed class DeletePersonalDataTests : BunitContext
{
    private readonly User _user = new() { Email = "alice@example.com" };

    #region Helpers

    private (IRenderedComponent<DeletePersonalData> Cut, UserManager<User> Um) Render(
        User? user,
        bool confirm = true
    )
    {
        var um = this.UseSignedInUser(user);
        this.UseDialogs(confirm);
        return (Render<DeletePersonalData>(), um);
    }

    private static async Task SubmitAsync(IRenderedComponent<DeletePersonalData> cut)
    {
        await cut.Find("input[name=Password]").ChangeAsync("secret");
        await cut.Find("form").SubmitAsync();
    }

    #endregion

    [Fact]
    public async Task OnInit_UnknownUser_NotifiesAndBlocksDeletion()
    {
        // Arrange
        var (cut, um) = Render(user: null);

        // Act
        await SubmitAsync(cut);

        // Assert
        Assert.Equal(
            2,
            this.Notifications().Messages.Count(m => m.Severity == NotificationSeverity.Error)
        );
        await um.DidNotReceive().DeleteAsync(Arg.Any<User>());
    }

    [Fact]
    public async Task Submit_ConfirmationDeclined_KeepsAccount()
    {
        // Arrange
        var (cut, um) = Render(_user, confirm: false);

        // Act
        await SubmitAsync(cut);

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Info
        );
        await um.DidNotReceive().DeleteAsync(Arg.Any<User>());
    }

    [Fact]
    public async Task Submit_WrongPassword_KeepsAccount()
    {
        // Arrange
        var (cut, um) = Render(_user);
        um.CheckPasswordAsync(_user, "secret").Returns(false);

        // Act
        await SubmitAsync(cut);

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
        await um.DidNotReceive().DeleteAsync(Arg.Any<User>());
    }

    [Fact]
    public async Task Submit_DeletionFails_ShowsErrors()
    {
        // Arrange
        var (cut, um) = Render(_user);
        um.CheckPasswordAsync(_user, "secret").Returns(true);
        um.DeleteAsync(_user)
            .Returns(IdentityResult.Failed(new IdentityError { Description = "root user" }));

        // Act
        await SubmitAsync(cut);

        // Assert
        Assert.Contains(this.Notifications().Messages, m => m.Detail == "root user");
    }

    [Fact]
    public async Task Submit_Succeeds_SignsOut()
    {
        // Arrange
        var (cut, um) = Render(_user);
        um.CheckPasswordAsync(_user, "secret").Returns(true);
        um.DeleteAsync(_user).Returns(IdentityResult.Success);

        // Act
        await SubmitAsync(cut);

        // Assert
        Assert.EndsWith("/Account/SignOutAndRedirect", this.CurrentUri());
    }

    [Fact]
    public async Task Submit_Throws_ShowsCriticalError()
    {
        // Arrange
        var (cut, um) = Render(_user);
        um.CheckPasswordAsync(_user, "secret").ThrowsAsync(new InvalidOperationException());

        // Act
        await SubmitAsync(cut);

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
        Assert.DoesNotContain("SignOutAndRedirect", this.CurrentUri());
    }

    [Fact]
    public async Task Cancel_NavigatesToProfile()
    {
        // Arrange
        var (cut, _) = Render(_user);

        // Act
        await cut.Find("button.rz-light").ClickAsync(new());

        // Assert
        Assert.EndsWith("/Account/Manage/Profile", this.CurrentUri());
    }
}
