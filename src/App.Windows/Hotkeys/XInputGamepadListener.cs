using System.Runtime.InteropServices;
using DeviceControl.Core.Hotkeys;

namespace DeviceControl.App.Windows.Hotkeys;

internal interface IXInputSource
{
    bool TryGetButtons(int userIndex, out ushort buttons);
}

internal sealed partial class WindowsXInputSource : IXInputSource
{
    private const int ErrorSuccess = 0;

    private int useLegacyDll;

    public bool TryGetButtons(int userIndex, out ushort buttons)
    {
        buttons = 0;
        if (userIndex is < 0 or > 3)
        {
            return false;
        }

        if (Volatile.Read(ref useLegacyDll) == 0)
        {
            try
            {
                if (XInputGetState14(userIndex, out var state) == ErrorSuccess)
                {
                    buttons = state.Gamepad.Buttons;
                    return true;
                }

                return false;
            }
            catch (DllNotFoundException)
            {
                Interlocked.Exchange(ref useLegacyDll, 1);
            }
            catch (EntryPointNotFoundException)
            {
                Interlocked.Exchange(ref useLegacyDll, 1);
            }
        }

        try
        {
            if (XInputGetState910(userIndex, out var fallbackState) == ErrorSuccess)
            {
                buttons = fallbackState.Gamepad.Buttons;
                return true;
            }
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }

        return false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort Buttons;
        public byte LeftTrigger;
        public byte RightTrigger;
        public short ThumbLX;
        public short ThumbLY;
        public short ThumbRX;
        public short ThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint PacketNumber;
        public XInputGamepad Gamepad;
    }

    [LibraryImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static partial int XInputGetState14(int dwUserIndex, out XInputState state);

    [LibraryImport("xinput9_1_0.dll", EntryPoint = "XInputGetState")]
    private static partial int XInputGetState910(int dwUserIndex, out XInputState state);
}

internal sealed class XInputGamepadListener : IDisposable
{
    private static readonly (ushort Mask, HotkeyKey Key)[] ChordMappings =
    {
        (0x0100 | 0x0200, HotkeyKey.GamepadLBRB),
        (0x0020 | 0x0010, HotkeyKey.GamepadBackStart),
        (0x0040 | 0x0080, HotkeyKey.GamepadL3R3),
    };

    private static readonly (ushort Bit, HotkeyKey Key)[] SingleMappings =
    {
        (0x1000, HotkeyKey.GamepadA),
        (0x2000, HotkeyKey.GamepadB),
        (0x4000, HotkeyKey.GamepadX),
        (0x8000, HotkeyKey.GamepadY),
        (0x0100, HotkeyKey.GamepadLB),
        (0x0200, HotkeyKey.GamepadRB),
        (0x0020, HotkeyKey.GamepadBack),
        (0x0010, HotkeyKey.GamepadStart),
        (0x0040, HotkeyKey.GamepadL3),
        (0x0080, HotkeyKey.GamepadR3),
        (0x0001, HotkeyKey.GamepadUp),
        (0x0002, HotkeyKey.GamepadDown),
        (0x0004, HotkeyKey.GamepadLeft),
        (0x0008, HotkeyKey.GamepadRight),
    };

    private readonly IXInputSource source;
    private readonly Action<HotkeyKey> onTriggered;
    private readonly Action<string> diagnostics;
    private readonly object lifecycleLock = new();
    private readonly object pollLock = new();
    private readonly ushort[] previousButtons = new ushort[4];
    private readonly bool[] connected = new bool[4];

    private IReadOnlySet<HotkeyKey>? filterKeys;
    private bool captureAny;
    private Thread? thread;
    private ManualResetEventSlim? stopSignal;
    private volatile bool running;

    public XInputGamepadListener(
        IXInputSource? source,
        Action<HotkeyKey> onTriggered,
        Action<string>? diagnostics = null)
    {
        this.source = source ?? new WindowsXInputSource();
        this.onTriggered = onTriggered ?? throw new ArgumentNullException(nameof(onTriggered));
        this.diagnostics = diagnostics ?? (_ => { });
    }

    public bool IsRunning => running;

    public void Configure(bool active, IReadOnlySet<HotkeyKey>? boundGamepadKeys, bool captureAnyMode = false)
    {
        lock (lifecycleLock)
        {
            filterKeys = boundGamepadKeys;
            captureAny = captureAnyMode;

            var shouldRun = active && (captureAnyMode || (boundGamepadKeys is not null && boundGamepadKeys.Count > 0));
            if (!shouldRun)
            {
                StopLocked();
                return;
            }

            if (running)
            {
                return;
            }

            lock (pollLock)
            {
                Array.Clear(previousButtons);
                Array.Clear(connected);
                PrimeInitialStates();
            }

            var signal = new ManualResetEventSlim(false);
            stopSignal = signal;
            running = true;

            var worker = new Thread(() => PollLoop(signal))
            {
                IsBackground = true,
                Name = "DeviceControl.GamepadTriggers",
            };
            thread = worker;
            worker.Start();
        }
    }

