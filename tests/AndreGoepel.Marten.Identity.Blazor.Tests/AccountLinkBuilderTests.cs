using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace AndreGoepel.Marten.Identity.Blazor.Tests;

/// <summary>
/// Proves account mail links are built from the configured
/// <see cref="MartenIdentityBlazorOptions.PublicBaseUri"/>, never from the (client-controlled)
/// circuit base URI — the origin-poisoning fix for reset/confirmation links.
/// </summary>
public sealed class AccountLinkBuilderTests
{
    private const string TrustedOrigin = "https://id.example.com/";
    private const string AttackerOrigin = "https://attacker.example/";

    private static AccountLinkBuilder Build(
        string? publicBaseUri,
        string circuitBaseUri = AttackerOrigin
    )
    {
        var options = Options.Create(
            new MartenIdentityBlazorOptions
            {
                PublicBaseUri = publicBaseUri is null ? null : new Uri(publicBaseUri),
            }
        );
        return new AccountLinkBuilder(
            options,
            new TestNavigationManager(circuitBaseUri),
            NullLogger<AccountLinkBuilder>.Instance
        );
    }

    [Fact]
    public void BuildLink_PublicBaseUriConfigured_UsesConfiguredOrigin()
    {
        // Arrange
        var builder = Build(TrustedOrigin, circuitBaseUri: AttackerOrigin);

        // Act
        var link = builder.BuildLink(
            "Account/ResetPassword",
            new Dictionary<string, object?> { ["code"] = "abc" }
        );

        // Assert
        Assert.StartsWith("https://id.example.com/Account/ResetPassword", link);
        Assert.DoesNotContain("attacker.example", link);
    }

    [Fact]
    public void BuildLink_AttackerControlledCircuitBaseUri_IsIgnored()
    {
        // Arrange
        var builder = Build(TrustedOrigin, circuitBaseUri: AttackerOrigin);

        // Act
        var link = builder.BuildLink(
            "Account/ConfirmEmail",
            new Dictionary<string, object?> { ["userId"] = "u1", ["code"] = "c1" }
        );

        // Assert
        Assert.StartsWith(TrustedOrigin, link);
        Assert.DoesNotContain("attacker.example", link);
    }

    [Fact]
    public void BuildLink_AppendsQueryParameters()
    {
        // Arrange
        var builder = Build(TrustedOrigin);

        // Act
        var link = builder.BuildLink(
            "Account/ConfirmEmail",
            new Dictionary<string, object?> { ["userId"] = "u1", ["code"] = "c1" }
        );

        // Assert
        Assert.Contains("userId=u1", link);
        Assert.Contains("code=c1", link);
    }

    [Fact]
    public void BuildLink_NullQueryValue_IsDropped()
    {
        // Arrange
        var builder = Build(TrustedOrigin);

        // Act
        var link = builder.BuildLink(
            "Account/ConfirmEmail",
            new Dictionary<string, object?> { ["code"] = "c1", ["returnUrl"] = null }
        );

        // Assert
        Assert.Contains("code=c1", link);
        Assert.DoesNotContain("returnUrl", link);
    }

    [Fact]
    public void BuildLink_LeadingSlashRelativePath_ResolvesAgainstConfiguredOrigin()
    {
        // Arrange
        var builder = Build(TrustedOrigin);

        // Act
        var link = builder.BuildLink(
            "/Account/ConfirmEmailChange",
            new Dictionary<string, object?> { ["code"] = "c1" }
        );

        // Assert
        Assert.StartsWith("https://id.example.com/Account/ConfirmEmailChange", link);
    }

    [Fact]
    public void BuildLink_PublicBaseUriWithoutTrailingSlash_StillResolvesPath()
    {
        // Arrange
        var builder = Build("https://id.example.com");

        // Act
        var link = builder.BuildLink(
            "Account/ResetPassword",
            new Dictionary<string, object?> { ["code"] = "abc" }
        );

        // Assert
        Assert.StartsWith("https://id.example.com/Account/ResetPassword", link);
    }

    [Fact]
    public void BuildLink_NoPublicBaseUri_FallsBackToCircuitBaseUri()
    {
        // Arrange — Development fallback: nothing configured, so the circuit base URI is used.
        var builder = Build(publicBaseUri: null, circuitBaseUri: "https://dev-host.local/");

        // Act
        var link = builder.BuildLink(
            "Account/ResetPassword",
            new Dictionary<string, object?> { ["code"] = "abc" }
        );

        // Assert
        Assert.StartsWith("https://dev-host.local/Account/ResetPassword", link);
    }
}
