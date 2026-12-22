using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages;

public class ForgotPasswordTests : BunitContext
{
    #region Helpers

    private (IRenderedComponent<ForgotPassword> Cut, IEmailSender<User> Email) Render(
        Action<UserManager<User>>? configure = null
    )
    {
        this.UseLooseJSInterop();
        var store = Substitute.For<IUserStore<User>>();
        var um = Substitute.For<UserManager<User>>(
            store,
            Options.Create(new IdentityOptions()),
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!
        );
        configure?.Invoke(um);

        var emailSender = Substitute.For<IEmailSender<User>>();
        Services.AddSingleton(um);
        Services.AddSingleton(emailSender);
        Services.AddSingleton(new NotificationService());
        Services.AddAccountLinkBuilder();
        return (Render<ForgotPassword>(), emailSender);
    }

    private NavigationManager Nav => Services.GetRequiredService<NavigationManager>();

    private static async Task SubmitAsync(
        IRenderedComponent<ForgotPassword> cut,
        string email = "alice@example.com"
    )
    {
        await cut.Find("input[name=Email]").ChangeAsync(email);
        await cut.Find("form").SubmitAsync();
    }

    #endregion

    [Fact]
    public void ForgotPassword_OnRender_ShowsEmailInput()
    {
        // Arrange / Act
        var (cut, _) = Render();

        // Assert
        Assert.NotNull(cut.Find("input[name=Email]"));
    }

    [Fact]
    public async Task Submit_UnknownEmail_NavigatesToConfirmationWithoutSendingEmail()
    {
        // Arrange
        var (cut, email) = Render(um =>
            um.FindByEmailAsync(Arg.Any<string>()).Returns((User?)null)
        );

        // Act
        await SubmitAsync(cut);

        // Assert
        Assert.Contains("Account/ForgotPasswordConfirmation", Nav.Uri);
        await email
            .DidNotReceive()
            .SendPasswordResetLinkAsync(Arg.Any<User>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task Submit_UnconfirmedEmail_NavigatesToConfirmationWithoutSendingEmail()
    {
        // Arrange
        var user = new User { Email = "alice@example.com" };
        var (cut, email) = Render(um =>
        {
            um.FindByEmailAsync(Arg.Any<string>()).Returns(user);
            um.IsEmailConfirmedAsync(user).Returns(false);
        });

        // Act
        await SubmitAsync(cut);

        // Assert
        Assert.Contains("Account/ForgotPasswordConfirmation", Nav.Uri);
        await email
            .DidNotReceive()
            .SendPasswordResetLinkAsync(Arg.Any<User>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task Submit_ConfirmedUser_SendsResetLinkAndNavigates()
    {
        // Arrange
        var user = new User { Email = "alice@example.com" };
        var (cut, email) = Render(um =>
        {
            um.FindByEmailAsync(Arg.Any<string>()).Returns(user);
            um.IsEmailConfirmedAsync(user).Returns(true);
            um.GeneratePasswordResetTokenAsync(user).Returns("token");
        });

        // Act
        await SubmitAsync(cut);

        // Assert
        // The reset link is built from the configured public origin, not the circuit base URI.
        await email
            .Received(1)
            .SendPasswordResetLinkAsync(
                user,
                "alice@example.com",
                Arg.Is<string>(link =>
                    link.StartsWith(AccountLinkTestSupport.PublicOrigin)
                    && link.Contains("Account/ResetPassword")
                )
            );
        Assert.Contains("Account/ForgotPasswordConfirmation", Nav.Uri);
    }
}
