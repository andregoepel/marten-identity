using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages.Manage;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Identity;
using NSubstitute;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages.Manage;

public sealed class SetPasswordTests : BunitContext
{
    private const string Password = "Br@ndNewPassword1";
    private readonly User _user = new() { Email = "alice@example.com" };

    #region Helpers

    private (
        IRenderedComponent<SetPassword> Cut,
        UserManager<User> Um,
        SignInManager<User> Sm
    ) Render(User? user, bool hasPassword = false)
    {
        var um = this.UseSignedInUser(user);
        var sm = this.UseSignInManager(um);
        if (user is not null)
            um.HasPasswordAsync(user).Returns(hasPassword);
        return (Render<SetPassword>(), um, sm);
    }

    private static async Task SubmitAsync(IRenderedComponent<SetPassword> cut)
    {
        await cut.Find("input[name=NewPassword]").ChangeAsync(Password);
        await cut.Find("input[name=ConfirmPassword]").ChangeAsync(Password);
        await cut.Find("form").SubmitAsync();
    }

    #endregion

    [Fact]
    public void OnInit_UnknownUser_ShowsError()
    {
        // Arrange / Act
        Render(user: null);

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
    }

    [Fact]
    public void OnInit_UserHasPassword_RedirectsToChangePassword()
    {
        // Arrange / Act
        Render(_user, hasPassword: true);

        // Assert
        Assert.EndsWith("/Account/Manage/ChangePassword", this.CurrentUri());
    }

    [Fact]
    public async Task Submit_Succeeds_RefreshesSignInAndRedirects()
    {
        // Arrange
        var (cut, um, sm) = Render(_user);
        um.AddPasswordAsync(_user, Password).Returns(IdentityResult.Success);

        // Act
        await SubmitAsync(cut);

        // Assert
        await sm.Received(1).RefreshSignInAsync(_user);
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Success
        );
        Assert.EndsWith("/Account/Manage/ChangePassword", this.CurrentUri());
    }

    [Fact]
    public async Task Submit_Fails_ShowsErrors()
    {
        // Arrange
        var (cut, um, sm) = Render(_user);
        um.AddPasswordAsync(_user, Password)
            .Returns(IdentityResult.Failed(new IdentityError { Description = "too weak" }));

        // Act
        await SubmitAsync(cut);

        // Assert
        await sm.DidNotReceive().RefreshSignInAsync(Arg.Any<User>());
        Assert.Contains(this.Notifications().Messages, m => m.Detail == "too weak");
    }
}
