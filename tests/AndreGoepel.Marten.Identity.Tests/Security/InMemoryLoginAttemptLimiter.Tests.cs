using AndreGoepel.Marten.Identity.Security;
using Microsoft.Extensions.Options;

namespace AndreGoepel.Marten.Identity.Tests.Security;

public class InMemoryLoginAttemptLimiterTests
{
    #region Helpers

    private static readonly DateTimeOffset Start = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static LoginAttemptLimiterOptions Options(
        int maxAccount = 3,
        int maxAddress = 5,
        int windowMinutes = 10,
        int lockoutMinutes = 10,
        bool enabled = true
    ) =>
        new()
        {
            Enabled = enabled,
            MaxAccountFailures = maxAccount,
            AccountWindow = TimeSpan.FromMinutes(windowMinutes),
            AccountLockout = TimeSpan.FromMinutes(lockoutMinutes),
            MaxAddressFailures = maxAddress,
            AddressWindow = TimeSpan.FromMinutes(windowMinutes),
            AddressLockout = TimeSpan.FromMinutes(lockoutMinutes),
        };

    private static InMemoryLoginAttemptLimiter Build(
        LoginAttemptLimiterOptions options,
        TimeProvider time
    ) => new(Microsoft.Extensions.Options.Options.Create(options), time);

    private static LoginAttemptKey Key(
        string? account = "alice",
        string? address = "203.0.113.5"
    ) => new(address, account);

    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now = _now.Add(by);
    }

    #endregion

    [Fact]
    public void Check_NoFailures_IsAllowed()
    {
        // Arrange
        var limiter = Build(Options(), new FakeTimeProvider(Start));

        // Act
        var result = limiter.Check(Key());

        // Assert
        Assert.False(result.IsBlocked);
    }

    [Fact]
    public void RegisterFailure_BelowAccountThreshold_StaysAllowed()
    {
        // Arrange
        var limiter = Build(Options(maxAccount: 3), new FakeTimeProvider(Start));

        // Act
        limiter.RegisterFailure(Key());
        limiter.RegisterFailure(Key());

        // Assert
        Assert.False(limiter.Check(Key()).IsBlocked);
    }

    [Fact]
    public void RegisterFailure_ReachesAccountThreshold_BlocksAccount()
    {
        // Arrange
        var limiter = Build(Options(maxAccount: 3, maxAddress: 99), new FakeTimeProvider(Start));

        // Act
        for (var i = 0; i < 3; i++)
            limiter.RegisterFailure(Key());

        // Assert
        var result = limiter.Check(Key());
        Assert.True(result.IsBlocked);
        Assert.True(result.RetryAfter > TimeSpan.Zero);
    }

    [Fact]
    public void Lockout_Expires_AfterBackoff_AllowsAgain()
    {
        // Arrange
        var time = new FakeTimeProvider(Start);
        var limiter = Build(Options(maxAccount: 3, lockoutMinutes: 10), time);
        for (var i = 0; i < 3; i++)
            limiter.RegisterFailure(Key());
        Assert.True(limiter.Check(Key()).IsBlocked);

        // Act — advance past the lockout window
        time.Advance(TimeSpan.FromMinutes(11));

        // Assert
        Assert.False(limiter.Check(Key()).IsBlocked);
    }

    [Fact]
    public void Failures_OutsideWindow_DoNotAccumulate()
    {
        // Arrange
        var time = new FakeTimeProvider(Start);
        var limiter = Build(Options(maxAccount: 3, windowMinutes: 10), time);

        // Act — three failures spread so no three fall inside one 10-minute window
        limiter.RegisterFailure(Key());
        time.Advance(TimeSpan.FromMinutes(6));
        limiter.RegisterFailure(Key());
        time.Advance(TimeSpan.FromMinutes(6)); // first failure is now 12 min old, pruned
        limiter.RegisterFailure(Key());

        // Assert — only two failures ever coexist in the window, so no lockout
        Assert.False(limiter.Check(Key()).IsBlocked);
    }

    [Fact]
    public void RegisterSuccess_ResetsAccountCounter()
    {
        // Arrange
        var limiter = Build(Options(maxAccount: 3, maxAddress: 99), new FakeTimeProvider(Start));
        limiter.RegisterFailure(Key());
        limiter.RegisterFailure(Key());

        // Act
        limiter.RegisterSuccess(Key());
        limiter.RegisterFailure(Key()); // would have been the third → lockout without the reset

        // Assert
        Assert.False(limiter.Check(Key()).IsBlocked);
    }

    [Fact]
    public void RegisterSuccess_DoesNotResetAddressCounter()
    {
        // A success on one account must not clear a client address that is spraying guesses.
        // Arrange
        var time = new FakeTimeProvider(Start);
        var limiter = Build(Options(maxAccount: 99, maxAddress: 3), time);
        limiter.RegisterFailure(Key("a", "203.0.113.9"));
        limiter.RegisterFailure(Key("b", "203.0.113.9"));

        // Act — a success on account "a" from the same address
        limiter.RegisterSuccess(Key("a", "203.0.113.9"));
        limiter.RegisterFailure(Key("c", "203.0.113.9")); // third failure from the address

        // Assert — the address is throttled across accounts despite the success
        Assert.True(limiter.Check(Key("d", "203.0.113.9")).IsBlocked);
    }

    [Fact]
    public void AddressCap_BlocksSprayAcrossAccounts()
    {
        // Arrange — low per-address cap, high per-account cap isolates the address dimension
        var limiter = Build(Options(maxAccount: 99, maxAddress: 3), new FakeTimeProvider(Start));

        // Act — three different accounts, one failure each, same address
        limiter.RegisterFailure(Key("a", "198.51.100.7"));
        limiter.RegisterFailure(Key("b", "198.51.100.7"));
        limiter.RegisterFailure(Key("c", "198.51.100.7"));

        // Assert — a fourth, previously unseen account from that address is blocked
        Assert.True(limiter.Check(Key("d", "198.51.100.7")).IsBlocked);
        // …while the same account name from a different address is not
        Assert.False(limiter.Check(Key("d", "198.51.100.99")).IsBlocked);
    }

    [Fact]
    public void AccountDimension_WorksWithoutAddress()
    {
        // Mid-circuit the address is unknown (null); the per-account throttle must still apply.
        // Arrange
        var limiter = Build(Options(maxAccount: 3), new FakeTimeProvider(Start));

        // Act
        for (var i = 0; i < 3; i++)
            limiter.RegisterFailure(Key(account: "bob", address: null));

        // Assert
        Assert.True(limiter.Check(Key(account: "bob", address: null)).IsBlocked);
    }

    [Fact]
    public void EmptyKey_IsNeverBlocked()
    {
        // Arrange
        var limiter = Build(Options(maxAccount: 1, maxAddress: 1), new FakeTimeProvider(Start));

        // Act
        limiter.RegisterFailure(new LoginAttemptKey(null, null));
        limiter.RegisterFailure(new LoginAttemptKey(null, "   "));

        // Assert
        Assert.False(limiter.Check(new LoginAttemptKey(null, null)).IsBlocked);
    }

    [Fact]
    public void Disabled_NeverBlocks()
    {
        // Arrange
        var limiter = Build(Options(maxAccount: 1, enabled: false), new FakeTimeProvider(Start));

        // Act
        limiter.RegisterFailure(Key());
        limiter.RegisterFailure(Key());

        // Assert
        Assert.False(limiter.Check(Key()).IsBlocked);
    }
}
