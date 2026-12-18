using AndreGoepel.Marten.Configuration;
using AndreGoepel.Marten.Identity.Blazor.Components.Administration.Pages;
using AndreGoepel.Marten.Identity.Blazor.Tests.TestSupport;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Quartz;
using Radzen;

namespace AndreGoepel.Marten.Identity.Blazor.Tests.Administration;

public sealed class UserCleanupTests : BunitContext
{
    private readonly ISettingsStore _settingsStore = Substitute.For<ISettingsStore>();
    private readonly IScheduler _scheduler = Substitute.For<IScheduler>();

    #region Helpers

    private IRenderedComponent<UserCleanup> Render(CleanupSettings? stored)
    {
        this.UseSignedInUser(null);
        _settingsStore.LoadAsync<CleanupSettings>(Arg.Any<CancellationToken>()).Returns(stored);
        var schedulerFactory = Substitute.For<ISchedulerFactory>();
        schedulerFactory.GetScheduler(Arg.Any<CancellationToken>()).Returns(_scheduler);
        Services.AddSingleton(
            new CleanupSettingsService(
                _settingsStore,
                Options.Create(new DeletedUserCleanupOptions { RetentionDays = 45 }),
                schedulerFactory
            )
        );
        return Render<UserCleanup>();
    }

    private void NextFireAt(DateTimeOffset when)
    {
        var trigger = Substitute.For<ITrigger>();
        trigger.NextFireTimeUtc.Returns(when);
        _scheduler.GetTrigger(Arg.Any<TriggerKey>(), Arg.Any<CancellationToken>()).Returns(trigger);
    }

    #endregion

    [Fact]
    public void OnInit_NothingStored_ShowsConfiguredDefaults()
    {
        // Arrange / Act
        var cut = Render(stored: null);

        // Assert
        Assert.Equal("45", cut.Find("input[name=RetentionDays]").GetAttribute("value"));
    }

    [Fact]
    public void OnInit_ScheduledTrigger_ShowsNextRun()
    {
        // Arrange
        NextFireAt(new DateTimeOffset(2027, 1, 2, 3, 4, 0, TimeSpan.Zero));

        // Act
        var cut = Render(new CleanupSettings { RetentionDays = 10 });

        // Assert
        Assert.Contains("2027", cut.Markup);
        Assert.Contains("UTC", cut.Markup);
    }

    [Fact]
    public async Task Save_ValidSettings_StoresAndReschedules()
    {
        // Arrange
        var cut = Render(new CleanupSettings { RetentionDays = 10, CronSchedule = "0 0 1 * * ?" });

        // Act
        await cut.Find("form").SubmitAsync();

        // Assert
        await _settingsStore
            .Received(1)
            .SaveAsync(
                Arg.Is<CleanupSettings>(s =>
                    s.RetentionDays == 10 && s.CronSchedule == "0 0 1 * * ?"
                ),
                Arg.Any<CancellationToken>()
            );
        await _scheduler
            .Received(1)
            .RescheduleJob(
                Arg.Any<TriggerKey>(),
                Arg.Any<ITrigger>(),
                Arg.Any<CancellationToken>()
            );
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Success
        );
    }

    [Fact]
    public async Task Save_InvalidCron_ShowsValidationError()
    {
        // Arrange
        var cut = Render(new CleanupSettings { RetentionDays = 10, CronSchedule = "not a cron" });

        // Act
        await cut.Find("form").SubmitAsync();

        // Assert
        Assert.Contains(this.Notifications().Messages, m =>
            m.Severity == NotificationSeverity.Error
        );
        await _settingsStore
            .DidNotReceive()
            .SaveAsync(Arg.Any<CleanupSettings>(), Arg.Any<CancellationToken>());
    }
}
