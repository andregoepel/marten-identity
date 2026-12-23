namespace AndreGoepel.Marten.Identity.Security;

/// <summary>
/// Identifies the subject of an authentication attempt for throttling. Either part may be
/// <see langword="null"/>: a null part simply drops out of the key, so the limiter still
/// throttles on whatever is known (the per-account dimension is the authoritative control and
/// never depends on the address being available). <see cref="AccountIdentifier"/> must be
/// normalized by the caller — trimmed and lower-cased invariantly — so that casing variants of
/// the same address share one counter.
/// </summary>
public readonly record struct LoginAttemptKey(string? ClientAddress, string? AccountIdentifier);

/// <summary>
/// The outcome of <see cref="ILoginAttemptLimiter.Check"/>.
/// </summary>
/// <param name="IsBlocked">Whether the attempt must be rejected.</param>
/// <param name="RetryAfter">How long until the block lifts; <see cref="TimeSpan.Zero"/> when not blocked.</param>
public readonly record struct LoginAttemptResult(bool IsBlocked, TimeSpan RetryAfter)
{
    /// <summary>A non-blocked result.</summary>
    public static LoginAttemptResult Allowed { get; } = new(false, TimeSpan.Zero);
}

/// <summary>
/// Application-level throttle for the interactive authentication flows (login, two-factor,
/// recovery-code, password reset, registration). These run as Blazor Server circuit actions or
/// through the cookie sign-in middleware handoff, so ASP.NET Core's HTTP rate-limiting middleware
/// does not see them per attempt; this limiter closes that gap (CWE-307).
/// <para>
/// Counts are kept per account and per client address independently. The default implementation
/// is in-memory and per-process; a host that scales out can register its own backing store via
/// this interface.
/// </para>
/// </summary>
public interface ILoginAttemptLimiter
{
    /// <summary>
    /// Returns whether an attempt for <paramref name="key"/> is currently throttled, without
    /// recording anything. Call before verifying credentials and reject on <c>IsBlocked</c>.
    /// </summary>
    LoginAttemptResult Check(LoginAttemptKey key);

    /// <summary>Records one failed attempt for <paramref name="key"/>.</summary>
    void RegisterFailure(LoginAttemptKey key);

    /// <summary>
    /// Clears the account's failure counter after a genuine success, so a legitimate user is not
    /// penalized by earlier typos. The per-address counter is left intact so a success on one
    /// account cannot reset an address that is spraying many accounts.
    /// </summary>
    void RegisterSuccess(LoginAttemptKey key);
}
