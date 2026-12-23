using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace AndreGoepel.Marten.Identity.Security;

/// <summary>
/// Default in-memory <see cref="ILoginAttemptLimiter"/>. Keeps a rolling window of failure
/// timestamps per account and per client address; once a dimension reaches its threshold it is
/// locked for a backoff period, after which it starts fresh. State is per-process and bounded by a
/// periodic sweep of expired entries.
/// </summary>
internal sealed class InMemoryLoginAttemptLimiter : ILoginAttemptLimiter
{
    private const string AccountPrefix = "a:";
    private const string AddressPrefix = "i:";

    private readonly LoginAttemptLimiterOptions _options;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, Window> _windows = new(StringComparer.Ordinal);
    private readonly TimeSpan _sweepInterval;
    private long _nextSweepTicks;

    public InMemoryLoginAttemptLimiter(
        IOptions<LoginAttemptLimiterOptions> options,
        TimeProvider time
    )
    {
        _options = options.Value;
        _time = time;
        _sweepInterval =
            _options.AccountWindow > _options.AddressWindow
                ? _options.AccountWindow
                : _options.AddressWindow;
    }

    public LoginAttemptResult Check(LoginAttemptKey key)
    {
        if (!_options.Enabled)
            return LoginAttemptResult.Allowed;

        var now = _time.GetUtcNow();
        var retryAfter = TimeSpan.Zero;
        var blocked = false;

        foreach (var dimension in Dimensions(key))
        {
            if (
                _windows.TryGetValue(dimension.Id, out var window)
                && window.IsBlocked(now, out var dimensionRetry)
            )
            {
                blocked = true;
                if (dimensionRetry > retryAfter)
                    retryAfter = dimensionRetry;
            }
        }

        return blocked ? new LoginAttemptResult(true, retryAfter) : LoginAttemptResult.Allowed;
    }

    public void RegisterFailure(LoginAttemptKey key)
    {
        if (!_options.Enabled)
            return;

        var now = _time.GetUtcNow();
        foreach (var dimension in Dimensions(key))
        {
            var window = _windows.GetOrAdd(dimension.Id, static _ => new Window());
            window.RecordFailure(now, dimension.Window, dimension.MaxFailures, dimension.Lockout);
        }

        SweepIfDue(now);
    }

    public void RegisterSuccess(LoginAttemptKey key)
    {
        if (!_options.Enabled)
            return;

        // Only the account counter is cleared: a legitimate sign-in should not reset a client
        // address that is spraying guesses across many accounts.
        if (
            !string.IsNullOrWhiteSpace(key.AccountIdentifier)
            && _windows.TryGetValue(AccountPrefix + key.AccountIdentifier, out var window)
        )
        {
            window.Reset();
        }
    }

    private IEnumerable<Dimension> Dimensions(LoginAttemptKey key)
    {
        if (!string.IsNullOrWhiteSpace(key.AccountIdentifier))
            yield return new Dimension(
                AccountPrefix + key.AccountIdentifier,
                _options.MaxAccountFailures,
                _options.AccountWindow,
                _options.AccountLockout
            );

        if (!string.IsNullOrWhiteSpace(key.ClientAddress))
            yield return new Dimension(
                AddressPrefix + key.ClientAddress,
                _options.MaxAddressFailures,
                _options.AddressWindow,
                _options.AddressLockout
            );
    }

    private void SweepIfDue(DateTimeOffset now)
    {
        var next = Interlocked.Read(ref _nextSweepTicks);
        if (now.UtcTicks < next)
            return;

        var proposed = now.Add(_sweepInterval).UtcTicks;
        if (Interlocked.CompareExchange(ref _nextSweepTicks, proposed, next) != next)
            return;

        foreach (var (id, window) in _windows)
        {
            var dimensionWindow = id.StartsWith(AddressPrefix, StringComparison.Ordinal)
                ? _options.AddressWindow
                : _options.AccountWindow;
            if (window.IsExpired(now, dimensionWindow))
                _windows.TryRemove(new KeyValuePair<string, Window>(id, window));
        }
    }

    private readonly record struct Dimension(
        string Id,
        int MaxFailures,
        TimeSpan Window,
        TimeSpan Lockout
    );

    /// <summary>A single counter: recent failure timestamps plus an optional lockout deadline.</summary>
    private sealed class Window
    {
        private readonly List<DateTimeOffset> _failures = [];
        private DateTimeOffset _lockedUntil = DateTimeOffset.MinValue;

        public bool IsBlocked(DateTimeOffset now, out TimeSpan retryAfter)
        {
            lock (_failures)
            {
                if (_lockedUntil > now)
                {
                    retryAfter = _lockedUntil - now;
                    return true;
                }

                retryAfter = TimeSpan.Zero;
                return false;
            }
        }

        public void RecordFailure(
            DateTimeOffset now,
            TimeSpan window,
            int maxFailures,
            TimeSpan lockout
        )
        {
            lock (_failures)
            {
                Prune(now - window);
                _failures.Add(now);
                if (_failures.Count >= maxFailures)
                {
                    _lockedUntil = now + lockout;
                    _failures.Clear();
                }
            }
        }

        public void Reset()
        {
            lock (_failures)
            {
                _failures.Clear();
                _lockedUntil = DateTimeOffset.MinValue;
            }
        }

        public bool IsExpired(DateTimeOffset now, TimeSpan window)
        {
            lock (_failures)
            {
                if (_lockedUntil > now)
                    return false;
                Prune(now - window);
                return _failures.Count == 0;
            }
        }

        private void Prune(DateTimeOffset cutoff) =>
            _failures.RemoveAll(timestamp => timestamp < cutoff);
    }
}
