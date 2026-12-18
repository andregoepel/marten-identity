using AndreGoepel.Marten.Identity.Blazor.Components.Administration.Dialogs;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using AndreGoepel.Marten.Identity.Roles;
using Bunit;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Administration;

public sealed class NewRoleTests : BunitContext
{
    private readonly RoleManager<Role> _roleManager = Substitute.For<RoleManager<Role>>(
        Substitute.For<IRoleStore<Role>>(),
        Array.Empty<IRoleValidator<Role>>(),
        null!,
        null!,
        null!
    );

    #region Helpers

    private (IRenderedComponent<NewRole> Cut, DialogService Dialog) Render()
    {
        this.UseSignedInUser(null);
        var dialog = this.UseDialogs();
        Services.AddSingleton(_roleManager);
        return (Render<NewRole>(), dialog);
    }

    private static async Task SaveAsync(IRenderedComponent<NewRole> cut, string name)
    {
        await cut.Find("input[name=Rolename]").ChangeAsync(name);
        await cut.Find("button.rz-primary").ClickAsync(new());
    }

    #endregion

    [Fact]
    public async Task Save_Succeeds_ClosesDialogWithTrue()
    {
        // Arrange
        var (cut, dialog) = Render();
        _roleManager.CreateAsync(Arg.Any<Role>()).Returns(IdentityResult.Success);

        // Act
        await SaveAsync(cut, "Editor");

        // Assert
        await _roleManager.Received(1).CreateAsync(Arg.Is<Role>(r => r.Name == "Editor"));
        dialog.Received(1).Close(true);
    }

    [Fact]
    public async Task Save_Fails_ShowsAlertAndKeepsDialogOpen()
    {
        // Arrange
        var (cut, dialog) = Render();
        _roleManager
            .CreateAsync(Arg.Any<Role>())
            .Returns(IdentityResult.Failed(new IdentityError { Description = "duplicate" }));

        // Act
        await SaveAsync(cut, "Editor");

        // Assert
        await dialog
            .Received(1)
            .Alert(
                Arg.Is<string>(s => s.Contains("duplicate")),
                Arg.Any<string>(),
                Arg.Any<AlertOptions>()
            );
        dialog.DidNotReceive().Close(Arg.Any<object>());
    }

    [Fact]
    public async Task Close_ClosesDialogWithFalse()
    {
        // Arrange
        var (cut, dialog) = Render();

        // Act
        await cut.Find("button.rz-light").ClickAsync(new());

        // Assert
        dialog.Received(1).Close(false);
    }
}
