using System.Runtime.InteropServices;
using DeviceControl.Core.Hotkeys;

namespace DeviceControl.App.Windows.Hotkeys;

internal static class MidiMessageDecoder
{
    public static bool TryDecodeShortMessage(
        uint dwParam1,
        Dictionary<(int Device, int Channel, int Cc), bool> ccStates,
        int deviceIndex,
        out HotkeyKey key)
    {
        ArgumentNullException.ThrowIfNull(ccStates);

        key = default;
        var status = (int)(dwParam1 & 0xFF);
        var messageType = status & 0xF0;
        var channel = status & 0x0F;
        var data1 = (int)((dwParam1 >> 8) & 0x7F);
        var data2 = (int)((dwParam1 >> 16) & 0x7F);

        if (messageType == 0x90 && data2 > 0)
        {
            key = (HotkeyKey)((int)HotkeyKey.MidiNote0 + data1);
            return true;
        }

        if (messageType == 0xB0)
        {
            var isHigh = data2 >= 64;
            var stateKey = (deviceIndex, channel, data1);
            var wasHigh = ccStates.GetValueOrDefault(stateKey);
            ccStates[stateKey] = isHigh;

            if (isHigh && !wasHigh)
            {
                key = (HotkeyKey)((int)HotkeyKey.MidiCC0 + data1);
                return true;
            }
        }

        return false;
    }
}

internal interface IMidiInputSource : IDisposable
{
    bool Start(Action<int, uint> onShortMessage, Action<string> diagnostics);

    void Stop();
}

internal sealed partial class WinMmMidiInputSource : IMidiInputSource
{
    private const int MimData = 0x3C3;
    private const uint CallbackFunction = 0x00030000;
    private const int MmSysErrNoError = 0;

    private readonly object gate = new();
    private readonly List<IntPtr> openHandles = new();
    private readonly MidiInProcDelegate callbackDelegate;

    private Action<int, uint>? onShortMessage;
    private volatile bool stopping;

    public WinMmMidiInputSource()
    {
        // Keep a rooted field reference so GC can never collect the native callback delegate.
        callbackDelegate = OnMidiInMessage;
    }

    public bool Start(Action<int, uint> onShortMessage, Action<string> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(onShortMessage);
        diagnostics ??= _ => { };

        lock (gate)
        {
            StopLocked();

            uint deviceCount;
            try
            {
                deviceCount = midiInGetNumDevs();
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }

            if (deviceCount == 0)
            {
                return false;
            }

            stopping = false;
            this.onShortMessage = onShortMessage;

            var openedAny = false;
            for (var i = 0u; i < deviceCount; i++)
            {
                var openResult = midiInOpen(
                    out var handle,
                    i,
                    callbackDelegate,
                    new IntPtr((int)i),
                    CallbackFunction);

                if (openResult != MmSysErrNoError || handle == IntPtr.Zero)
                {
                    diagnostics($"MIDI input device #{i} could not be opened (MMSYSERR {openResult}); continuing.");
                    continue;
                }

                var startResult = midiInStart(handle);
                if (startResult != MmSysErrNoError)
                {
                    diagnostics($"MIDI input device #{i} could not start (MMSYSERR {startResult}); closing.");
                    _ = midiInClose(handle);
                    continue;
                }

                openHandles.Add(handle);
                openedAny = true;
            }

            return openedAny;
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            StopLocked();
        }
    }

    public void Dispose() => Stop();

    private void StopLocked()
    {
        stopping = true;
        onShortMessage = null;

        foreach (var handle in openHandles)
        {
            try
            {
                _ = midiInStop(handle);
                _ = midiInReset(handle);
                _ = midiInClose(handle);
            }
            catch (Exception)
            {
            }
        }

        openHandles.Clear();
    }

