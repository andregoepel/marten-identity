using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages;

public sealed class ResendEmailConfirmationTests : BunitContext
{
    private readonly IEmailSender<User> _sender = Substitute.For<IEmailSender<User>>();

    #region Helpers

    private (IRenderedComponent<ResendEmailConfirmation> Cut, UserManager<User> Um) Render()
    {
        var um = this.UseSignedInUser(null);
        Services.AddSingleton(_sender);
        Services.AddAccountLinkBuilder();
        return (Render<ResendEmailConfirmation>(), um);
    }

    private static async Task SubmitAsync(IRenderedComponent<ResendEmailConfirmation> cut)
    {
        await cut.Find("input[name=Email]").ChangeAsync("alice@example.com");
        await cut.Find("form").SubmitAsync();
    }

    #endregion

    [Fact]
    public async Task Submit_UnknownEmail_ShowsSameNoticeWithoutSending()
    {
        // Arrange
        var (cut, _) = Render();

        // Act
        await SubmitAsync(cut);

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Info
        );
        await _sender
            .DidNotReceiveWithAnyArgs()
            .SendConfirmationLinkAsync(default!, default!, default!);
    }

    [Fact]
    public async Task Submit_KnownEmail_SendsConfirmationLink()
    {
        // Arrange
        var (cut, um) = Render();
        var user = new User { Email = "alice@example.com" };
        um.FindByEmailAsync("alice@example.com").Returns(user);
        um.GetUserIdAsync(user).Returns(user.Id);
        um.GenerateEmailConfirmationTokenAsync(user).Returns("token");

        // Act
        await SubmitAsync(cut);

        // Assert
        await _sender
            .Received(1)
            .SendConfirmationLinkAsync(
                user,
                "alice@example.com",
                Arg.Is<string>(link =>
                    link.StartsWith(AccountLinkTestSupport.PublicOrigin)
                    && link.Contains("Account/ConfirmEmail")
                )
            );
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Info
        );
    }
}
