using System.Text.Encodings.Web;
using AndreGoepel.Design.Blazor;
using AndreGoepel.Marten.Identity.Users;
using Bunit;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;

/// <summary>
/// Registers the services shared by the signed-in account pages: a substituted
/// <see cref="UserManager{TUser}"/> resolving <paramref name="user"/> from the cascading
/// authentication state, loose JS interop, Radzen notifications and null loggers.
/// </summary>
internal static class ManagePageHarness
{
    public static UserManager<User> UseSignedInUser(this BunitContext context, User? user)
    {
        context.UseLooseJSInterop();
        var userManager = AuthenticatedUserContext.BuildUserManager();
        var (auth, principal) = AuthenticatedUserContext.BuildAuthState(
            user ?? new User { Email = "ghost@example.com" }
        );
        userManager.GetUserAsync(principal).Returns(user);

        context.Services.AddAuthenticationState(auth);
        context.Services.AddSingleton(userManager);
        context.Services.AddSingleton(new NotificationService());
        context.Services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        context.Services.AddSingleton(UrlEncoder.Default);
        context.Services.TryAddIdentityFeatureProvider();
        return userManager;
    }

    public static SignInManager<User> UseSignInManager(
        this BunitContext context,
        UserManager<User> userManager
    )
    {
        var signInManager = Substitute.For<SignInManager<User>>(
            userManager,
            Substitute.For<IHttpContextAccessor>(),
            Substitute.For<IUserClaimsPrincipalFactory<User>>(),
            Options.Create(new IdentityOptions()),
            Substitute.For<ILogger<SignInManager<User>>>(),
            Substitute.For<IAuthenticationSchemeProvider>(),
            Substitute.For<IUserConfirmation<User>>()
        );
        context.Services.AddSingleton(signInManager);
        context.Services.AddSingleton(Options.Create(new IdentityOptions()));
        return signInManager;
    }

    /// <summary>
    /// Registers a <see cref="DialogService"/> whose confirm and alert dialogs answer
    /// immediately, plus the <see cref="ConfirmService"/> built on it.
    /// </summary>
    public static DialogService UseDialogs(this BunitContext context, bool? confirmAnswer = true)
    {
        var dialog = Substitute.For<DialogService>(
            new Bunit.TestDoubles.BunitNavigationManager(context),
            context.JSInterop.JSRuntime
        );
        dialog
            .Confirm(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ConfirmOptions>())
            .Returns(Task.FromResult(confirmAnswer));
        dialog
            .Alert(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<AlertOptions>())
            .Returns(Task.FromResult<bool?>(true));
        context.Services.AddSingleton(dialog);
        context.Services.AddSingleton(new ConfirmService(dialog));
        return dialog;
    }

    public static NotificationService Notifications(this BunitContext context) =>
        context.Services.GetRequiredService<NotificationService>();

    public static string CurrentUri(this BunitContext context) =>
        context.Services.GetRequiredService<NavigationManager>().Uri;
}
