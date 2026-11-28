using DeviceControl.Core.Ipc;
using DeviceControl.Integration.Windows.State;
using DeviceControl.Service.Windows.Actions;
using DeviceControl.Service.Windows.Hosting;
using DeviceControl.Service.Windows.Logging;
using DeviceControl.Service.Windows.Recovery;
using DeviceControl.Service.Windows.State;
using Xunit;

namespace DeviceControl.Integration.Windows.Recovery;

/// <summary>
/// The worker the catalog discovers: it publishes one coordinator, counts what is on disk, and
/// stops without restoring, because a service stop is a reboot or an update, not an app exit.
/// </summary>
public sealed class RecoveryWorkerTests
{
    private static ServiceWorkerContext Context(ServicePaths paths, RecordingLogger logger) =>
        new()
        {
            Logger = logger,
            Paths = paths,
            StoppingToken = CancellationToken.None,
            Mode = ServiceMode.Interactive,
        };

    [Fact]
    public async Task Start_PublishesTheCoordinatorAndStop_ReleasesIt()
    {
        using var directory = new StateTestDirectory();
        var logger = new RecordingLogger();
        var worker = new RecoveryWorker();

        await worker.StartAsync(
            Context(new ServicePaths(directory.Root), logger),
            CancellationToken.None);

        var coordinator = RecoveryServices.Current;
        Assert.NotNull(coordinator);
        Assert.True(coordinator!.Snapshot().StateUsable);

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StopAsync(budget.Token);

        Assert.Null(RecoveryServices.Current);
    }

    [Fact]
    public async Task Start_PublishesTheActionExecutorAndStop_ReleasesIt()
    {
        using var directory = new StateTestDirectory();
        var logger = new RecordingLogger();
        var worker = new RecoveryWorker();

        await worker.StartAsync(
            Context(new ServicePaths(directory.Root), logger),
            CancellationToken.None);

        var executor = ActionServices.Current;
        Assert.NotNull(executor);
        Assert.True(executor!.CanExecute("camera.off"));

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StopAsync(budget.Token);

        Assert.Null(ActionServices.Current);
    }

    [Fact]
    public async Task Start_CountsTheChangesAlreadyOnDisk()
    {
        using var directory = new StateTestDirectory();
        var logger = new RecordingLogger();
        var paths = new ServicePaths(directory.Root);
        paths.EnsureDirectories();

        var store = new StateStore(paths.StateFilePath, logger);
        await store.SaveAsync(StateTestDirectory.Document(
            new StateMechanismEntry
            {
                Mechanism = StateVocabulary.Mic,
                PriorState = StateVocabulary.Unmuted,
                ActionId = "mic.off",
            }));

        var worker = new RecoveryWorker();
        await worker.StartAsync(Context(paths, logger), CancellationToken.None);

        var snapshot = RecoveryServices.Current!.Snapshot();
        Assert.True(snapshot.RestorePending);
        Assert.Equal(1, snapshot.PendingCount);

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StopAsync(budget.Token);
    }

    [Fact]
    public async Task Stop_LeavesTheStateForTheNextBoot()
    {
        using var directory = new StateTestDirectory();
        var logger = new RecordingLogger();
        var paths = new ServicePaths(directory.Root);
        var worker = new RecoveryWorker();

        await worker.StartAsync(Context(paths, logger), CancellationToken.None);
        var coordinator = RecoveryServices.Current!;

        var changed = await coordinator.RecordAsync(
            new IpcRecordPayload
            {
                ActionId = "mic.off",
                Mechanism = StateVocabulary.Mic,
                PriorState = StateVocabulary.Unmuted,
                RestoreRequired = true,
            },
            "test",
            CancellationToken.None);
        Assert.True(changed.Succeeded);

        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StopAsync(budget.Token);

        var load = await new StateStore(paths.StateFilePath, logger).LoadAsync();
        Assert.Equal(StateLoadStatus.Loaded, load.Status);
        Assert.Single(load.Document.Mechanisms);
    }
}
