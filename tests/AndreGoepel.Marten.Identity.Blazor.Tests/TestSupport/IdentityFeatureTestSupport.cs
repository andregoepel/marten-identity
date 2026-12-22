using AndreGoepel.Marten.Identity.Blazor.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;

/// <summary>
/// Registers a stub <see cref="IIdentityFeatureProvider"/> so a component test can render a page
/// that hosts an <c>IdentityFeatureGuard</c>. Defaults to every feature enabled; pass explicit
/// flags to exercise a page whose feature is turned off.
/// </summary>
internal static class IdentityFeatureTestSupport
{
    public static IServiceCollection AddIdentityFeatureProvider(
        this IServiceCollection services,
        IdentityFeatureFlags? flags = null
    )
    {
        services.AddSingleton<IIdentityFeatureProvider>(
            new StubIdentityFeatureProvider(flags ?? new())
        );
        return services;
    }

    public static IServiceCollection TryAddIdentityFeatureProvider(
        this IServiceCollection services,
        IdentityFeatureFlags? flags = null
    )
    {
        services.TryAddSingleton<IIdentityFeatureProvider>(
            new StubIdentityFeatureProvider(flags ?? new())
        );
        return services;
    }

    private sealed class StubIdentityFeatureProvider(IdentityFeatureFlags flags)
        : IIdentityFeatureProvider
    {
        public ValueTask<IdentityFeatureFlags> GetAsync(
            CancellationToken cancellationToken = default
        ) => ValueTask.FromResult(flags);
    }
}
