using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;

/// <summary>
/// Registers the <see cref="AccountLinkBuilder"/> and its <see cref="MartenIdentityBlazorOptions"/>
/// so account pages that build mail links can render, and provides a
/// <see cref="NavigationManager"/> test double with a controllable base URI.
/// </summary>
internal static class AccountLinkTestSupport
{
    /// <summary>A trusted public origin, deliberately different from bUnit's circuit base URI
    /// (<c>http://localhost/</c>) so a link that uses it proves the configured origin wins.</summary>
    public const string PublicOrigin = "https://id.example.test/";

    public static IServiceCollection AddAccountLinkBuilder(
        this IServiceCollection services,
        string? publicBaseUri = PublicOrigin
    )
    {
        services.AddLogging();
        services.AddSingleton(
            Options.Create(
                new MartenIdentityBlazorOptions
                {
                    PublicBaseUri = publicBaseUri is null ? null : new Uri(publicBaseUri),
                }
            )
        );
        services.AddScoped<AccountLinkBuilder>();
        return services;
    }
}

/// <summary>
/// A <see cref="NavigationManager"/> initialized with an arbitrary base URI, standing in for a
/// Blazor circuit whose base URI the client controls.
/// </summary>
internal sealed class TestNavigationManager : NavigationManager
{
    public TestNavigationManager(string baseUri = "http://localhost/") =>
        Initialize(baseUri, baseUri);

    protected override void NavigateToCore(string uri, bool forceLoad) { }
}
