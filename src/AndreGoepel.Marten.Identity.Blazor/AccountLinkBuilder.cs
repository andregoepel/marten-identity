using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AndreGoepel.Marten.Identity.Blazor;

/// <summary>
/// Builds absolute account-mail links (password reset, email confirmation, invitation
/// acceptance) from the host-configured <see cref="MartenIdentityBlazorOptions.PublicBaseUri"/>
/// rather than from the Blazor circuit's base URI.
/// <para>
/// In an interactive Server circuit the base URI comes from the client's <c>StartCircuit</c>
/// call and is not validated against the request host, so building a mailed link from
/// <see cref="NavigationManager.ToAbsoluteUri"/> lets an unauthenticated attacker open a
/// circuit with a forged origin, trigger a reset for a known address, and have the genuine
/// mail carry a link to their own host. Routing every mailed link through this one helper
/// keeps them anchored to the single trusted origin the host configured.
/// </para>
/// </summary>
internal sealed class AccountLinkBuilder(
    IOptions<MartenIdentityBlazorOptions> options,
    NavigationManager navigation,
    ILogger<AccountLinkBuilder> logger
)
{
    /// <summary>
    /// Builds an absolute link to <paramref name="relativePath"/> (resolved against the
    /// trusted public base URI) with <paramref name="queryParameters"/> appended. Null query
    /// values are dropped, matching the behaviour of
    /// <see cref="NavigationManagerExtensions.GetUriWithQueryParameters(NavigationManager, string, IReadOnlyDictionary{string, object})"/>.
    /// </summary>
    public string BuildLink(
        string relativePath,
        IReadOnlyDictionary<string, object?> queryParameters
    )
    {
        var absolute = new Uri(ResolveBaseUri(), relativePath.TrimStart('/')).AbsoluteUri;

        // NavigationManager is used only to serialize the query string here: the
        // (uri, parameters) overload treats the absolute uri as given and never resolves it
        // against — or otherwise consults — the circuit base URI.
        return navigation.GetUriWithQueryParameters(absolute, queryParameters);
    }

    private Uri ResolveBaseUri()
    {
        var configured = options.Value.PublicBaseUri;
        if (configured is not null)
        {
            return EnsureTrailingSlash(configured);
        }

        // Unreachable outside Development: PublicBaseUriStartupValidator stops the host from
        // starting when PublicBaseUri is unset in any other environment. In Development the
        // circuit base URI is used so local runs work without configuration; the missing value
        // was already reported once as a startup warning.
        if (logger.IsEnabled(LogLevel.Debug))
        {
            logger.LogDebug(
                "MartenIdentityBlazorOptions.PublicBaseUri is not configured; building the account "
                    + "link from the circuit base URI {BaseUri} (Development fallback).",
                navigation.BaseUri
            );
        }

        return new Uri(navigation.BaseUri);
    }

    private static Uri EnsureTrailingSlash(Uri uri) =>
        uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
}
