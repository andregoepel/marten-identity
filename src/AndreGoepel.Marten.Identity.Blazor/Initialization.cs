using AndreGoepel.Design.Blazor;
using AndreGoepel.Marten.Configuration;
using AndreGoepel.Marten.Identity.Blazor.Components.Account;
using AndreGoepel.Marten.Identity.Blazor.Email;
using AndreGoepel.Marten.Identity.Blazor.Features;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AndreGoepel.Marten.Identity.Blazor;

public static class Initialization
{
    public static IServiceCollection AddMartenIdentityBlazor(
        this IServiceCollection services,
        Action<MartenIdentityBlazorOptions>? configureOptions = null
    )
    {
        services.AddCascadingAuthenticationState();
        services.AddScoped<
            AuthenticationStateProvider,
            IdentityRevalidatingAuthenticationStateProvider
        >();

        // The Blazor UI here builds on AndreGoepel.Design.Blazor components; some
        // (e.g. ConfirmService, injected by the admin pages) need its DI services.
        // Register them so hosts don't have to call AddDesignBlazor() themselves.
        // Idempotent (TryAdd) — a host that also calls it directly is fine.
        services.AddDesignBlazor();

        var options = services.AddOptions<MartenIdentityBlazorOptions>();
        if (configureOptions is not null)
        {
            options.Configure(configureOptions);
        }

        // Account mail links (password reset, email confirmation, invitation acceptance) are
        // built from the host-configured public base URI rather than the client-supplied
        // circuit base URI (#281). The startup validator fails the host closed when the option
        // is unset outside Development, so a production deployment can never serve the
        // vulnerable fallback.
        services.TryAddScoped<AccountLinkBuilder>();
        services.AddHostedService<PublicBaseUriStartupValidator>();

        // Feed the identity ApplicationName into the design system's brand name so
        // AppPageTitle renders "{page title} – {ApplicationName}" without every page
        // passing a Suffix (this replaces the old IdentityPageTitle wrapper). The
        // culture settings ride along the same binding: DesignBlazorOptions owns the
        // request-localization configuration, so hosts configure language once, here.
        // Bound lazily off IOptions so it picks up the host's configureOptions value.
        services
            .AddOptions<DesignBlazorOptions>()
            .Configure<IOptions<MartenIdentityBlazorOptions>>(
                (design, identity) =>
                {
                    design.BrandName = identity.Value.ApplicationName;
                    design.DefaultCulture = identity.Value.DefaultCulture;
                    design.SupportedCultures = identity.Value.SupportedCultures;
                }
            );

        // Backs IStringLocalizer for this library's own resources (#114). AddDesignBlazor
        // already calls this, but registering explicitly keeps the dependency honest — the
        // identity UI needs localization whether or not the design system happens to.
        services.AddLocalization();

        // Default feature-flag provider persists to Postgres via ISettingsStore, falling back
        // to the options baseline when nothing has been saved yet (#66). TryAdd lets a host
        // register its own provider that takes precedence. Registered here (not just by
        // AddMartenIdentity) so this package doesn't implicitly depend on the core package's
        // registration having already run.
        services.AddMartenConfiguration();
        services.TryAddScoped<IIdentityFeatureSettingsStore, MartenIdentityFeatureSettingsStore>();
        services.TryAddScoped<IIdentityFeatureProvider, MartenIdentityFeatureProvider>();

        // Invitation mail falls back to the host's existing password-reset path, so hosts
        // that register nothing keep working on upgrade. TryAdd lets one that wants proper
        // invitation copy register its own sender instead (#100).
        services.TryAddScoped<IUserInvitationEmailSender, DefaultUserInvitationEmailSender>();
        services.TryAddScoped<UserInvitationMailer>();

        return services;
    }
}
