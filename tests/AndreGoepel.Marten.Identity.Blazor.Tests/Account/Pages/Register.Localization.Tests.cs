using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Http;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages;

/// <summary>
/// Localization coverage for <c>Register.razor</c> (#114), and a regression test for the
/// pre-existing bug fixed alongside it.
/// </summary>
public class RegisterLocalizationTests : BunitContext
{
    [Fact]
    public async Task Register_CreationFailure_ShowsActualErrorDescriptionNotObjectTypeName()
    {
        // Arrange
        // Regression test: this notification used to interpolate the IdentityError objects
        // directly instead of their Description, and IdentityError does not override
        // ToString() — so the notification showed the bare type name. No test asserted on the
        // text before, only that a notification fired, so it went unnoticed.
        // A non-duplicate error is used on purpose: duplicate-account errors are now suppressed
        // to avoid revealing which addresses are registered (MIB-8).
        var (cut, _) = Render(um =>
            um.CreateAsync(Arg.Any<User>(), Arg.Any<string>())
                .Returns(
                    IdentityResult.Failed(
                        new IdentityError
                        {
                            Code = "PasswordTooShort",
                            Description = "Passwords must be at least 12 characters.",
                        }
                    )
                )
        );

        // Act
        await SubmitAsync(cut);

        // Assert
        var message = Assert.Single(Notifications.Messages);
        Assert.Contains("Passwords must be at least 12 characters.", message.Detail);
        Assert.DoesNotContain("IdentityError", message.Detail);
    }

    [Fact]
    public void Register_GermanCulture_ShowsGermanLabelsAndButtonWithoutLocalizationRegistered()
    {
        // Arrange
        using var _ = new CultureScope("de");

        // Act
        var (cut, _) = Render();

        // Assert
        Assert.Equal("Registrieren", cut.Find("h1").TextContent);
        Assert.Contains("Erstellen Sie Ihr Konto", cut.Markup);
        Assert.Contains("Registrieren", cut.Find("button[type=submit]").TextContent);
    }

    [Fact]
    public async Task Register_GermanCultureWithCreationFailure_ShowsGermanMessage()
    {
        // Arrange
        using var _ = new CultureScope("de");
        var (cut, _) = Render(um =>
            um.CreateAsync(Arg.Any<User>(), Arg.Any<string>())
                .Returns(
                    IdentityResult.Failed(
                        new IdentityError { Code = "X", Description = "Something failed." }
                    )
                )
        );

        // Act
        await SubmitAsync(cut);

        // Assert
        var message = Assert.Single(Notifications.Messages);
        Assert.Equal("Fehler", message.Summary);
        Assert.Contains("Fehler beim Erstellen des Kontos:", message.Detail);
    }

    #region Helpers


    private static async Task SubmitAsync(
        IRenderedComponent<Register> cut,
        string email = "alice@example.com",
        string password = "P@ssw0rd!123"
    )
    {
        await cut.Find("input[name=Email]").ChangeAsync(email);
        await cut.Find("input[name=NewPassword]").ChangeAsync(password);
        await cut.Find("input[name=ConfirmPassword]").ChangeAsync(password);
        await cut.Find("form").SubmitAsync();
    }

    private NotificationService Notifications => Services.GetRequiredService<NotificationService>();

    private (IRenderedComponent<Register> Cut, IEmailSender<User> Email) Render(
        Action<UserManager<User>>? configure = null
    )
    {
        this.UseLooseJSInterop();
        var store = Substitute.For<IUserStore<User>, IUserEmailStore<User>>();
        var identityOptions = Options.Create(
            new IdentityOptions { SignIn = { RequireConfirmedAccount = true } }
        );
        var um = Substitute.For<UserManager<User>>(
            store,
            identityOptions,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!
        );
        um.SupportsUserEmail.Returns(true);
        configure?.Invoke(um);

        var emailSender = Substitute.For<IEmailSender<User>>();
        var signInMgr = Substitute.For<SignInManager<User>>(
            um,
            Substitute.For<IHttpContextAccessor>(),
            Substitute.For<IUserClaimsPrincipalFactory<User>>(),
            Options.Create(new IdentityOptions()),
            Substitute.For<ILogger<SignInManager<User>>>(),
            Substitute.For<IAuthenticationSchemeProvider>(),
            Substitute.For<IUserConfirmation<User>>()
        );

        Services.AddSingleton(um);
        Services.AddSingleton(store);
        Services.AddSingleton(signInMgr);
        Services.AddSingleton(emailSender);
        Services.AddSingleton(Substitute.For<ILogger<Register>>());
        Services.AddSingleton(new NotificationService());
        Services.AddSingleton(new LoginTokenProtector(DataProtectionProvider.Create("Tests")));
        Services.AddAccountLinkBuilder();
        Services.AddIdentityFeatureProvider();
        Services.AddLoginThrottling();

        return (Render<Register>(), emailSender);
    }

    #endregion
}
