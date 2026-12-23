namespace AndreGoepel.Marten.Identity.Users.Events;

/// <summary>
/// The user's password was removed (set to none), e.g. via <c>UserManager.RemovePasswordAsync</c>.
/// A distinct event from <see cref="PasswordChanged" /> with a null hash: there, null means
/// "masked or unchanged" and the projection deliberately keeps the previous value (#67/#138),
/// so a genuine removal expressed as <c>PasswordChanged(null)</c> was silently ignored and the
/// old hash stayed valid (MID-9). This event instead instructs the projection to clear the hash.
/// It carries no personal data.
/// </summary>
public record PasswordRemoved(UserId UserId) : IUserAuditedEvent
{
    public UserId ChangedBy { get; init; } = UserId;
    public DateTimeOffset ChangedAt { get; init; } = DateTimeOffset.UtcNow;
}
