using AndreGoepel.Marten.Identity.Security;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;

/// <summary>
/// Registers the login attempt limiter dependencies for a component test. By default the limiter
/// is a non-throttling NSubstitute (<see cref="ILoginAttemptLimiter.Check"/> returns the default,
/// not-blocked result) and the client address is <see langword="null"/>, mirroring an interactive
/// circuit. A throttle test configures the returned substitute to block.
/// </summary>
internal static class LoginThrottleTestSupport
{
    public static ILoginAttemptLimiter AddLoginThrottling(
        this IServiceCollection services,
        string? clientAddress = null
    )
    {
        var limiter = Substitute.For<ILoginAttemptLimiter>();
        var addressAccessor = Substitute.For<IClientAddressAccessor>();
        addressAccessor.GetClientAddress().Returns(clientAddress);

        services.AddSingleton(limiter);
        services.AddSingleton(addressAccessor);
        return limiter;
    }

    /// <summary>Configures a substitute limiter to report every attempt as throttled.</summary>
    public static void Block(this ILoginAttemptLimiter limiter) =>
        limiter
            .Check(Arg.Any<LoginAttemptKey>())
            .Returns(new LoginAttemptResult(true, TimeSpan.FromMinutes(5)));
}
