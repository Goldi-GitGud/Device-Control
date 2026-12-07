using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using DeviceControl.App.Windows.Logging;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;
using DeviceControl.Core.Status;
using DeviceControl.Integration.Windows.Tray;
using Xunit;

namespace DeviceControl.Integration.Windows.Stress;

[Collection(StressCollection.Name)]
public sealed class BoundedSoakTests
{
    private const long SmallMaxFileBytes = 4096;
    private const int SmallMaxRotatedFiles = 3;

    [Fact]
    public async Task MixedHighFrequencySoak_CompletesCleanlyWithBoundedLogsHandlesAndHeap()
    {
        var tempRoot = string.Empty;
        using (var workspace = new TempStressDirectory("bounded-soak"))
        {
            tempRoot = workspace.Root;
            var configPath = workspace.PathFor("config.json");
            var rotatingLogDir = workspace.PathFor("rotating-logs");
            var factoryLogDir = workspace.PathFor("factory-logs");

            var familyTriggers = new (string Hotkey, string Action)[]
            {
                ("Ctrl+Alt+M", "mic.toggle"),
                ("Ctrl+Alt+C", "camera.toggle"),
                ("Ctrl+Alt+B", "bluetooth.toggle"),
                ("Ctrl+Alt+W", "wifi.toggle"),
                ("Ctrl+Alt+E", "ethernet.toggle"),
                ("Ctrl+Alt+P", ConfigActionCatalog.PanicAll),
            };

            File.WriteAllText(
                configPath,
                StressTestSupport.BuildConfigJson(
                    includes: ["mic", "camera", "bluetooth", "wifi", "ethernet"],
                    triggers: familyTriggers));

            var hotkeys = new FakeHotkeyProvider();
            var sink = new RecordingNotificationSink();
            using var dispatcher = new ActionDispatcher(new ActionDispatcherOptions
            {
                DefaultTimeout = TimeSpan.FromSeconds(5),
                L2Timeout = TimeSpan.FromSeconds(5),
                PanicTimeout = TimeSpan.FromSeconds(10),
                RepeatGuardWindow = TimeSpan.FromMilliseconds(20),
            });

            using var rotatingSink = new FileLogSink(
                rotatingLogDir,
                "soak.log",
                maxFileBytes: SmallMaxFileBytes,
                maxRotatedFiles: SmallMaxRotatedFiles);
            using var rotatingLogger = new StructuredLogger(rotatingSink, LogLevel.Debug);
            using var rotatingSub = dispatcher.Subscribe(new ActionLogObserver(rotatingLogger));

            using var factoryLog = LoggingFactory.Create(
                new ConfigLogging { Level = ConfigLogLevel.Info },
                factoryLogDir);
            factoryLog.WriteStartup();
            using var factorySub = dispatcher.Subscribe(new ActionLogObserver(factoryLog.Logger));

            using var host = new AppHost(
                configPath,
                hotkeys,
                dispatcher,
                sink,
                logDirectory: workspace.PathFor("host-logs"));

            var activeHandlers = 0;
            var familyStates = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
            foreach (var key in new[] { "mic", "camera", "bluetooth", "wifi", "ethernet" })
            {
                familyStates[key] = true;
            }

            host.RegisterHandlers(registry =>
            {
                foreach (var family in new[] { "mic", "camera", "bluetooth", "wifi", "ethernet" })
                {
                    var key = family;
                    registry.Register(key + ".toggle", new StressDelegateActionHandler("soak-" + key, async (_, ct) =>
                    {
                        Interlocked.Increment(ref activeHandlers);
                        try
                        {
                            await Task.Yield();
                            ct.ThrowIfCancellationRequested();
                            var nextOn = familyStates.AddOrUpdate(key, false, (_, current) => !current);
                            return ActionHandlerResult.Ok(FormatState(key, nextOn));
                        }
                        finally
                        {
                            Interlocked.Decrement(ref activeHandlers);
                        }
                    }));

                    registry.Register(key + ".off", new StressDelegateActionHandler("soak-" + key, async (_, ct) =>
                    {
                        Interlocked.Increment(ref activeHandlers);
                        try
                        {
                            await Task.Yield();
                            ct.ThrowIfCancellationRequested();
                            familyStates[key] = false;
                            return ActionHandlerResult.Ok(FormatState(key, isOn: false));
                        }
                        finally
                        {
                            Interlocked.Decrement(ref activeHandlers);
                        }
                    }));
                }
            });

            var totalCompletions = 0;
            var panicCompletions = 0;
            var lastCompletionTicks = DateTime.UtcNow.Ticks;
            dispatcher.Completed += completed =>
            {
                Interlocked.Increment(ref totalCompletions);
                if (completed.ActionId == ConfigActionCatalog.PanicAll)
                {
                    Interlocked.Increment(ref panicCompletions);
                }

                Volatile.Write(ref lastCompletionTicks, DateTime.UtcNow.Ticks);
            };

            Assert.True(host.Start().Success);

            // Short warmup before measuring baseline handles & managed heap.
            var parsedCombos = familyTriggers
                .Select(t => (Combo: HotkeyParser.Parse(t.Hotkey), t.Action))
                .ToArray();
            foreach (var item in parsedCombos)
            {
                hotkeys.Raise(item.Combo, item.Action);
            }

            Assert.True(host.Reload().Success);
            _ = host.StatusTracker.GetSnapshot();

            await StressTestSupport.WaitUntilAsync(
                () => Volatile.Read(ref activeHandlers) == 0 && Volatile.Read(ref totalCompletions) >= parsedCombos.Length,
                "soak warmup completion");

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            using var process = Process.GetCurrentProcess();
            process.Refresh();
            var baselineHandles = process.HandleCount;
            var baselineMemory = GC.GetTotalMemory(forceFullCollection: true);

            // Reset counters for the timed soak window.
            Volatile.Write(ref totalCompletions, 0);
            Volatile.Write(ref panicCompletions, 0);

            var soakExceptions = new ConcurrentQueue<Exception>();
            var reloadCount = 0;
            var snapshotReads = 0;
            using var soakCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));

