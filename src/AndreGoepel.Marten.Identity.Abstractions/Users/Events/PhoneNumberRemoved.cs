namespace AndreGoepel.Marten.Identity.Users.Events;

/// <summary>
/// The user's phone number was removed (set to none). A distinct event from
/// <see cref="PhoneNumberChanged" /> with a null number for the same reason as
/// <see cref="PasswordRemoved" />: the projection treats a null payload as "masked or
/// unchanged" and keeps the previous value (#67/#138), so a removal expressed that way was
/// silently ignored (MID-9). This event instructs the projection to clear the number. It
/// carries no personal data.
/// </summary>
public record PhoneNumberRemoved(UserId UserId) : IUserAuditedEvent
{
    public UserId ChangedBy { get; init; } = UserId;
    public DateTimeOffset ChangedAt { get; init; } = DateTimeOffset.UtcNow;
}
