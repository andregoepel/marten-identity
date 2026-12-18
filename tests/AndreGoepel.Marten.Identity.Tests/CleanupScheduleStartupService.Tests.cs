using Marten;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Quartz;

namespace AndreGoepel.Marten.Identity.Tests;

public sealed class CleanupScheduleStartupServiceTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly CancellationTokenSource _started = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly IQuerySession _session = Substitute.For<IQuerySession>();
    private readonly IScheduler _scheduler = Substitute.For<IScheduler>();
    private readonly RecordingLogger _logger = new();
    private readonly CleanupScheduleStartupService _service;

    public CleanupScheduleStartupServiceTests()
    {
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStarted.Returns(_started.Token);
        lifetime.ApplicationStopping.Returns(_stopping.Token);

        var store = Substitute.For<IDocumentStore>();
        store.QuerySession().Returns(_session);

        var schedulerFactory = Substitute.For<ISchedulerFactory>();
        schedulerFactory.GetScheduler(Arg.Any<CancellationToken>()).Returns(_scheduler);

        _service = new CleanupScheduleStartupService(schedulerFactory, store, lifetime, _logger);
    }

    public void Dispose()
    {
        _started.Dispose();
        _stopping.Dispose();
    }

    #region Helpers

    private void StoredSettings(CleanupSettings? settings) =>
        _session
            .LoadAsync<CleanupSettings>(CleanupSettings.DocumentId, Arg.Any<CancellationToken>())
            .Returns(settings);

    private async Task StartApplicationAsync(Task completion)
    {
        await _service.StartAsync(CancellationToken.None);
        await _started.CancelAsync();
        await completion.WaitAsync(Timeout);
    }

    private sealed class RecordingLogger : ILogger<CleanupScheduleStartupService>
    {
        private readonly TaskCompletionSource _errorLogged = new();

        public Task ErrorLogged => _errorLogged.Task;

        public Exception? LoggedException { get; private set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            if (logLevel != LogLevel.Error)
                return;
            LoggedException = exception;
            _errorLogged.TrySetResult();
        }
    }

    #endregion

    [Fact]
    public async Task ApplicationStarted_StoredSchedule_ReschedulesCleanupJob()
    {
        // Arrange
        StoredSettings(new CleanupSettings { CronSchedule = "0 0 4 * * ?" });
        var rescheduled = new TaskCompletionSource();
        _scheduler
            .RescheduleJob(Arg.Any<TriggerKey>(), Arg.Any<ITrigger>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                rescheduled.SetResult();
                return DateTimeOffset.UtcNow.AddHours(1);
            });

        // Act
        await StartApplicationAsync(rescheduled.Task);

        // Assert
        await _scheduler
            .Received(1)
            .RescheduleJob(
                Arg.Is<TriggerKey>(k => k.Name == "DeletedUserCleanupTrigger"),
                Arg.Is<ITrigger>(t => ((ICronTrigger)t).CronExpressionString == "0 0 4 * * ?"),
                Arg.Any<CancellationToken>()
            );
    }

    [Fact]
    public async Task ApplicationStarted_NothingStored_KeepsDefaultSchedule()
    {
        // Arrange
        var loaded = new TaskCompletionSource();
        _session
            .LoadAsync<CleanupSettings>(CleanupSettings.DocumentId, Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                loaded.SetResult();
                return Task.FromResult<CleanupSettings?>(null);
            });

        // Act
        await StartApplicationAsync(loaded.Task);

        // Assert
        await _scheduler
            .DidNotReceive()
            .RescheduleJob(
                Arg.Any<TriggerKey>(),
                Arg.Any<ITrigger>(),
                Arg.Any<CancellationToken>()
            );
    }

    [Fact]
    public async Task ApplicationStarted_LoadFails_LogsErrorInsteadOfThrowing()
    {
        // Arrange
        _session
            .LoadAsync<CleanupSettings>(CleanupSettings.DocumentId, Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("db down"));

        // Act
        await StartApplicationAsync(_logger.ErrorLogged);

        // Assert
        Assert.IsType<InvalidOperationException>(_logger.LoggedException);
    }

    [Fact]
    public async Task StopAsync_Always_Completes()
    {
        // Act
        var stop = _service.StopAsync(CancellationToken.None);
        await stop;

        // Assert
        Assert.True(stop.IsCompletedSuccessfully);
    }
}