            var toggleCombos = parsedCombos.Where(c => c.Action != ConfigActionCatalog.PanicAll).ToArray();
            var panicEntry = parsedCombos.Single(c => c.Action == ConfigActionCatalog.PanicAll);

            var workers = new List<Task>
            {
                RunSoakWorkerAsync(soakExceptions, async () =>
                {
                    var index = 0;
                    while (!soakCts.IsCancellationRequested)
                    {
                        var item = toggleCombos[index++ % toggleCombos.Length];
                        hotkeys.Raise(item.Combo, item.Action);
                        await Task.Delay(3, soakCts.Token).ConfigureAwait(false);
                    }
                }),
                RunSoakWorkerAsync(soakExceptions, async () =>
                {
                    var index = 2;
                    while (!soakCts.IsCancellationRequested)
                    {
                        var item = toggleCombos[index++ % toggleCombos.Length];
                        hotkeys.Raise(item.Combo, item.Action);
                        await Task.Delay(4, soakCts.Token).ConfigureAwait(false);
                    }
                }),
                RunSoakWorkerAsync(soakExceptions, async () =>
                {
                    while (!soakCts.IsCancellationRequested)
                    {
                        hotkeys.Raise(panicEntry.Combo, panicEntry.Action);
                        await Task.Delay(50, soakCts.Token).ConfigureAwait(false);
                    }
                }),
                RunSoakWorkerAsync(soakExceptions, async () =>
                {
                    while (!soakCts.IsCancellationRequested)
                    {
                        var reload = host.Reload();
                        Assert.True(reload.Success);
                        Interlocked.Increment(ref reloadCount);
                        await Task.Delay(45, soakCts.Token).ConfigureAwait(false);
                    }
                }),
                RunSoakWorkerAsync(soakExceptions, async () =>
                {
                    while (!soakCts.IsCancellationRequested)
                    {
                        var reload = host.Reload();
                        Assert.True(reload.Success);
                        Interlocked.Increment(ref reloadCount);
                        await Task.Delay(55, soakCts.Token).ConfigureAwait(false);
                    }
                }),
                RunSoakWorkerAsync(soakExceptions, async () =>
                {
                    while (!soakCts.IsCancellationRequested)
                    {
                        var statusSnapshot = host.StatusTracker.GetSnapshot();
                        Assert.Equal(5, statusSnapshot.Families.Count);
                        var traySnapshot = host.Snapshot();
                        Assert.False(string.IsNullOrWhiteSpace(traySnapshot.DeviceStatusSummary));
                        Interlocked.Increment(ref snapshotReads);
                        await Task.Delay(5, soakCts.Token).ConfigureAwait(false);
                    }
                }),
            };

            await Task.WhenAll(workers).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(soakExceptions);

            // Allow in-flight handlers to finish and observe a brief idle gap before Shutdown().
            await StressTestSupport.WaitUntilAsync(
                () => Volatile.Read(ref activeHandlers) == 0
                      && (DateTime.UtcNow - new DateTime(Volatile.Read(ref lastCompletionTicks), DateTimeKind.Utc))
                          >= TimeSpan.FromMilliseconds(150),
                "post-soak idle settle",
                TimeSpan.FromSeconds(5));

