using AndreGoepel.Marten.Identity.Blazor.Components.Administration.Pages;
using AndreGoepel.Marten.Identity.Blazor.Features;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Administration;

public sealed class LoginFeaturesTests : BunitContext
{
    private readonly IIdentityFeatureSettingsStore _store =
        Substitute.For<IIdentityFeatureSettingsStore>();

    #region Helpers

    private IRenderedComponent<LoginFeatures> Render(IdentityFeatureSettings settings)
    {
        this.UseSignedInUser(null);
        _store.LoadAsync(Arg.Any<CancellationToken>()).Returns(settings);
        Services.AddSingleton(_store);
        return Render<LoginFeatures>();
    }

    #endregion

    [Fact]
    public void OnInit_FromConfiguration_ShowsConfigurationAlert()
    {
        // Arrange / Act
        var cut = Render(new IdentityFeatureSettings { FromConfiguration = true });

        // Assert
        Assert.NotEmpty(cut.FindAll(".rz-alert.rz-info"));
    }

    [Fact]
    public async Task Save_StoresCurrentTogglesAndHidesConfigurationAlert()
    {
        // Arrange
        var cut = Render(
            new IdentityFeatureSettings
            {
                FromConfiguration = true,
                EnableUserRegistration = false,
                EnableTwoFactor = true,
                EnablePasskey = false,
            }
        );

        // Act
        await cut.Find("form").SubmitAsync();

        // Assert
        await _store
            .Received(1)
            .SaveAsync(
                new IdentityFeatureSettings
                {
                    EnableUserRegistration = false,
                    EnableTwoFactor = true,
                    EnablePasskey = false,
                },
                Arg.Any<CancellationToken>()
            );
        Assert.Empty(cut.FindAll(".rz-alert.rz-info"));
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Success
        );
    }

    [Fact]
    public async Task Save_StoreThrows_ShowsErrorMessage()
    {
        // Arrange
        var cut = Render(new IdentityFeatureSettings());
        _store
            .SaveAsync(Arg.Any<IdentityFeatureSettings>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("database down"));

        // Act
        await cut.Find("form").SubmitAsync();

        // Assert
        Assert.Contains(this.Notifications().Messages, m => m.Detail == "database down");
    }
}
