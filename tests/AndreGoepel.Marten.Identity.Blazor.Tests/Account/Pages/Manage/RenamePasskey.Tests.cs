using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages.Manage;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Identity;
using NSubstitute;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages.Manage;

public sealed class RenamePasskeyTests : BunitContext
{
    private const string EncodedId = "AQID";
    private readonly User _user = new() { Email = "alice@example.com" };

    #region Helpers

    private static UserPasskeyInfo Passkey(string? name) =>
        new(
            [1, 2, 3],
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
            Name = name,
        };

    private (IRenderedComponent<RenamePasskey> Cut, UserManager<User> Um) Render(
        UserPasskeyInfo? passkey,
        string? id = EncodedId,
        User? user = null
    )
    {
        var um = this.UseSignedInUser(user ?? _user);
        um.GetPasskeyAsync(user ?? _user, Arg.Any<byte[]>()).Returns(passkey);
        return (Render<RenamePasskey>(p => p.Add(c => c.Id, id)), um);
    }

    private static async Task SubmitNameAsync(IRenderedComponent<RenamePasskey> cut, string name)
    {
        await cut.Find("input[name=NameField]").ChangeAsync(name);
        await cut.Find("form").SubmitAsync();
    }

    #endregion

    [Theory]
    [InlineData(null)]
    [InlineData("not base64url!")]
    public void OnInit_InvalidIdentifier_ShowsErrorAlert(string? id)
    {
        // Arrange / Act
        var (cut, _) = Render(Passkey("Laptop"), id);

        // Assert
        Assert.NotEmpty(cut.FindAll(".rz-alert.rz-danger"));
        Assert.Empty(cut.FindAll("form"));
    }

    [Fact]
    public void OnInit_UnknownUser_RedirectsToLogin()
    {
        // Arrange
        this.UseSignedInUser(null);

        // Act
        Render<RenamePasskey>(p => p.Add(c => c.Id, EncodedId));

        // Assert
        Assert.EndsWith("/Account/Login", this.CurrentUri());
    }

    [Fact]
    public void OnInit_UnknownPasskey_ShowsErrorAlert()
    {
        // Arrange / Act
        var (cut, _) = Render(passkey: null);

        // Assert
        Assert.NotEmpty(cut.FindAll(".rz-alert.rz-danger"));
    }

    [Fact]
    public void OnInit_KnownPasskey_PrefillsName()
    {
        // Arrange / Act
        var (cut, _) = Render(Passkey("Laptop"));

        // Assert
        Assert.Equal("Laptop", cut.Find("input[name=NameField]").GetAttribute("value"));
    }

    [Fact]
    public async Task Submit_Succeeds_SavesTrimmedNameAndNavigates()
    {
        // Arrange
        var passkey = Passkey(null);
        var (cut, um) = Render(passkey);
        um.AddOrUpdatePasskeyAsync(_user, passkey).Returns(IdentityResult.Success);

        // Act
        await SubmitNameAsync(cut, "  Phone  ");

        // Assert
        Assert.Equal("Phone", passkey.Name);
        Assert.EndsWith("/Account/Manage/Passkeys", this.CurrentUri());
    }

    [Fact]
    public async Task Submit_StoreFails_ShowsError()
    {
        // Arrange
        var passkey = Passkey("Laptop");
        var (cut, um) = Render(passkey);
        um.AddOrUpdatePasskeyAsync(_user, passkey)
            .Returns(IdentityResult.Failed(new IdentityError { Description = "conflict" }));

        // Act
        await SubmitNameAsync(cut, "Desktop");

        // Assert
        Assert.Contains(this.Notifications().Messages, m => m.Detail == "conflict");
    }

    [Fact]
    public async Task Submit_SessionExpired_RedirectsToLogin()
    {
        // Arrange
        var passkey = Passkey("Laptop");
        var (cut, um) = Render(passkey);
        um.GetUserAsync(Arg.Any<System.Security.Claims.ClaimsPrincipal>()).Returns((User?)null);

        // Act
        await SubmitNameAsync(cut, "Desktop");

        // Assert
        Assert.EndsWith("/Account/Login", this.CurrentUri());
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
    }

    [Fact]
    public async Task Cancel_NavigatesToPasskeys()
    {
        // Arrange
        var (cut, _) = Render(Passkey("Laptop"));

        // Act
        await cut.Find("button.rz-light, button.rz-secondary, button[type=button]")
            .ClickAsync(new());

        // Assert
        Assert.EndsWith("/Account/Manage/Passkeys", this.CurrentUri());
    }
}
