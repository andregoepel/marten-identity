namespace AndreGoepel.Marten.Identity.Security;

/// <summary>
/// Helpers for building a consistent <see cref="LoginAttemptKey"/> across the auth flows, so that
/// (for example) a password failure and a later two-factor failure for the same account land in
/// the same counter.
/// </summary>
public static class LoginAttemptKeys
{
    /// <summary>
    /// Normalizes an account identifier (email or user name) to a stable key part: trimmed and
    /// lower-cased invariantly, or <see langword="null"/> when blank.
    /// </summary>
    public static string? NormalizeAccount(string? accountIdentifier) =>
        string.IsNullOrWhiteSpace(accountIdentifier)
            ? null
            : accountIdentifier.Trim().ToLowerInvariant();
}
