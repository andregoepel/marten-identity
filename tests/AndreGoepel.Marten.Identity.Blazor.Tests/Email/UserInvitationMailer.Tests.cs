using AndreGoepel.Marten.Identity.Blazor.Email;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Services;
using AndreGoepel.Marten.Identity.Users;
using Marten;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Email;

public sealed class UserInvitationMailerTests
{
    private readonly UserManager<User> _userManager = AuthenticatedUserContext.BuildUserManager();
    private readonly IIdentityAuthorizer _authorizer = Substitute.For<IIdentityAuthorizer>();
    private readonly IUserInvitationEmailSender _sender =
        Substitute.For<IUserInvitationEmailSender>();
    private readonly UserInvitationMailer _mailer;

    public UserInvitationMailerTests()
    {
        var userStore = new UserStore<User>(
            Substitute.For<IDocumentStore>(),
            Substitute.For<IQuerySession>(),
            DataProtectionProvider.Create("Tests"),
            Substitute.For<ICurrentUserService>(),
            _authorizer,
            Options.Create(new IdentityOptions()),
            NullLogger<UserStore<User>>.Instance
        );
        // Build links from the configured trusted origin; the circuit base URI is set to an
        // attacker-controlled host to prove it never leaks into the invitation link.
        var links = new AccountLinkBuilder(
            Options.Create(
                new MartenIdentityBlazorOptions { PublicBaseUri = new Uri(TrustedOrigin) }
            ),
            new TestNavigationManager("https://attacker.example/"),
            NullLogger<AccountLinkBuilder>.Instance
        );
        _mailer = new UserInvitationMailer(
            new UserInvitationService(_userManager, userStore, _authorizer),
            _sender,
            links
        );
        _userManager
            .GenerateUserTokenAsync(Arg.Any<User>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns("invite-token");
    }

    private const string TrustedOrigin = "https://app.test/";

    [Fact]
    public async Task InviteAsync_NotAdministrator_FailsWithoutSending()
    {
        // Act
        var result = await _mailer.InviteAsync(
            "bob@example.com",
            [],
            TestContext.Current.CancellationToken
        );

        // Assert
        Assert.False(result.Succeeded);
        Assert.Equal("InvitationFailed", Assert.Single(result.Errors).Code);
        await _sender
            .DidNotReceive()
            .SendInvitationLinkAsync(
                Arg.Any<User>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<CancellationToken>()
            );
    }

    [Fact]
    public async Task InviteAsync_Administrator_SendsAcceptInvitationLink()
    {
        // Arrange
        _authorizer.IsCurrentUserAdministratorAsync(Arg.Any<CancellationToken>()).Returns(true);
        _userManager.CreateAsync(Arg.Any<User>()).Returns(IdentityResult.Success);

        // Act
        var result = await _mailer.InviteAsync(
            "bob@example.com",
            [],
            TestContext.Current.CancellationToken
        );

        // Assert
        Assert.True(result.Succeeded);
        await _sender
            .Received(1)
            .SendInvitationLinkAsync(
                Arg.Is<User>(u => u.Email == "bob@example.com"),
                "bob@example.com",
                Arg.Is<string>(link =>
                    link.StartsWith(TrustedOrigin)
                    && !link.Contains("attacker.example")
                    && link.Contains("Account/AcceptInvitation?userId=")
                    && link.Contains("&code=")
                ),
                Arg.Any<CancellationToken>()
            );
    }

    [Fact]
    public async Task ResendAsync_PendingInvitation_SendsNewLink()
    {
        // Arrange
        _authorizer.IsCurrentUserAdministratorAsync(Arg.Any<CancellationToken>()).Returns(true);
        var user = new User { Email = "bob@example.com" };

        // Act
        var result = await _mailer.ResendAsync(user, TestContext.Current.CancellationToken);

        // Assert
        Assert.True(result.Succeeded);
        await _sender
            .Received(1)
            .SendInvitationLinkAsync(
                user,
                "bob@example.com",
                Arg.Any<string>(),
                Arg.Any<CancellationToken>()
            );
    }

    [Fact]
    public async Task ResendAsync_AccountAlreadyClaimed_Fails()
    {
        // Arrange
        _authorizer.IsCurrentUserAdministratorAsync(Arg.Any<CancellationToken>()).Returns(true);
        var user = new User { Email = "bob@example.com", EmailConfirmed = true };

        // Act
        var result = await _mailer.ResendAsync(user, TestContext.Current.CancellationToken);

        // Assert
        Assert.False(result.Succeeded);
        await _sender
            .DidNotReceive()
            .SendInvitationLinkAsync(
                Arg.Any<User>(),
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<CancellationToken>()
            );
    }
}
