using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AndreGoepel.Marten.Identity.Blazor;

/// <summary>
/// Fails host startup when <see cref="MartenIdentityBlazorOptions.PublicBaseUri"/> is not a
/// usable trusted origin, so a misconfigured deployment cannot fall back to building account
/// mail links from the client-supplied circuit base URI (the origin-poisoning risk the option
/// closes).
/// <para>
/// Outside the Development environment an unset or non-absolute value throws from
/// <see cref="StartAsync"/>, which stops the application from starting (fail closed). In
/// Development an unset value only logs a warning so local runs keep working;
/// <see cref="AccountLinkBuilder"/> then falls back to the circuit base URI.
/// </para>
/// </summary>
internal sealed class PublicBaseUriStartupValidator(
    IOptions<MartenIdentityBlazorOptions> options,
    IHostEnvironment environment,
    ILogger<PublicBaseUriStartupValidator> logger
) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var publicBaseUri = options.Value.PublicBaseUri;

        if (publicBaseUri is not null)
        {
            if (!publicBaseUri.IsAbsoluteUri)
            {
                throw new InvalidOperationException(
                    $"MartenIdentityBlazorOptions.PublicBaseUri must be an absolute URI, but was "
                        + $"'{publicBaseUri}'. Set it to the application's public origin, e.g. "
                        + "new Uri(\"https://id.example.com/\")."
                );
            }

            return Task.CompletedTask;
        }

        if (environment.IsDevelopment())
        {
            logger.LogWarning(
                "MartenIdentityBlazorOptions.PublicBaseUri is not configured. Account mail links "
                    + "(password reset, email confirmation, invitations) will fall back to the "
                    + "Blazor circuit base URI, which the client supplies and the server does not "
                    + "validate against the request host. Configure it before deploying — outside "
                    + "the Development environment this stops the application from starting."
            );
            return Task.CompletedTask;
        }

        throw new InvalidOperationException(
            "MartenIdentityBlazorOptions.PublicBaseUri must be configured outside the Development "
                + "environment so account mail links are built from a trusted origin instead of the "
                + "client-supplied Blazor circuit base URI. Configure it via "
                + "AddMartenIdentityBlazor(options => options.PublicBaseUri = new Uri(\"https://id.example.com/\"))."
        );
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
