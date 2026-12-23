using System.Buffers.Text;
using System.Text.Json;
using AndreGoepel.Marten.Identity.Http;
using AndreGoepel.Marten.Identity.Users;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace AndreGoepel.Marten.Identity.Blazor.Components.Account;

public static class IdentityComponentsEndpointRouteBuilderExtensions
{
    public static IEndpointConventionBuilder MapAdditionalIdentityEndpoints(
        this IEndpointRouteBuilder endpoints
    )
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var accountGroup = endpoints.MapGroup("/Account");

        accountGroup.MapPost(
            "/Logout",
            async ([FromServices] SignInManager<User> signInManager, [FromForm] string returnUrl) =>
            {
                await signInManager.SignOutAsync();
                // Validate the returnUrl before building the redirect. Concatenating
                // a crafted value (e.g. "//evil.com" -> "~//evil.com") makes
                // LocalRedirect throw InvalidOperationException (HTTP 500) instead of
                // redirecting (#11, CWE-601 mitigated). LocalUrl.OrDefault guarantees
                // a safe rooted path.
                return TypedResults.LocalRedirect(LocalUrl.OrDefault(returnUrl, "/"));
            }
        );

        accountGroup.MapGet(
            "/SignOutAndRedirect",
            async (HttpContext context, [FromServices] SignInManager<User> signInManager) =>
            {
                // This GET sign-out exists because an interactive Blazor circuit cannot
                // write the sign-out cookie itself (the DeletePersonalData flow force-
                // navigates here). Reject cross-site requests so a third-party page cannot
                // force a sign-out via <img>/link/prefetch (logout CSRF, #A-1). A same-
                // origin top-level navigation reports Sec-Fetch-Site: same-origin; a
                // cross-site request reports cross-site. Fail closed without signing out.
                var site = context.Request.Headers["Sec-Fetch-Site"].FirstOrDefault();
                if (string.Equals(site, "cross-site", StringComparison.OrdinalIgnoreCase))
                    return TypedResults.LocalRedirect("~/");

                await signInManager.SignOutAsync();
                return TypedResults.LocalRedirect("~/");
            }
        );

        accountGroup.MapPost(
            "/PasskeyCreationOptions",
            async (
                HttpContext context,
                [FromServices] UserManager<User> userManager,
                [FromServices] SignInManager<User> signInManager
            ) =>
            {
                var user = await userManager.GetUserAsync(context.User);
                if (user is null)
                {
                    return Results.NotFound(
                        $"Unable to load user with ID '{userManager.GetUserId(context.User)}'."
                    );
                }

                var userId = await userManager.GetUserIdAsync(user);
                var userName = await userManager.GetUserNameAsync(user) ?? "User";
                var optionsJson = await signInManager.MakePasskeyCreationOptionsAsync(
                    new()
                    {
                        Id = userId,
                        Name = userName,
                        DisplayName = userName,
                    }
                );
                return TypedResults.Content(optionsJson, contentType: "application/json");
            }
        );

        accountGroup.MapPost(
            "/PasskeyRequestOptions",
            async (
                [FromServices] SignInManager<User> signInManager,
                [FromQuery] string? username
            ) =>
            {
                // Do not resolve the supplied username to a user here. Returning
                // user-specific request options (e.g. that account's allowCredentials)
                // only when the username exists lets an attacker enumerate valid
                // usernames (#13, CWE-204). Always issue generic options; discoverable
                // (resident) passkeys — the modern default — authenticate without an
                // allow-list, so the legitimate flow is unaffected.
                var optionsJson = await signInManager.MakePasskeyRequestOptionsAsync(user: null);
                return TypedResults.Content(optionsJson, contentType: "application/json");
            }
        );

        accountGroup.MapPost(
            "/PasskeyAssertion",
            async (
                HttpContext context,
                [FromServices] SignInManager<User> signInManager,
                [FromQuery] string? returnUrl
            ) =>
            {
                using var reader = new StreamReader(context.Request.Body);
                var credentialJson = await reader.ReadToEndAsync();

                var result = await signInManager.PasskeySignInAsync(credentialJson);

                var safeReturnUrl = LocalUrl.OrDefault(returnUrl, "/dashboard");

                if (result.Succeeded)
                    return Results.Content(safeReturnUrl, contentType: "text/plain");
                if (result.IsLockedOut)
                    return Results.Content("/Account/Lockout", contentType: "text/plain");
                if (result.RequiresTwoFactor)
                    return Results.Content(
                        $"/Account/LoginWith2fa?returnUrl={Uri.EscapeDataString(safeReturnUrl)}",
                        contentType: "text/plain"
                    );

                return Results.Content(
                    "Invalid passkey login attempt.",
                    contentType: "text/plain",
                    statusCode: 400
                );
            }
        );

        var manageGroup = accountGroup.MapGroup("/Manage").RequireAuthorization();

        var loggerFactory = endpoints.ServiceProvider.GetRequiredService<ILoggerFactory>();
        var resetAuthenticatorLogger = loggerFactory.CreateLogger("ResetAuthenticator");
        var downloadLogger = loggerFactory.CreateLogger("DownloadPersonalData");

