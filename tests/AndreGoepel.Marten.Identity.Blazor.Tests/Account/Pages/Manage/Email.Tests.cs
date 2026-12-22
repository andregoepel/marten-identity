using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Radzen;
using EmailPage = AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages.Manage.Email;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages.Manage;

public sealed class EmailTests : BunitContext
{
    private readonly User _user = new() { Email = "alice@example.com" };
    private readonly IEmailSender<User> _sender = Substitute.For<IEmailSender<User>>();

    #region Helpers

    private (IRenderedComponent<EmailPage> Cut, UserManager<User> Um) Render(
        User? user,
        bool confirmed = true
    )
    {
        var um = this.UseSignedInUser(user);
        Services.AddSingleton(_sender);
        Services.AddAccountLinkBuilder();
        if (user is not null)
        {
            um.GetEmailAsync(user).Returns(user.Email);
            um.IsEmailConfirmedAsync(user).Returns(confirmed);
            um.GetUserIdAsync(user).Returns(user.Id);
            um.GenerateChangeEmailTokenAsync(user, Arg.Any<string>()).Returns("change-token");
            um.GenerateEmailConfirmationTokenAsync(user).Returns("confirm-token");
        }
        return (Render<EmailPage>(), um);
    }

    private static async Task SubmitAsync(IRenderedComponent<EmailPage> cut, string email)
    {
        await cut.Find("input[name=NewEmail]").ChangeAsync(email);
        await cut.Find("form").SubmitAsync();
    }

    #endregion

    [Fact]
    public async Task OnInit_UnknownUser_ShowsErrorAndRejectsSubmit()
    {
        // Arrange
        var (cut, _) = Render(user: null);

        // Act
        await SubmitAsync(cut, "new@example.com");

        // Assert
        Assert.Equal(
            2,
            this.Notifications().Messages.Count(m => m.Severity == NotificationSeverity.Error)
        );
        await _sender
            .DidNotReceiveWithAnyArgs()
            .SendConfirmationLinkAsync(default!, default!, default!);
    }

    [Fact]
    public async Task Submit_SameEmail_ShowsInfo()
    {
        // Arrange
        var (cut, _) = Render(_user);

        // Act
        await SubmitAsync(cut, " alice@example.com ");

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Info
        );
    }

    [Fact]
    public async Task Submit_NewEmail_SendsChangeConfirmationLink()
    {
        // Arrange
        var (cut, _) = Render(_user);

        // Act
        await SubmitAsync(cut, "new@example.com");

        // Assert
        await _sender
            .Received(1)
            .SendConfirmationLinkAsync(
                _user,
                "new@example.com",
                Arg.Is<string>(link =>
                    link.StartsWith(AccountLinkTestSupport.PublicOrigin)
                    && link.Contains("Account/ConfirmEmailChange")
                )
            );
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Success
        );
    }

    [Fact]
    public async Task Submit_SenderThrows_ShowsError()
    {
        // Arrange
        var (cut, _) = Render(_user);
        _sender
            .SendConfirmationLinkAsync(Arg.Any<User>(), Arg.Any<string>(), Arg.Any<string>())
            .ThrowsAsync(new InvalidOperationException());

        // Act
        await SubmitAsync(cut, "new@example.com");

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
    }

    [Fact]
    public async Task SendVerification_Unconfirmed_SendsConfirmationLink()
    {
        // Arrange
        var (cut, _) = Render(_user, confirmed: false);

        // Act
        await cut.Find("button.rz-warning").ClickAsync(new());

        // Assert
        await _sender
            .Received(1)
            .SendConfirmationLinkAsync(
                _user,
                "alice@example.com",
                Arg.Is<string>(link =>
                    link.StartsWith(AccountLinkTestSupport.PublicOrigin)
                    && link.Contains("Account/ConfirmEmail")
                )
            );
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Success
        );
    }

    [Fact]
    public async Task SendVerification_SenderThrows_ShowsError()
    {
        // Arrange
        var (cut, _) = Render(_user, confirmed: false);
        _sender
            .SendConfirmationLinkAsync(Arg.Any<User>(), Arg.Any<string>(), Arg.Any<string>())
            .ThrowsAsync(new InvalidOperationException());

        // Act
        await cut.Find("button.rz-warning").ClickAsync(new());

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
    }
}
