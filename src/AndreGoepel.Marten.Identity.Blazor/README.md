# AndreGoepel.Marten.Identity.Blazor

Blazor Server UI for [AndreGoepel.Marten.Identity](https://www.nuget.org/packages/AndreGoepel.Marten.Identity) — a complete set of ready-to-use Razor components for authentication and user management built on [Radzen Blazor](https://blazor.radzen.com/).

## Requirements

- .NET 10
- AndreGoepel.Marten.Identity 1.x
- Radzen.Blazor 10.x

## Installation

```
dotnet add package AndreGoepel.Marten.Identity.Blazor
```

## Usage

### 1. Register services

```csharp
builder.Services.AddMartenIdentity();       // from AndreGoepel.Marten.Identity
builder.Services.AddMartenIdentityBlazor(options =>
{
    // Required outside Development — see "Public base URI for account mail links" below.
    options.PublicBaseUri = new Uri("https://id.example.com/");
});
builder.Services.AddRadzenComponents();
```

`AddMartenIdentityBlazor` also registers `CascadingAuthenticationState` and
`IdentityRevalidatingAuthenticationStateProvider`.

### Public base URI for account mail links

Account mail links — password reset, email confirmation, invitation acceptance — are built
from `MartenIdentityBlazorOptions.PublicBaseUri`, **not** from the Blazor circuit's base URI.
In an interactive Server circuit the base URI is supplied by the client on `StartCircuit` and
is not validated against the request host, so building a mailed link from it would let an
attacker open a circuit with a forged origin, trigger a password reset for a known address,
and have the genuine mail carry a link pointing at their own host.

- Set `PublicBaseUri` to the application's public origin (an absolute URI; a trailing slash is
  recommended).
- It is **required outside the Development environment**: the host fails to start when it is
  unset or non-absolute (fail closed).
- In Development an unset value only logs a warning and links fall back to the circuit base URI
  so local runs keep working.

### 2. Map endpoints

```csharp
app.MapAdditionalIdentityEndpoints(); // /Account/Logout, passkey endpoints, personal data download, etc.
```

### 3. Include the component assembly in routing

```csharp
app.MapRazorComponents<App>()
   .AddInteractiveServerRenderMode()
   .AddAdditionalAssemblies(typeof(AndreGoepel.Marten.Identity.Blazor.Initialization).Assembly);
```

This makes the routable pages in the RCL (e.g. `/Account/Login`) discoverable by the Blazor router.

## Feature flags (registration, 2FA, passkeys)

The registration, two-factor and passkey features can be turned off. Disabling a feature
hides its UI **and** makes its setup pages/endpoints unreachable by direct URL — the
login-time 2FA/recovery challenge stays reachable so users who already enrolled can still
sign in, and passkey login falls back to password.

**1. Baseline from configuration** (all default `true`):

```csharp
builder.Services.AddMartenIdentityBlazor(options =>
{
    options.EnableUserRegistration = true;
    options.EnableTwoFactor = true;
    options.EnablePasskey = false; // e.g. passkeys off
});
```

**2. Enforce the gate** — add the middleware after authentication/authorization and before
`MapRazorComponents` / `MapAdditionalIdentityEndpoints` so it can block both pages and the
passkey endpoints:

```csharp
app.UseAuthentication();
app.UseAuthorization();
app.UseMartenIdentityFeatureGate();   // blocks disabled-feature pages/endpoints
app.MapAdditionalIdentityEndpoints();
app.MapRazorComponents<App>() /* … */;
```

**3. Runtime override (optional).** To source the flags from a store (e.g. an admin
settings page) where the persisted value beats configuration, register your own
`IIdentityFeatureProvider` — it takes precedence over the built-in options-backed default:

```csharp
builder.Services.AddScoped<IIdentityFeatureProvider, MyDbFeatureProvider>();
```

```csharp
public sealed class MyDbFeatureProvider(IMyStore store) : IIdentityFeatureProvider
{
    public async ValueTask<IdentityFeatureFlags> GetAsync(CancellationToken ct = default)
    {
        var saved = await store.GetIdentityFlagsAsync(ct); // DB value takes precedence
        return new IdentityFeatureFlags
        {
            UserRegistration = saved.Registration,
            TwoFactor = saved.TwoFactor,
            Passkey = saved.Passkey,
        };
    }
}
```

Your own account-navigation links should call the same provider to hide entry points to
disabled features.

## What's included

| Area | Components / Pages |
|---|---|
| **Account** | Login, Register, ForgotPassword, ResetPassword, ConfirmEmail, Lockout, AccessDenied, and more |
| **Account / Manage** | Profile, Email, ChangePassword, SetPassword, TwoFactorAuthentication, EnableAuthenticator, GenerateRecoveryCodes, Passkeys, PersonalData, DeletePersonalData |
| **Administration** | Users grid, Roles grid, user/role assignment dialogs |
| **Shared** | `RedirectToLogin`, `ShowRecoveryCodes`, `PasskeySubmit` |
| **Layout** | `LoginLayout` |

## Theming & design

The UI is styled by the **[AndreGoepel.Design.Blazor](https://github.com/andregoepel/design-blazor)**
design system (a separate NuGet package) — an emerald-accented look with matching light
and dark modes, built by remapping Radzen's variables onto a token system. Reference its
stylesheet (`_content/AndreGoepel.Design.Blazor/css/design.css`) **after** Radzen's
`material-base.css` in your host.

To build new pages or controls that fit the existing look, follow the design system's
[`DESIGN.md`](https://github.com/andregoepel/design-blazor/blob/main/src/AndreGoepel.Design.Blazor/DESIGN.md)
— it documents the tokens, typography, component recipes (forms, buttons, cards, badges,
tables, alerts, empty states), the `ag-*` helper classes, and the Radzen overrides to be
aware of.

## License

MIT
