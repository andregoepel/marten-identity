using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace AndreGoepel.Marten.Identity.Blazor.Tests;

/// <summary>
/// The startup gate that fails a non-Development host closed when
/// <see cref="MartenIdentityBlazorOptions.PublicBaseUri"/> is not a usable trusted origin.
/// </summary>
public sealed class PublicBaseUriStartupValidatorTests
{
    private static PublicBaseUriStartupValidator Build(Uri? publicBaseUri, string environmentName)
    {
        var options = Options.Create(
            new MartenIdentityBlazorOptions { PublicBaseUri = publicBaseUri }
        );
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(environmentName);
        return new PublicBaseUriStartupValidator(
            options,
            environment,
            NullLogger<PublicBaseUriStartupValidator>.Instance
        );
    }

    [Fact]
    public async Task StartAsync_ProductionWithoutPublicBaseUri_Throws()
    {
        // Arrange
        var validator = Build(publicBaseUri: null, environmentName: "Production");

        // Act / Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            validator.StartAsync(TestContext.Current.CancellationToken)
        );
    }

    [Fact]
    public async Task StartAsync_DevelopmentWithoutPublicBaseUri_DoesNotThrow()
    {
        // Arrange
        var validator = Build(publicBaseUri: null, environmentName: "Development");

        // Act
        var exception = await Record.ExceptionAsync(() =>
            validator.StartAsync(TestContext.Current.CancellationToken)
        );

        // Assert
        Assert.Null(exception);
    }

    [Fact]
    public async Task StartAsync_PublicBaseUriConfigured_DoesNotThrow()
    {
        // Arrange
        var validator = Build(new Uri("https://id.example.com/"), environmentName: "Production");

        // Act
        var exception = await Record.ExceptionAsync(() =>
            validator.StartAsync(TestContext.Current.CancellationToken)
        );

        // Assert
        Assert.Null(exception);
    }

    [Fact]
    public async Task StartAsync_RelativePublicBaseUri_ThrowsRegardlessOfEnvironment()
    {
        // Arrange
        var validator = Build(
            new Uri("/account", UriKind.Relative),
            environmentName: "Development"
        );

        // Act / Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            validator.StartAsync(TestContext.Current.CancellationToken)
        );
    }
}
