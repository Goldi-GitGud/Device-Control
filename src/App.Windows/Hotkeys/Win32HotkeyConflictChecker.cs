using System.ComponentModel;
using System.Runtime.InteropServices;
using DeviceControl.Core.Hotkeys;

namespace DeviceControl.App.Windows.Hotkeys;

/// <summary>
/// Uses <c>RegisterHotKey</c> to find out whether another application already owns a combo.
/// Each probe registers on a throwaway message-only window that lives on its own thread and
/// unregisters immediately, so the combo is never left reserved and games still see the key.
/// </summary>
public sealed class Win32HotkeyConflictChecker : IHotkeyConflictChecker
{
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public HotkeyConflictReport Check(IEnumerable<HotkeyCombo> combos)
    {
        ArgumentNullException.ThrowIfNull(combos);

        var unique = new List<HotkeyCombo>();
        var seen = new HashSet<HotkeyCombo>();
        foreach (var combo in combos)
        {
            if (!HotkeyParser.IsValid(combo, out var error))
            {
                throw new ArgumentException(error, nameof(combos));
            }

            if (seen.Add(combo))
            {
                unique.Add(combo);
            }
        }

        if (unique.Count == 0)
        {
            return HotkeyConflictReport.Clean;
        }

        var conflicts = new List<HotkeyConflict>();
        Exception? failure = null;
        var thread = new Thread(() => failure = Probe(unique, conflicts))
        {
            IsBackground = true,
            Name = "DeviceControl.HotkeyConflictCheck",
        };

        thread.Start();
        if (!thread.Join(CheckTimeout))
        {
            throw new TimeoutException("The hotkey conflict check did not finish in time.");
        }

        if (failure is not null)
        {
            throw new InvalidOperationException("The hotkey conflict check failed.", failure);
        }

        return new HotkeyConflictReport(conflicts.Count == 0 ? Array.Empty<HotkeyConflict>() : conflicts.ToArray());
    }

    private static Exception? Probe(List<HotkeyCombo> combos, List<HotkeyConflict> conflicts)
    {
        MessageOnlyWindow? window = null;
        try
        {
            window = new MessageOnlyWindow(null);
            window.Create();

            var id = 1;
            foreach (var combo in combos)
            {
                var modifiers = VirtualKeys.ToWin32Modifiers(combo.Modifiers);
                var virtualKey = VirtualKeys.ToVirtualKey(combo.Key);

                if (Win32.RegisterHotKey(window.Handle, id, modifiers, virtualKey))
                {
                    Win32.UnregisterHotKey(window.Handle, id);
                }
                else
                {
                    var error = Marshal.GetLastWin32Error();
                    conflicts.Add(new HotkeyConflict(combo, error, Describe(combo, error)));
                }

                id++;
            }

            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
        finally
        {
            window?.Destroy();
        }
    }

    private static string Describe(HotkeyCombo combo, int error) => error switch
    {
        Win32.ErrorHotkeyAlreadyRegistered =>
            $"hotkey '{combo.Display}' is already registered by another application " +
            $"(Win32 error {error}: ERROR_HOTKEY_ALREADY_REGISTERED)",
        _ =>
            $"hotkey '{combo.Display}' could not be registered " +
            $"(Win32 error {error}: {new Win32Exception(error).Message})",
    };
}
