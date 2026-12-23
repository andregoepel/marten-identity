namespace AndreGoepel.Marten.Identity.Security;

/// <summary>
/// Thresholds for <see cref="ILoginAttemptLimiter"/>. Configure via the options pattern, e.g.
/// <c>services.Configure&lt;LoginAttemptLimiterOptions&gt;(o =&gt; o.MaxAccountFailures = 10)</c>.
/// Defaults follow OWASP guidance: a handful of failures per account over a short window, plus a
/// looser per-address cap that still catches credential-stuffing spray across many accounts.
/// </summary>
public sealed class LoginAttemptLimiterOptions
{
    /// <summary>Master switch; set to <see langword="false"/> to disable throttling entirely.</summary>
    public bool Enabled { get; set; } = true;

    #region Per-account dimension

    /// <summary>Failed attempts for one account within <see cref="AccountWindow"/> before it is throttled.</summary>
    public int MaxAccountFailures { get; set; } = 5;

    /// <summary>Rolling window over which <see cref="MaxAccountFailures"/> is counted.</summary>
    public TimeSpan AccountWindow { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How long an account stays throttled once it trips the threshold.</summary>
    public TimeSpan AccountLockout { get; set; } = TimeSpan.FromMinutes(15);

    #endregion

    #region Per-address dimension

    /// <summary>
    /// Failed attempts from one client address within <see cref="AddressWindow"/> before it is
    /// throttled across all accounts. Kept comfortably above <see cref="MaxAccountFailures"/> so a
    /// few distinct users behind one NAT are not caught, while a spray across accounts is. Aligns
    /// in spirit with the coarser per-IP request cap the host (app-foundation) applies at the HTTP
    /// layer; the two are complementary (request volume vs. failed-attempt count).
    /// </summary>
    public int MaxAddressFailures { get; set; } = 20;

    /// <summary>Rolling window over which <see cref="MaxAddressFailures"/> is counted.</summary>
    public TimeSpan AddressWindow { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How long an address stays throttled once it trips the threshold.</summary>
    public TimeSpan AddressLockout { get; set; } = TimeSpan.FromMinutes(15);

    #endregion
}
