using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages.Manage;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Identity;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages.Manage;

public sealed class PasskeysTests : BunitContext
{
    private readonly User _user = new() { Email = "alice@example.com" };

    #region Helpers

    private static UserPasskeyInfo Passkey(byte id) =>
        new(
            [id],
            publicKey: [],
            createdAt: DateTimeOffset.UtcNow,
            signCount: 0,
            transports: [],
            isUserVerified: true,
            isBackupEligible: false,
            isBackedUp: false,
            attestationObject: [],
            clientDataJson: []
        )
        {
            Name = $"Key {id}",
        };

    private (IRenderedComponent<Passkeys> Cut, UserManager<User> Um) Render(
        IList<UserPasskeyInfo> passkeys
    )
    {
        var um = this.UseSignedInUser(_user);
        this.UseDialogs();
        um.GetPasskeysAsync(_user).Returns(passkeys);
        return (Render<Passkeys>(), um);
    }

    #endregion

    [Fact]
    public void OnInit_UnknownUser_RedirectsToLogin()
    {
        // Arrange
        this.UseSignedInUser(null);
        this.UseDialogs();

        // Act
        Render<Passkeys>();

        // Assert
        Assert.EndsWith("/Account/Login", this.CurrentUri());
    }

    [Fact]
    public void OnInit_LoadThrows_ShowsError()
    {
        // Arrange
        var um = this.UseSignedInUser(_user);
        this.UseDialogs();
        um.GetPasskeysAsync(_user).ThrowsAsync(new InvalidOperationException());

        // Act
        Render<Passkeys>();

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
    }

    [Fact]
    public void OnInit_MaximumReached_HidesRegisterButton()
    {
        // Arrange / Act
        var (cut, _) = Render(Enumerable.Range(0, 100).Select(i => Passkey((byte)i)).ToList());

        // Assert
        Assert.Empty(cut.FindAll("button.rz-primary"));
        Assert.NotEmpty(cut.FindAll(".rz-alert"));
    }

    [Fact]
    public async Task Register_NavigatesToCreate()
    {
        // Arrange
        var (cut, _) = Render([]);

        // Act
        await cut.Find("button.rz-primary").ClickAsync(new());

        // Assert
        Assert.EndsWith("/Account/Manage/Passkeys/Create", this.CurrentUri());
    }

    [Fact]
    public async Task Rename_NavigatesToRenamePageWithEncodedId()
    {
        // Arrange
        var (cut, _) = Render([Passkey(1)]);

        // Act
        await cut.Find("button.rz-light").ClickAsync(new());

        // Assert
        Assert.EndsWith("/Account/Manage/Passkeys/Rename/AQ", this.CurrentUri());
    }

    [Fact]
    public async Task Delete_StoreFails_ShowsError()
    {
        // Arrange
        var (cut, um) = Render([Passkey(1)]);
        um.RemovePasskeyAsync(_user, Arg.Any<byte[]>())
            .Returns(IdentityResult.Failed(new IdentityError { Description = "locked" }));

        // Act
        await cut.Find("button.rz-danger").ClickAsync(new());

        // Assert
        Assert.Contains(this.Notifications().Messages, m => m.Detail == "locked");
    }

    [Fact]
    public async Task Delete_StoreThrows_ShowsError()
    {
        // Arrange
        var (cut, um) = Render([Passkey(1)]);
        um.RemovePasskeyAsync(_user, Arg.Any<byte[]>())
            .ThrowsAsync(new InvalidOperationException());

        // Act
        await cut.Find("button.rz-danger").ClickAsync(new());

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
    }
}
