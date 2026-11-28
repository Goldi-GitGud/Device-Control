namespace DeviceControl.App.Windows.Startup;

/// <summary>
/// Runs shutdown steps exactly once, in order, even when one of them throws.
/// <para>
/// Shutdown can be requested from the tray menu, a second instance, the UI exception
/// handler, or process teardown; all of those paths call the same sequence.
/// </para>
/// </summary>
public sealed class ShutdownSequence
{
    private readonly object gate = new();
    private readonly List<Action> steps = new();
    private bool completed;

    /// <summary>True once <see cref="Run"/> has completed.</summary>
    public bool IsCompleted
    {
        get
        {
            lock (gate)
            {
                return completed;
            }
        }
    }

    /// <summary>Adds a step. Steps added after <see cref="Run"/> are ignored.</summary>
    public void Add(Action step)
    {
        ArgumentNullException.ThrowIfNull(step);

        lock (gate)
        {
            if (completed)
            {
                return;
            }

            steps.Add(step);
        }
    }

    /// <summary>
    /// Runs every step once. Returns true when this call performed the shutdown and
    /// false when it had already run.
    /// </summary>
    public bool Run()
    {
        Action[] pending;
        lock (gate)
        {
            if (completed)
            {
                return false;
            }

            completed = true;
            pending = steps.ToArray();
            steps.Clear();
        }

        foreach (var step in pending)
        {
            try
            {
                step();
            }
            catch (Exception)
            {
                // One failing step must not leave the rest of shutdown undone.
            }
        }

        return true;
    }
}
