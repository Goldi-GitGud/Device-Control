namespace DeviceControl.App.Windows.Startup;

public sealed class ShutdownSequence
{
    private readonly object gate = new();
    private readonly List<Action> steps = new();
    private bool completed;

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
