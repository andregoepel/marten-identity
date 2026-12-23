using AndreGoepel.Marten.Configuration;
using AndreGoepel.Marten.Identity.Http;
using AndreGoepel.Marten.Identity.Roles;
using AndreGoepel.Marten.Identity.Security;
using AndreGoepel.Marten.Identity.Services;
using AndreGoepel.Marten.Identity.Settings;
using AndreGoepel.Marten.Identity.UserRoles;
using AndreGoepel.Marten.Identity.Users;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Quartz;

namespace AndreGoepel.Marten.Identity;

public static class Initialization
{
    public static IServiceCollection AddMartenIdentity(
        this IServiceCollection services,
        Action<IdentityOptions>? configureOptions = null
    )
    {
        services
            .AddAuthentication(options =>
            {
                options.DefaultScheme = IdentityConstants.ApplicationScheme;
                options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
            })
            .AddIdentityCookies();

        // Secure-by-default: the authentication cookies are only ever sent over
        // HTTPS. AddIdentityCookies() leaves SecurePolicy at SameAsRequest, so over
        // plain HTTP the cookie would lack the Secure flag and be exposed to
        // interception (#8, CWE-614). Hosts are expected to serve over HTTPS/HSTS.
        foreach (
            var scheme in new[]
            {
                IdentityConstants.ApplicationScheme,
                IdentityConstants.ExternalScheme,
                IdentityConstants.TwoFactorRememberMeScheme,
                IdentityConstants.TwoFactorUserIdScheme,
            }
        )
        {
            services.Configure<CookieAuthenticationOptions>(scheme, options =>
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always
            );
        }

        services.AddAuthorization();

        services
            .AddIdentityCore<User>(options =>
            {
                options.SignIn.RequireConfirmedAccount = true;
                options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;

                // Secure-by-default password policy: NIST 800-63B favours length over
                // composition. Identity defaults to RequiredLength = 6, which is below
                // any modern guidance; raise it to 12. Set before the host callback so
                // integrators can still override it (#8, CWE-521).
                options.Password.RequiredLength = 12;

                // Require a unique email (MID-6). Identity defaults this to false, which — with
                // the unique index on NormalizedEmail — lets the validator surface a friendly
                // conflict before the store's DB constraint would reject it. Set before the host
                // callback so integrators can still override it.
                options.User.RequireUniqueEmail = true;

                configureOptions?.Invoke(options);
            })
            .AddRoles<Role>()
            .AddUserManager<UserManager<User>>()
            .AddUserStore<UserStore<User>>()
            .AddRoleManager<RoleManager<Role>>()
            .AddRoleStore<RoleStore<Role>>()
            .AddSignInManager()
            .AddDefaultTokenProviders()
            // Invitations get their own token provider so their lifespan (7 days by
            // default) is independent of the 1-day default that password-reset tokens
            // rely on — a shared provider would force one lifespan onto both (#100).
            .AddTokenProvider<UserInvitationTokenProvider>(
                UserInvitationTokenProvider.ProviderName
            );

        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddScoped<IIdentityAuthorizer, IdentityAuthorizer>();
        services.AddScoped<UserStore<User>>();
        services.AddScoped<RoleStore<Role>>();
        services.AddScoped<UserInvitationService>();
        services.AddSingleton<LoginTokenProtector>();
        services.AddMartenConfiguration();

        // Application-level attempt throttling for the interactive auth flows (CWE-307). The
        // circuit / middleware handoff bypasses HTTP rate-limiting middleware, so a brute-force
        // attempt is otherwise unthrottled. The limiter is a process-wide singleton (shared state
        // across requests and circuits); TryAdd lets a host swap in a distributed implementation.
        services.AddHttpContextAccessor();
        services.AddOptions<LoginAttemptLimiterOptions>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ILoginAttemptLimiter, InMemoryLoginAttemptLimiter>();
        services.TryAddScoped<IClientAddressAccessor, HttpContextClientAddressAccessor>();

        return services;
    }

    public static IApplicationBuilder UseMartenIdentityMiddleware(this IApplicationBuilder app)
    {
        app.UseMiddleware<SetupRedirectMiddleware>();
        app.UseMiddleware<CookieLoginMiddleware>();
        return app;
    }

    public static IServiceCollection AddMartenIdentityCleanup(
        this IServiceCollection services,
        Action<DeletedUserCleanupOptions>? configure = null
    )
    {
        var opts = new DeletedUserCleanupOptions();
        configure?.Invoke(opts);
        services.Configure<DeletedUserCleanupOptions>(o =>
        {
            o.RetentionDays = opts.RetentionDays;
            o.CronSchedule = opts.CronSchedule;
        });

        var jobKey = new JobKey("DeletedUserCleanup", "MartenIdentity");
        services.AddQuartz(q =>
        {
            q.AddJob<DeletedUserCleanupJob>(j => j.WithIdentity(jobKey));
            q.AddTrigger(t =>
                t.ForJob(jobKey)
                    .WithIdentity("DeletedUserCleanupTrigger", "MartenIdentity")
                    .WithCronSchedule(opts.CronSchedule)
            );
        });
        services.AddQuartzHostedService(q => q.WaitForJobsToComplete = true);
        services.AddScoped<CleanupSettingsService>();
        services.AddHostedService<CleanupScheduleStartupService>();

        return services;
    }

    public static void InitializeIdentity(this global::Marten.StoreOptions options)
    {
        options.InitializeUsersStore();
        options.InitializeRolesStore();
        options.InitializeUserRolesStore();
        options.AddSettingsDocument<CleanupSettings>();
        options.AddSettingsDocument<IdentityFeatureSettingsDocument>();
    }
}