        manageGroup.MapPost(
            "/PasskeyAttestation",
            async (
                HttpContext context,
                [FromServices] UserManager<User> userManager,
                [FromServices] SignInManager<User> signInManager
            ) =>
            {
                using var reader = new StreamReader(context.Request.Body);
                var credentialJson = await reader.ReadToEndAsync();

                var user = await userManager.GetUserAsync(context.User);
                if (user is null)
                    return Results.Unauthorized();

                var attestationResult = await signInManager.PerformPasskeyAttestationAsync(
                    credentialJson
                );
                if (!attestationResult.Succeeded)
                    return Results.Content(
                        attestationResult.Failure?.Message ?? "Attestation failed.",
                        contentType: "text/plain",
                        statusCode: 400
                    );

                var addResult = await userManager.AddOrUpdatePasskeyAsync(
                    user,
                    attestationResult.Passkey
                );
                if (!addResult.Succeeded)
                    return Results.Content(
                        addResult.Errors.FirstOrDefault()?.Description ?? "Could not save passkey.",
                        contentType: "text/plain",
                        statusCode: 400
                    );

                var credentialId = Base64Url.EncodeToString(attestationResult.Passkey.CredentialId);
                return Results.Content(credentialId, contentType: "text/plain");
            }
        );

        manageGroup
            .MapPost(
                "/ResetAuthenticator/ConfirmReset",
                async (
                    HttpContext context,
                    [FromServices] UserManager<User> userManager,
                    [FromServices] SignInManager<User> signInManager
                ) =>
                {
                    var user = await userManager.GetUserAsync(context.User);
                    if (user is null)
                    {
                        return Results.NotFound(
                            $"Unable to load user with ID '{userManager.GetUserId(context.User)}'."
                        );
                    }

                    await userManager.SetTwoFactorEnabledAsync(user, false);
                    await userManager.ResetAuthenticatorKeyAsync(user);
                    var userId = await userManager.GetUserIdAsync(user);
                    if (resetAuthenticatorLogger.IsEnabled(LogLevel.Information))
                        resetAuthenticatorLogger.LogInformation(
                            "User with ID '{UserId}' has reset their authentication app key.",
                            userId
                        );

                    await signInManager.RefreshSignInAsync(user);

                    return TypedResults.LocalRedirect("~/Account/Manage/EnableAuthenticator");
                }
            )
            .AddEndpointFilter<ValidateAntiforgeryEndpointFilter>();

        manageGroup
            .MapPost(
                "/DownloadPersonalData",
                async (
                    HttpContext context,
                    [FromServices] UserManager<User> userManager,
                    [FromServices] AuthenticationStateProvider authenticationStateProvider
                ) =>
                {
                    var user = await userManager.GetUserAsync(context.User);
                    if (user is null)
                    {
                        return Results.NotFound(
                            $"Unable to load user with ID '{userManager.GetUserId(context.User)}'."
                        );
                    }

                    var userId = await userManager.GetUserIdAsync(user);
                    if (downloadLogger.IsEnabled(LogLevel.Information))
                        downloadLogger.LogInformation(
                            "User with ID '{UserId}' asked for their personal data.",
                            userId
                        );

                    // Only include personal data for download
                    var personalData = new Dictionary<string, string>();
                    var personalDataProps = typeof(User)
                        .GetProperties()
                        .Where(prop => Attribute.IsDefined(prop, typeof(PersonalDataAttribute)));
                    foreach (var p in personalDataProps)
                    {
                        personalData.Add(p.Name, p.GetValue(user)?.ToString() ?? "null");
                    }

                    // Only enumerate external logins when the store supports them. The
                    // Marten-backed UserStore does not implement IUserLoginStore<TUser>
                    // (no external/OAuth providers), so GetLoginsAsync would otherwise
                    // throw NotSupportedException and break the whole data export.
                    if (userManager.SupportsUserLogin)
                    {
                        var logins = await userManager.GetLoginsAsync(user);
                        foreach (var l in logins)
                        {
                            personalData.Add(
                                $"{l.LoginProvider} external login provider key",
                                l.ProviderKey
                            );
                        }
                    }

                    // Never export the authenticator key: it is a live, reusable TOTP
                    // seed. Bundling it into an unencrypted file users routinely email to
                    // themselves or sync to the cloud turns a privacy feature into a
                    // credential-leak vector (#17, GDPR Art. 32). Export a non-reusable
                    // status indicator instead.
                    personalData.Add(
                        "Two-factor authentication",
                        await userManager.GetTwoFactorEnabledAsync(user) ? "enabled" : "disabled"
                    );
                    var fileBytes = JsonSerializer.SerializeToUtf8Bytes(personalData);

                    context.Response.Headers.TryAdd(
                        "Content-Disposition",
                        "attachment; filename=PersonalData.json"
                    );
                    return TypedResults.File(
                        fileBytes,
                        contentType: "application/json",
                        fileDownloadName: "PersonalData.json"
                    );
                }
            )
            .AddEndpointFilter<ValidateAntiforgeryEndpointFilter>();

        return accountGroup;
    }
}