    private void OnMidiInMessage(
        IntPtr hMidiIn,
        uint wMsg,
        IntPtr dwInstance,
        IntPtr dwParam1,
        IntPtr dwParam2)
    {
        if (stopping || wMsg != MimData)
        {
            return;
        }

        var handler = Volatile.Read(ref onShortMessage);
        if (handler is null)
        {
            return;
        }

        var deviceIndex = dwInstance.ToInt32();
        var rawShortMessage = unchecked((uint)dwParam1.ToInt64());

        ThreadPool.UnsafeQueueUserWorkItem(
            static state =>
            {
                var (cb, dev, msg, src) = state;
                if (!src.stopping)
                {
                    cb(dev, msg);
                }
            },
            (handler, deviceIndex, rawShortMessage, this),
            preferLocal: false);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void MidiInProcDelegate(
        IntPtr hMidiIn,
        uint wMsg,
        IntPtr dwInstance,
        IntPtr dwParam1,
        IntPtr dwParam2);

    [LibraryImport("winmm.dll")]
    private static partial uint midiInGetNumDevs();

    [DllImport("winmm.dll")]
    private static extern int midiInOpen(
        out IntPtr lphMidiIn,
        uint uDeviceID,
        MidiInProcDelegate dwCallback,
        IntPtr dwInstance,
        uint fdwOpen);

    [LibraryImport("winmm.dll")]
    private static partial int midiInStart(IntPtr hMidiIn);

    [LibraryImport("winmm.dll")]
    private static partial int midiInStop(IntPtr hMidiIn);

    [LibraryImport("winmm.dll")]
    private static partial int midiInReset(IntPtr hMidiIn);

    [LibraryImport("winmm.dll")]
    private static partial int midiInClose(IntPtr hMidiIn);
}

internal sealed class WinMmMidiListener : IDisposable
{
    private readonly IMidiInputSource source;
    private readonly Action<HotkeyKey> onTriggered;
    private readonly Action<string> diagnostics;
    private readonly object gate = new();
    private readonly Dictionary<(int Device, int Channel, int Cc), bool> ccStates = new();

    private IReadOnlySet<HotkeyKey>? filterKeys;
    private bool captureAny;
    private volatile bool active;

    public WinMmMidiListener(
        IMidiInputSource? source,
        Action<HotkeyKey> onTriggered,
        Action<string>? diagnostics = null)
    {
        this.source = source ?? new WinMmMidiInputSource();
        this.onTriggered = onTriggered ?? throw new ArgumentNullException(nameof(onTriggered));
        this.diagnostics = diagnostics ?? (_ => { });
    }

    public bool IsRunning => active;

    public void Configure(bool enable, IReadOnlySet<HotkeyKey>? boundMidiKeys, bool captureAnyMode = false)
    {
        lock (gate)
        {
            filterKeys = boundMidiKeys;
            captureAny = captureAnyMode;

            var shouldRun = enable && (captureAnyMode || (boundMidiKeys is not null && boundMidiKeys.Count > 0));
            if (!shouldRun)
            {
                StopLocked();
                return;
            }

            if (active)
            {
                return;
            }

            ccStates.Clear();
            active = true;
            if (!source.Start(OnShortMessage, diagnostics))
            {
                // Keep active=false if no MIDI devices could be opened right now; next reload retries cleanly.
                active = false;
            }
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            StopLocked();
        }
    }

    public void Dispose()
    {
        Stop();
        source.Dispose();
    }

    internal void HandleShortMessage(int deviceIndex, uint dwParam1) =>
        OnShortMessage(deviceIndex, dwParam1);

    private void OnShortMessage(int deviceIndex, uint dwParam1)
    {
        if (!active)
        {
            return;
        }

        HotkeyKey decodedKey;
        bool matched;

        lock (gate)
        {
            if (!active)
            {
                return;
            }

            if (!MidiMessageDecoder.TryDecodeShortMessage(dwParam1, ccStates, deviceIndex, out decodedKey))
            {
                return;
            }

            matched = captureAny || (filterKeys is not null && filterKeys.Contains(decodedKey));
        }

        if (!matched)
        {
            return;
        }

        try
        {
            onTriggered(decodedKey);
        }
        catch (Exception ex)
        {
            diagnostics($"MIDI trigger callback failed for {decodedKey}: {ex.Message}");
        }
    }

    private void StopLocked()
    {
        active = false;
        ccStates.Clear();
        source.Stop();
    }
}
