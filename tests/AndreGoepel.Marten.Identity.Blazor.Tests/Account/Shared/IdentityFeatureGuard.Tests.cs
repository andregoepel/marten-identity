using AndreGoepel.Marten.Identity.Blazor.Components.Account.Shared;
using AndreGoepel.Marten.Identity.Blazor.Features;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Shared;

public class IdentityFeatureGuardTests : BunitContext
{
    [Fact]
    public void FeatureEnabled_StaysOnPage()
    {
        // Arrange
        Services.AddIdentityFeatureProvider(new IdentityFeatureFlags { UserRegistration = true });
        var nav = Services.GetRequiredService<NavigationManager>();

        // Act
        Render<IdentityFeatureGuard>(p => p.Add(g => g.Feature, IdentityFeature.UserRegistration));

        // Assert
        Assert.Equal("http://localhost/", nav.Uri);
    }

    [Fact]
    public void FeatureDisabled_RedirectsToLogin()
    {
        // Arrange
        // In-circuit navigation never reaches the HTTP gate, so the guard must redirect itself
        // when its feature is off (MIB-2).
        Services.AddIdentityFeatureProvider(new IdentityFeatureFlags { Passkey = false });
        var nav = Services.GetRequiredService<NavigationManager>();

        // Act
        Render<IdentityFeatureGuard>(p => p.Add(g => g.Feature, IdentityFeature.Passkey));

        // Assert
        Assert.StartsWith("http://localhost/Account/Login", nav.Uri);
    }
}