    public void Stop()
    {
        lock (lifecycleLock)
        {
            StopLocked();
        }
    }

    public void Dispose() => Stop();

    internal void ConfigureForTest(IReadOnlySet<HotkeyKey>? boundGamepadKeys, bool captureAnyMode = false)
    {
        lock (lifecycleLock)
        {
            StopLocked();
            filterKeys = boundGamepadKeys;
            captureAny = captureAnyMode;
            lock (pollLock)
            {
                Array.Clear(previousButtons);
                Array.Clear(connected);
                PrimeInitialStates();
            }
        }
    }

    internal void PollOnce()
    {
        var fired = new List<HotkeyKey>(4);
        PollSlots(fired, out _, abortCheck: null);
        foreach (var key in fired)
        {
            InvokeSafe(key);
        }
    }

    private void PollSlots(List<HotkeyKey> fired, out bool anyConnected, Func<bool>? abortCheck)
    {
        anyConnected = false;
        var currentFilter = Volatile.Read(ref filterKeys);
        var currentCaptureAny = captureAny;

        lock (pollLock)
        {
            var slotFired = new List<HotkeyKey>(4);
            for (var slot = 0; slot < 4; slot++)
            {
                if (abortCheck is not null && abortCheck())
                {
                    break;
                }

                try
                {
                    if (source.TryGetButtons(slot, out var buttons))
                    {
                        anyConnected = true;
                        if (!connected[slot])
                        {
                            connected[slot] = true;
                            previousButtons[slot] = buttons;
                            continue;
                        }

                        slotFired.Clear();
                        EvaluateTick(
                            previousButtons[slot],
                            buttons,
                            currentCaptureAny ? null : currentFilter,
                            slotFired);
                        previousButtons[slot] = buttons;
                        fired.AddRange(slotFired);
                    }
                    else
                    {
                        connected[slot] = false;
                        previousButtons[slot] = 0;
                    }
                }
                catch (Exception ex) when (abortCheck is not null)
                {
                    diagnostics($"XInput poll failed for controller {slot}: {ex.Message}");
                }
            }
        }
    }

    internal static void EvaluateTick(
        ushort previous,
        ushort current,
        IReadOnlySet<HotkeyKey>? boundKeys,
        List<HotkeyKey> fired)
    {
        ushort suppressedBits = 0;

        foreach (var (mask, chordKey) in ChordMappings)
        {
            var isChordDown = (current & mask) == mask;
            var wasChordDown = (previous & mask) == mask;
            if (isChordDown && !wasChordDown && (boundKeys is null || boundKeys.Contains(chordKey)))
            {
                fired.Add(chordKey);
                suppressedBits |= mask;
            }
        }

        foreach (var (bit, singleKey) in SingleMappings)
        {
            if ((suppressedBits & bit) != 0)
            {
                continue;
            }

            if ((current & bit) != 0
                && (previous & bit) == 0
                && (boundKeys is null || boundKeys.Contains(singleKey)))
            {
                fired.Add(singleKey);
            }
        }
    }

    private void PrimeInitialStates()
    {
        for (var slot = 0; slot < 4; slot++)
        {
            if (source.TryGetButtons(slot, out var buttons))
            {
                connected[slot] = true;
                previousButtons[slot] = buttons;
            }
        }
    }

    private void PollLoop(ManualResetEventSlim signal)
    {
        var fired = new List<HotkeyKey>(4);
        while (running && !signal.IsSet)
        {
            fired.Clear();
            PollSlots(fired, out var anyConnected, () => !running || signal.IsSet);
            foreach (var key in fired)
            {
                if (!running || signal.IsSet)
                {
                    break;
                }

                InvokeSafe(key);
            }

            if (!running || signal.IsSet)
            {
                break;
            }

            try
            {
                signal.Wait(anyConnected ? 30 : 500);
            }
            catch (ObjectDisposedException)
            {
                break;
            }
        }

        running = false;
    }

    private void StopLocked()
    {
        running = false;
        var signal = stopSignal;
        if (signal is not null)
        {
            try
            {
                signal.Set();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        var worker = thread;
        thread = null;
        if (worker is not null && worker != Thread.CurrentThread)
        {
            try
            {
                worker.Join(TimeSpan.FromSeconds(2));
            }
            catch (ThreadStateException)
            {
            }
        }

        stopSignal = null;
        signal?.Dispose();
    }

    private void InvokeSafe(HotkeyKey key)
    {
        try
        {
            onTriggered(key);
        }
        catch (Exception ex)
        {
            diagnostics($"Gamepad trigger callback failed for {key}: {ex.Message}");
        }
    }
}