            var shutdownWatch = Stopwatch.StartNew();
            host.Shutdown();
            shutdownWatch.Stop();

            Assert.True(
                shutdownWatch.Elapsed < TimeSpan.FromSeconds(5),
                $"AppHost.Shutdown() took {shutdownWatch.Elapsed.TotalMilliseconds:F1} ms.");

            rotatingSub.Dispose();
            rotatingLogger.Dispose();
            rotatingSink.Dispose();

            factorySub.Dispose();
            factoryLog.Shutdown();

            Assert.True(Volatile.Read(ref totalCompletions) >= 50, $"Expected >= 50 completions, saw {totalCompletions}.");
            Assert.True(Volatile.Read(ref panicCompletions) >= 5, $"Expected >= 5 panic completions, saw {panicCompletions}.");
            Assert.True(Volatile.Read(ref reloadCount) >= 5, $"Expected >= 5 reloads, saw {reloadCount}.");
            Assert.True(Volatile.Read(ref snapshotReads) >= 50, $"Expected >= 50 snapshot reads, saw {snapshotReads}.");

            AssertBoundedValidJsonlLogs(
                rotatingLogDir,
                "soak.log*",
                maxFiles: SmallMaxRotatedFiles + 1,
                maxFileBytes: SmallMaxFileBytes);
            AssertBoundedValidJsonlLogs(
                factoryLogDir,
                "app-*.log*",
                maxFiles: FileLogSink.DefaultMaxRotatedFiles + 1,
                maxFileBytes: FileLogSink.DefaultMaxFileBytes);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            process.Refresh();
            var handleDelta = process.HandleCount - baselineHandles;
            var memoryDelta = GC.GetTotalMemory(forceFullCollection: true) - baselineMemory;

            Assert.True(
                handleDelta < 100,
                $"Handle count delta {handleDelta} exceeded limit (baseline={baselineHandles}, post={process.HandleCount}).");
            Assert.True(
                memoryDelta < 32L * 1024 * 1024,
                $"Managed heap delta {memoryDelta / (1024.0 * 1024.0):F2} MB exceeded 32 MB limit.");
        }

        Assert.False(Directory.Exists(tempRoot), $"Temp directory '{tempRoot}' was not cleaned up.");
    }

    private static async Task RunSoakWorkerAsync(
        ConcurrentQueue<Exception> exceptions,
        Func<Task> body)
    {
        try
        {
            await body().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected when soakCts expires.
        }
        catch (Exception ex)
        {
            exceptions.Enqueue(ex);
        }
    }

    private static string FormatState(string family, bool isOn) =>
        family switch
        {
            "mic" => isOn ? "unmuted" : "muted",
            "bluetooth" => isOn ? "on" : "off",
            _ => isOn ? "1 enabled" : "1 disabled",
        };

    private static void AssertBoundedValidJsonlLogs(
        string directory,
        string searchPattern,
        int maxFiles,
        long maxFileBytes)
    {
        var files = new DirectoryInfo(directory)
            .GetFiles(searchPattern, SearchOption.TopDirectoryOnly);

        Assert.NotEmpty(files);
        Assert.InRange(files.Length, 1, maxFiles);

        long totalBytes = 0;
        var totalLines = 0;

        foreach (var file in files)
        {
            Assert.True(
                file.Length <= maxFileBytes,
                $"Log file '{file.Name}' length {file.Length} exceeded maxFileBytes {maxFileBytes}.");
            totalBytes += file.Length;

            foreach (var line in File.ReadLines(file.FullName))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                totalLines++;
                using var doc = JsonDocument.Parse(line);
                Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
                Assert.True(doc.RootElement.TryGetProperty("timestamp", out _));
                Assert.True(doc.RootElement.TryGetProperty("level", out _));
                Assert.True(doc.RootElement.TryGetProperty("event", out var eventProp));
                if (string.Equals(eventProp.GetString(), ActionLogObserver.EventName, StringComparison.Ordinal))
                {
                    Assert.True(doc.RootElement.TryGetProperty("actionId", out _));
                    Assert.True(doc.RootElement.TryGetProperty("result", out _));
                }
            }
        }

        Assert.True(totalLines > 0, $"No JSONL lines written in '{directory}'.");
        Assert.True(
            totalBytes <= maxFiles * maxFileBytes,
            $"Total log bytes {totalBytes} exceeded bound {maxFiles * maxFileBytes}.");
    }
}
