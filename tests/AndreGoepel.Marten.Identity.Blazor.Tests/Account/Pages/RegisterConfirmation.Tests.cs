using AndreGoepel.Marten.Identity.Blazor.Components.Account.Pages;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Account.Pages;

public class RegisterConfirmationTests : BunitContext
{
    #region Helpers

    private static UserManager<User> BuildUserManager()
    {
        var store = Substitute.For<IUserStore<User>>();
        return Substitute.For<UserManager<User>>(
            store,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!
        );
    }

    private IRenderedComponent<RegisterConfirmation> Render(
        UserManager<User> userManager,
        string? email = null
    )
    {
        this.UseLooseJSInterop();
        Services.AddSingleton(userManager);
        Services.AddIdentityFeatureProvider();

        var nav = Services.GetRequiredService<NavigationManager>();
        var url =
            "/Account/RegisterConfirmation"
            + (email is not null ? $"?Email={Uri.EscapeDataString(email)}" : "");
        nav.NavigateTo(url);

        return Render<RegisterConfirmation>();
    }

    #endregion

    #region Missing email

    [Fact]
    public void RegisterConfirmation_MissingEmail_RedirectsToRoot()
    {
        // Arrange / Act
        Render(BuildUserManager(), email: null);

        // Assert
        var nav = Services.GetRequiredService<NavigationManager>();
        Assert.Equal("http://localhost/", nav.Uri);
    }

    #endregion

    #region Uniform response (no account enumeration, MIB-8)

    [Theory]
    [InlineData("alice@example.com")]
    [InlineData("unknown@example.com")]
    public void RegisterConfirmation_WithAnyEmail_ShowsGenericConfirmationMessage(string email)
    {
        // Arrange / Act
        var cut = Render(BuildUserManager(), email: email);

        // Assert
        // The page says the same thing whether or not the address is registered.
        Assert.Contains("check your email", cut.Markup, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RegisterConfirmation_WithEmail_DoesNotLookUpTheAccount()
    {
        // Arrange
        var userManager = BuildUserManager();

        // Act
        Render(userManager, email: "unknown@example.com");

        // Assert
        // Looking the address up and reacting to the result is precisely what would let
        // a caller tell a registered address from an unregistered one.
        await userManager.DidNotReceive().FindByEmailAsync(Arg.Any<string>());
    }

    #endregion
}
