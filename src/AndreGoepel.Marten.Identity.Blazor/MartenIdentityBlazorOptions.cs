using AndreGoepel.Marten.Identity.Blazor.Features;

namespace AndreGoepel.Marten.Identity.Blazor;

public sealed class MartenIdentityBlazorOptions
{
    /// <summary>
    /// Application/brand name appended to page titles (rendered as "{page title} – {ApplicationName}").
    /// Configured by the host at module initialization. When null or empty, page titles render
    /// without a suffix — the library ships no default branding.
    /// </summary>
    public string? ApplicationName { get; set; }

    /// <summary>
    /// Absolute public origin the application is reached at (for example
    /// <c>https://id.example.com/</c>). Every account mail link — password reset, email
    /// confirmation, invitation acceptance — is built from this value rather than from the
    /// Blazor circuit's base URI, which the client supplies on <c>StartCircuit</c> and the
    /// server does not validate against the request host. Without it an attacker could open a
    /// circuit with a forged base URI, trigger a reset for a known address, and have the
    /// genuine mail carry a link pointing at their own host.
    /// <para>
    /// Required outside the Development environment: the host fails to start when it is unset
    /// (see <see cref="PublicBaseUriStartupValidator"/>). In Development an unset value only
    /// logs a warning and <see cref="AccountLinkBuilder"/> falls back to the circuit base URI
    /// so local runs keep working. Must be an absolute URI; a trailing slash is recommended so
    /// relative paths resolve predictably.
    /// </para>
    /// </summary>
    public Uri? PublicBaseUri { get; set; }

    /// <summary>
    /// Configuration baseline for the identity feature flags (#66). These are the values the
    /// default <see cref="IIdentityFeatureProvider"/> serves; a host that persists the flags
    /// registers its own provider whose stored value takes precedence. All default to
    /// <c>true</c>, so the full feature set is available unless a host opts out.
    /// </summary>
    public bool EnableUserRegistration { get; set; } = true;

    /// <inheritdoc cref="EnableUserRegistration" />
    public bool EnableTwoFactor { get; set; } = true;

    /// <inheritdoc cref="EnableUserRegistration" />
    public bool EnablePasskey { get; set; } = true;

    /// <summary>
    /// Culture used until a visitor picks one, as a two-letter code (#114). Should also appear
    /// in <see cref="SupportedCultures"/>. Flows into the design system's
    /// <c>DesignBlazorOptions</c>, which owns the request-localization configuration.
    /// </summary>
    public string DefaultCulture { get; set; } = "en";

    /// <summary>
    /// Cultures this app offers, in the order the language switcher renders them. The identity
    /// UI ships English and German resources; listing a culture without resources falls back to
    /// English rather than failing.
    /// </summary>
    public IList<string> SupportedCultures { get; set; } = ["en", "de"];
}
