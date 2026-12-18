using System.Reflection;
using System.Security.Claims;
using AndreGoepel.Marten.Identity.Blazor.Components.Account;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account;

public sealed class IdentityRevalidatingAuthenticationStateProviderTests
{
    private readonly User _user = new() { Email = "alice@example.com" };
    private readonly UserManager<User> _userManager = AuthenticatedUserContext.BuildUserManager();

    #region Helpers

    private async Task<bool> ValidateAsync(string? principalStamp)
    {
        var services = new ServiceCollection().AddSingleton(_userManager).BuildServiceProvider();
        await using var _ = services;
        var options = new IdentityOptions();
        var provider = new IdentityRevalidatingAuthenticationStateProvider(
            NullLoggerFactory.Instance,
            services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(options)
        );

        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, _user.Id) };
        if (principalStamp is not null)
            claims.Add(new Claim(options.ClaimsIdentity.SecurityStampClaimType, principalStamp));
        var state = new AuthenticationState(
            new ClaimsPrincipal(new ClaimsIdentity(claims, "test"))
        );

        // The revalidation hook is protected; the base class only calls it on a 30-minute timer.
        var validate = typeof(IdentityRevalidatingAuthenticationStateProvider).GetMethod(
            "ValidateAuthenticationStateAsync",
            BindingFlags.Instance | BindingFlags.NonPublic
        )!;
        return await (Task<bool>)validate.Invoke(provider, [state, CancellationToken.None])!;
    }

    #endregion

    [Fact]
    public async Task Validate_UserGone_ReturnsFalse()
    {
        // Act
        var valid = await ValidateAsync("stamp");

        // Assert
        Assert.False(valid);
    }

    [Fact]
    public async Task Validate_StoreWithoutSecurityStamps_ReturnsTrue()
    {
        // Arrange
        _userManager.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(_user);
        _userManager.SupportsUserSecurityStamp.Returns(false);

        // Act
        var valid = await ValidateAsync(principalStamp: null);

        // Assert
        Assert.True(valid);
    }

    [Theory]
    [InlineData("current", true)]
    [InlineData("rotated", false)]
    public async Task Validate_SecurityStamp_MatchesCurrentStamp(
        string principalStamp,
        bool expected
    )
    {
        // Arrange
        _userManager.GetUserAsync(Arg.Any<ClaimsPrincipal>()).Returns(_user);
        _userManager.SupportsUserSecurityStamp.Returns(true);
        _userManager.GetSecurityStampAsync(_user).Returns("current");

        // Act
        var valid = await ValidateAsync(principalStamp);

        // Assert
        Assert.Equal(expected, valid);
    }
}
