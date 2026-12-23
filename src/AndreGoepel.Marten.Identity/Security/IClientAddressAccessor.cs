namespace AndreGoepel.Marten.Identity.Security;

/// <summary>
/// Resolves the current request's client address for <see cref="ILoginAttemptLimiter"/> keying.
/// </summary>
public interface IClientAddressAccessor
{
    /// <summary>
    /// The remote client address, or <see langword="null"/> when it cannot be determined — for
    /// example inside an interactive Blazor circuit, where there is no active
    /// <c>HttpContext</c>. Callers must treat a null address as "address unknown" and fall back to
    /// the per-account throttle rather than inventing a shared placeholder. Hosts behind a reverse
    /// proxy must configure forwarded headers so this reflects the real client and not the proxy.
    /// </summary>
    string? GetClientAddress();
}
