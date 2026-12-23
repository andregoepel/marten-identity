using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AndreGoepel.Marten.Identity.Tests;

public class InitializationTests
{
    [Fact]
    public void AddMartenIdentity_RequiresUniqueEmail_ByDefault()
    {
        // MID-6: a unique email is required by default so the validator surfaces a conflict
        // before the unique index on NormalizedEmail would reject the write.
        // Arrange
        var services = BuildServices();

        // Act
        services.AddMartenIdentity();
        var options = Resolve(services);

        // Assert
        Assert.True(options.User.RequireUniqueEmail);
    }

    [Fact]
    public void AddMartenIdentity_HostCanOverrideRequireUniqueEmail()
    {
        // The secure default is set before the host callback, so an integrator can still opt out.
        // Arrange
        var services = BuildServices();

        // Act
        services.AddMartenIdentity(options => options.User.RequireUniqueEmail = false);
        var options = Resolve(services);

        // Assert
        Assert.False(options.User.RequireUniqueEmail);
    }

    private static ServiceCollection BuildServices()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        return services;
    }

    private static IdentityOptions Resolve(IServiceCollection services)
    {
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<IdentityOptions>>().Value;
    }
}
