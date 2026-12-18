using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages.Manage;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.JSInterop;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages.Manage;

/// <summary>
/// Drives the create flow through <c>PasskeySubmit</c>, whose JS module is stubbed with
/// bUnit's module interop.
/// </summary>
public sealed class PasskeyCreateTests : BunitContext
{
    private const string ModulePath =
        "./_content/AndreGoepel.Marten.Identity.Blazor/Components/Account/Shared/PasskeySubmit.razor.js";

    #region Helpers

    private (IRenderedComponent<PasskeyCreate> Cut, BunitJSModuleInterop Module) Render()
    {
        this.UseSignedInUser(new User { Email = "alice@example.com" });
        var module = JSInterop.SetupModule(ModulePath);
        return (Render<PasskeyCreate>(), module);
    }

    private static Task ClickCreateAsync(IRenderedComponent<PasskeyCreate> cut) =>
        cut.Find("button.rz-button-md.rz-primary").ClickAsync(new());

    #endregion

    [Fact]
    public async Task Create_CredentialReturned_NavigatesToRename()
    {
        // Arrange
        var (cut, module) = Render();
        module.Setup<string>("createCredential", _ => true).SetResult("Y3JlZA");

        // Act
        await ClickCreateAsync(cut);

        // Assert
        Assert.EndsWith("/Account/Manage/Passkeys/Rename/Y3JlZA", this.CurrentUri());
    }

    [Fact]
    public async Task Create_UserAborts_StaysSilent()
    {
        // Arrange
        var (cut, module) = Render();
        module
            .Setup<string>("createCredential", _ => true)
            .SetException(new JSException("AbortError"));

        // Act
        await ClickCreateAsync(cut);

        // Assert
        Assert.Empty(this.Notifications().Messages);
    }

    [Theory]
    [InlineData("NotAllowedError: denied", "No passkey was provided by the authenticator.")]
    [InlineData("Something broke", "Something broke")]
    public async Task Create_JsFailure_ShowsError(string jsMessage, string expectedDetail)
    {
        // Arrange
        var (cut, module) = Render();
        module
            .Setup<string>("createCredential", _ => true)
            .SetException(new JSException(jsMessage));

        // Act
        await ClickCreateAsync(cut);

        // Assert
        var message = Assert.Single(this.Notifications().Messages);
        Assert.Equal(NotificationSeverity.Error, message.Severity);
        Assert.Equal(expectedDetail, message.Detail);
    }
}
