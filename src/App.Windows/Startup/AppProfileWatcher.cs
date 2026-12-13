using System.Diagnostics;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Startup;

internal sealed class AppProfileWatcher : IDisposable
{
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(2);

    private readonly Func<string, CancellationToken, Task<ActionResult>> runActionAsync;
    private readonly Func<IReadOnlySet<string>> readRunningProcesses;
    private readonly TimeSpan pollInterval;
    private readonly object gate = new();
    private readonly SemaphoreSlim pollLock = new(1, 1);
    private readonly Dictionary<string, CompiledRule> activeProcesses = new(StringComparer.OrdinalIgnoreCase);

    private IReadOnlyList<CompiledRule> rules = Array.Empty<CompiledRule>();
    private System.Threading.Timer? timer;
    private CancellationTokenSource? stopCts;
    private int disposed;

    public AppProfileWatcher(
        Func<string, CancellationToken, Task<ActionResult>> runActionAsync,
        Func<IReadOnlySet<string>>? readRunningProcesses = null,
        TimeSpan? pollInterval = null)
    {
        this.runActionAsync = runActionAsync ?? throw new ArgumentNullException(nameof(runActionAsync));
        this.readRunningProcesses = readRunningProcesses ?? DefaultReadRunningProcesses;
        this.pollInterval = pollInterval ?? DefaultPollInterval;
    }

    public bool IsPollingActive
    {
        get
        {
            lock (gate)
            {
                return timer is not null && Volatile.Read(ref disposed) == 0;
            }
        }
    }

    public void UpdateRules(IReadOnlyList<ConfigAutoProfileRule>? configuredRules)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        var compiled = new List<CompiledRule>();
        var configuredKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (configuredRules is { Count: > 0 })
        {
            foreach (var rule in configuredRules)
            {
                if (rule is null)
                {
                    continue;
                }

                var key = ConfigAutoProfileRule.NormalizeProcessKey(rule.Process);
                var profileId = (rule.Profile ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(profileId))
                {
                    continue;
                }

                if (configuredKeys.Add(key))
                {
                    compiled.Add(new CompiledRule(key, profileId, rule.RestoreOnExit));
                }
            }
        }

        System.Threading.Timer? timerToDispose = null;
        CancellationTokenSource? ctsToCancel = null;

        lock (gate)
        {
            if (Volatile.Read(ref disposed) != 0)
            {
                return;
            }

            rules = compiled.Count == 0 ? Array.Empty<CompiledRule>() : compiled.ToArray();

            var staleKeys = activeProcesses.Keys.Where(k => !configuredKeys.Contains(k)).ToArray();
            foreach (var stale in staleKeys)
            {
                activeProcesses.Remove(stale);
            }

            if (compiled.Count == 0)
            {
                timerToDispose = timer;
                timer = null;
                ctsToCancel = stopCts;
                stopCts = null;
            }
            else if (timer is null)
            {
                stopCts = new CancellationTokenSource();
                timer = new System.Threading.Timer(
                    static state => ((AppProfileWatcher)state!).OnTimerTick(),
                    this,
                    pollInterval,
                    pollInterval);
            }
        }

        ctsToCancel?.Cancel();
        timerToDispose?.Dispose();
        ctsToCancel?.Dispose();
    }

    internal Task PollOnceAsync(CancellationToken cancellationToken = default) =>
        PollCoreAsync(cancellationToken);

    private void OnTimerTick()
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        _ = PollCoreAsync(CancellationToken.None);
    }

    private async Task PollCoreAsync(CancellationToken externalToken)
    {
        if (Volatile.Read(ref disposed) != 0)
        {
            return;
        }

        var entered = false;
        try
        {
            entered = await pollLock.WaitAsync(0, externalToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            return;
        }

        if (!entered)
        {
            return;
        }

        try
        {
            IReadOnlyList<CompiledRule> currentRules;
            CancellationToken stopToken;
            lock (gate)
            {
                if (Volatile.Read(ref disposed) != 0 || rules.Count == 0)
                {
                    return;
                }

                currentRules = rules;
                stopToken = stopCts?.Token ?? CancellationToken.None;
            }

            CancellationTokenSource linked;
            try
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(stopToken, externalToken);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            using (linked)
            {
                if (linked.IsCancellationRequested)
                {
                    return;
                }

                IReadOnlySet<string> running;
                try
                {
                    running = readRunningProcesses();
                }
                catch (Exception)
                {
                    return;
                }

                var actionsToTrigger = new List<string>();
                var shouldRestore = false;

                lock (gate)
                {
                    if (Volatile.Read(ref disposed) != 0)
                    {
                        return;
                    }

                    var exitedKeys = new List<string>();
                    foreach (var active in activeProcesses)
                    {
                        if (!running.Contains(active.Key))
                        {
                            exitedKeys.Add(active.Key);
                            if (active.Value.RestoreOnExit)
                            {
                                shouldRestore = true;
                            }
                        }
                    }

                    foreach (var exited in exitedKeys)
                    {
                        activeProcesses.Remove(exited);
                    }

                    foreach (var rule in currentRules)
                    {
                        if (running.Contains(rule.ProcessKey) && !activeProcesses.ContainsKey(rule.ProcessKey))
                        {
                            activeProcesses[rule.ProcessKey] = rule;
                            actionsToTrigger.Add(rule.ProfileId);
                        }
                    }

                    if (shouldRestore && (activeProcesses.Count > 0 || actionsToTrigger.Count > 0))
                    {
                        shouldRestore = false;
                    }
                }

                foreach (var profileId in actionsToTrigger)
                {
                    if (linked.IsCancellationRequested || Volatile.Read(ref disposed) != 0)
                    {
                        break;
                    }

                    try
                    {
                        await runActionAsync(profileId, linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception)
                    {
                    }
                }

                if (shouldRestore && !linked.IsCancellationRequested && Volatile.Read(ref disposed) == 0)
                {
                    try
                    {
                        await runActionAsync(ConfigActionCatalog.PanicRestore, linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }
        finally
        {
            try
            {
                pollLock.Release();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        System.Threading.Timer? timerToDispose;
        CancellationTokenSource? ctsToCancel;
        lock (gate)
        {
            timerToDispose = timer;
            timer = null;
            ctsToCancel = stopCts;
            stopCts = null;
            rules = Array.Empty<CompiledRule>();
            activeProcesses.Clear();
        }

        try
        {
            ctsToCancel?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        timerToDispose?.Dispose();
        ctsToCancel?.Dispose();
        pollLock.Dispose();
    }

    private static IReadOnlySet<string> DefaultReadRunningProcesses()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    var key = ConfigAutoProfileRule.NormalizeProcessKey(process.ProcessName);
                    if (!string.IsNullOrEmpty(key))
                    {
                        names.Add(key);
                    }
                }
                catch (Exception)
                {
                }
            }
        }
        finally
        {
            foreach (var process in processes)
            {
                try
                {
                    process.Dispose();
                }
                catch (Exception)
                {
                }
            }
        }

        return names;
    }

    private sealed record CompiledRule(string ProcessKey, string ProfileId, bool RestoreOnExit);
}
