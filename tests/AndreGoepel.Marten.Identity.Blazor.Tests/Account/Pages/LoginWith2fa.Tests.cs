using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages;
using AndreGoepel.Marten.Identity.Http;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages;

public class LoginWith2FaTests : BunitContext
{
    #region Helpers

    private IRenderedComponent<LoginWith2fa> Render(string? error = null, string? returnUrl = null)
    {
        this.UseLooseJSInterop();
        var notificationService = new NotificationService();
        Services.AddSingleton(notificationService);
        Services.AddSingleton(new LoginTokenProtector(DataProtectionProvider.Create("Tests")));

        var nav = Services.GetRequiredService<NavigationManager>();
        var query = new List<string>();
        if (error is not null)
            query.Add($"Error={Uri.EscapeDataString(error)}");
        if (returnUrl is not null)
            query.Add($"ReturnUrl={Uri.EscapeDataString(returnUrl)}");
        nav.NavigateTo(
            "/Account/LoginWith2fa" + (query.Count > 0 ? "?" + string.Join("&", query) : "")
        );

        return Render<LoginWith2fa>();
    }

    private NotificationService Notifications => Services.GetRequiredService<NotificationService>();

    #endregion

    #region Error query param

    [Fact]
    public void LoginWith2fa_WithErrorInvalid_ShowsErrorNotification()
    {
        // Arrange / Act
        Render(error: "invalid");

        // Assert
        Assert.Single(Notifications.Messages);
    }

    [Fact]
    public void LoginWith2fa_WithErrorInvalid_NotificationHasCorrectSeverity()
    {
        // Arrange / Act
        Render(error: "invalid");

        // Assert
        Assert.Equal(NotificationSeverity.Error, Notifications.Messages[0].Severity);
    }

    [Fact]
    public void LoginWith2fa_WithoutError_NoNotification()
    {
        // Arrange / Act
        Render();

        // Assert
        Assert.Empty(Notifications.Messages);
    }

    [Fact]
    public void LoginWith2fa_WithErrorThrottled_ShowsThrottleNotification()
    {
        // The limiter redirects back with error=throttled when two-factor attempts are
        // throttled (MID-7); the page surfaces a generic, non-enumerating message.
        // Arrange / Act
        Render(error: "throttled");

        // Assert
        var message = Assert.Single(Notifications.Messages);
        Assert.Equal(NotificationSeverity.Error, message.Severity);
    }

    #endregion

    #region Rendering

    [Fact]
    public void LoginWith2fa_OnRender_ShowsAuthenticatorCodeInput()
    {
        // Arrange / Act
        var cut = Render();

        // Assert
        Assert.Contains("Authenticator code", cut.Markup);
    }

    [Fact]
    public void LoginWith2fa_OnRender_ShowsRecoveryCodeLink()
    {
        // Arrange / Act
        var cut = Render();

        // Assert
        Assert.Contains("recovery code", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    #endregion
}
