using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages;
using AndreGoepel.Marten.Identity.Blazor.Features;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Http;
using AndreGoepel.Marten.Identity.Security;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages;

public class RegisterTests : BunitContext
{
    #region Helpers

    private ILoginAttemptLimiter _limiter = default!;

    private (IRenderedComponent<Register> Cut, IEmailSender<User> Email) Render(
        Action<UserManager<User>>? configure = null,
        bool requireConfirmedAccount = true,
        IdentityFeatureFlags? features = null
    )
    {
        this.UseLooseJSInterop();
        var store = Substitute.For<IUserStore<User>, IUserEmailStore<User>>();
        var identityOptions = Options.Create(
            new IdentityOptions { SignIn = { RequireConfirmedAccount = requireConfirmedAccount } }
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
        Services.AddIdentityFeatureProvider(features);
        _limiter = Services.AddLoginThrottling();

        return (Render<Register>(), emailSender);
    }

    private NotificationService Notifications => Services.GetRequiredService<NotificationService>();

    private NavigationManager Nav => Services.GetRequiredService<NavigationManager>();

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

    #endregion

    [Fact]
    public void Register_OnRender_ShowsEmailPasswordConfirmFields()
    {
        // Arrange / Act
        var (cut, _) = Render();

        // Assert
        Assert.NotNull(cut.Find("input[name=Email]"));
        Assert.NotNull(cut.Find("input[name=NewPassword]"));
        Assert.NotNull(cut.Find("input[name=ConfirmPassword]"));
    }

    [Fact]
    public async Task Submit_SuccessfulCreateWithRequireConfirmed_SendsEmailAndNavigatesToConfirmation()
    {
        // Arrange
        var (cut, email) = Render(um =>
        {
            um.CreateAsync(Arg.Any<User>(), Arg.Any<string>()).Returns(IdentityResult.Success);
            um.GetUserIdAsync(Arg.Any<User>()).Returns("uid");
            um.GenerateEmailConfirmationTokenAsync(Arg.Any<User>()).Returns("token");
        });

        // Act
        await SubmitAsync(cut);

        // Assert
        // The confirmation link is built from the configured public origin, not the circuit base.
        await email
            .Received(1)
            .SendConfirmationLinkAsync(
                Arg.Any<User>(),
                "alice@example.com",
                Arg.Is<string>(link =>
                    link.StartsWith(AccountLinkTestSupport.PublicOrigin)
                    && link.Contains("Account/ConfirmEmail")
                )
            );
        Assert.Contains("Account/RegisterConfirmation", Nav.Uri);
    }

    [Fact]
    public async Task Submit_CreateFails_ShowsErrorNotification()
    {
        // Arrange
        var (cut, _) = Render(um =>
            um.CreateAsync(Arg.Any<User>(), Arg.Any<string>())
                .Returns(IdentityResult.Failed(new IdentityError { Description = "duplicate" }))
        );

        // Act
        await SubmitAsync(cut);

        // Assert
        var message = Assert.Single(Notifications.Messages);
        Assert.Equal(NotificationSeverity.Error, message.Severity);
        // A password-policy rejection describes the submitted input, not account existence, and is
        // a legitimate-user mistake — it is surfaced but never counted toward the throttle.
        _limiter.DidNotReceive().RegisterFailure(Arg.Any<LoginAttemptKey>());
    }

    [Fact]
    public async Task Submit_DuplicateAddress_NavigatesToConfirmationWithoutRevealing()
    {
        // Arrange
        // A duplicate email must look exactly like a fresh sign-up — same confirmation
        // page, no error shown, and no confirmation link mailed to the existing account
        // (account enumeration, MIB-8).
        var (cut, email) = Render(um =>
            um.CreateAsync(Arg.Any<User>(), Arg.Any<string>())
                .Returns(
                    IdentityResult.Failed(
                        new IdentityError
                        {
                            Code = "DuplicateUserName",
                            Description = "Username 'alice@example.com' is already taken.",
                        }
                    )
                )
        );

        // Act
        await SubmitAsync(cut);

        // Assert
        Assert.Empty(Notifications.Messages);
        Assert.Contains("Account/RegisterConfirmation", Nav.Uri);
        await email
            .DidNotReceive()
            .SendConfirmationLinkAsync(Arg.Any<User>(), Arg.Any<string>(), Arg.Any<string>());
        // A duplicate is the one outcome that signals probing, so it counts toward the throttle.
        _limiter.Received(1).RegisterFailure(Arg.Any<LoginAttemptKey>());
    }

    [Fact]
    public async Task Submit_RegistrationDisabled_CreatesNoAccountAndRedirectsToLogin()
    {
        // Arrange
        // An interactive (in-circuit) submit never passes through the HTTP feature gate, so the
        // page guard and the RegisterUser re-check must stop account creation themselves (MIB-2).
        var (cut, email) = Render(
            um =>
                um.CreateAsync(Arg.Any<User>(), Arg.Any<string>()).Returns(IdentityResult.Success),
            features: new IdentityFeatureFlags { UserRegistration = false }
        );
        var um = Services.GetRequiredService<UserManager<User>>();

        // Act
        await SubmitAsync(cut);

        // Assert
        await um.DidNotReceive().CreateAsync(Arg.Any<User>(), Arg.Any<string>());
        await email
            .DidNotReceive()
            .SendConfirmationLinkAsync(Arg.Any<User>(), Arg.Any<string>(), Arg.Any<string>());
        Assert.Contains("Account/Login", Nav.Uri);
    }

    [Fact]
    public async Task Submit_WhenThrottled_CreatesNothingAndStaysNonEnumerating()
    {
        // Arrange — the limiter blocks the submission.
        var (cut, email) = Render(um =>
            um.CreateAsync(Arg.Any<User>(), Arg.Any<string>()).Returns(IdentityResult.Success)
        );
        var um = Services.GetRequiredService<UserManager<User>>();
        _limiter.Block();

        // Act
        await SubmitAsync(cut);

        // Assert — identical to the duplicate/success path: confirmation page, no error, no
        // account created, no mail sent (the throttle must not be an enumeration oracle, MIB-8).
        Assert.Empty(Notifications.Messages);
        Assert.Contains("Account/RegisterConfirmation", Nav.Uri);
        await um.DidNotReceive().CreateAsync(Arg.Any<User>(), Arg.Any<string>());
        await email
            .DidNotReceive()
            .SendConfirmationLinkAsync(Arg.Any<User>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Fact]
    public async Task Submit_SuccessfulCreate_RegistersSuccessWithLimiter()
    {
        // Arrange
        var (cut, _) = Render(um =>
        {
            um.CreateAsync(Arg.Any<User>(), Arg.Any<string>()).Returns(IdentityResult.Success);
            um.GetUserIdAsync(Arg.Any<User>()).Returns("uid");
            um.GenerateEmailConfirmationTokenAsync(Arg.Any<User>()).Returns("token");
        });

        // Act
        await SubmitAsync(cut);

        // Assert
        _limiter.Received(1).RegisterSuccess(Arg.Any<LoginAttemptKey>());
        // A genuine sign-up must not count toward the throttle, so a burst of real registrations
        // from one address (e.g. many users behind a single NAT) is never blocked.
        _limiter.DidNotReceive().RegisterFailure(Arg.Any<LoginAttemptKey>());
    }
}
