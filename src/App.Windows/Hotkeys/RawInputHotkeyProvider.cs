using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using DeviceControl.App.Windows.Tray;
using DeviceControl.Core.Hotkeys;

namespace DeviceControl.App.Windows.Hotkeys;

public sealed class RawInputHotkeyProvider : IHotkeyProvider, IHotkeyConflictChecker, IDisposable
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DefaultStopTimeout = TimeSpan.FromSeconds(10);

    private readonly object lifecycleLock = new();
    private readonly object stateLock = new();
    private readonly HashSet<int> downKeys = new();
    private readonly Win32HotkeyConflictChecker conflictChecker = new();
    private readonly Func<int, bool> isKeyPhysicallyDown;
    private readonly Func<Thread, TimeSpan, bool> joinListener;
    private readonly Action<string> diagnostics;
    private readonly TimeSpan stopTimeout;
    private readonly XInputGamepadListener gamepadListener;
    private readonly WinMmMidiListener midiListener;

    private BindingSet bindings = BindingSet.Empty;
    private Thread? thread;
    private ManualResetEventSlim? ready;
    private IntPtr windowHandle;
    private Exception? startupError;
    private byte[] buffer = new byte[256];
    private bool hasMouseBindings;
    private bool mouseRegistered;
    private volatile bool running;
    private volatile bool stopping;

    public RawInputHotkeyProvider()
        : this(
            Win32.IsKeyPhysicallyDown,
            DefaultStopTimeout,
            static (listener, timeout) => listener.Join(timeout),
            diagnostics: null)
    {
    }

    internal RawInputHotkeyProvider(
        Func<int, bool> isKeyPhysicallyDown,
        TimeSpan stopTimeout,
        Func<Thread, TimeSpan, bool>? joinListener = null,
        Action<string>? diagnostics = null,
        IXInputSource? xinputSource = null,
        IMidiInputSource? midiSource = null)
    {
        ArgumentNullException.ThrowIfNull(isKeyPhysicallyDown);
        if (stopTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(stopTimeout));
        }

        this.isKeyPhysicallyDown = isKeyPhysicallyDown;
        this.stopTimeout = stopTimeout;
        this.joinListener = joinListener ?? (static (listener, timeout) => listener.Join(timeout));
        this.diagnostics = diagnostics ?? TrayDiagnostics.Write;
        gamepadListener = new XInputGamepadListener(xinputSource, OnExternalTriggerKey, this.diagnostics);
        midiListener = new WinMmMidiListener(midiSource, OnExternalTriggerKey, this.diagnostics);
    }

    public event EventHandler<HotkeyPressedEventArgs>? Pressed;

    public bool IsRunning => running;

    public IReadOnlyList<HotkeyBinding> Bindings => Volatile.Read(ref bindings).Ordered;

    internal IntPtr WindowHandle => windowHandle;

    internal bool IsMouseRawInputRegistered => Volatile.Read(ref mouseRegistered);

    public void Start()
    {
        lock (lifecycleLock)
        {
            var existing = thread;
            if (existing is { IsAlive: true })
            {
                if (!stopping)
                {
                    return;
                }

                // A listener stopped from inside a Pressed handler tears itself down on its own
                // thread; wait for it so this start request is not lost.
                if (existing != Thread.CurrentThread)
                {
                    joinListener(existing, stopTimeout);
                }

                if (thread is { IsAlive: true })
                {
                    return;
                }
            }

            thread = null;
            startupError = null;
            stopping = false;
            DisposeReady();

            lock (stateLock)
            {
                downKeys.Clear();
            }

            var signal = new ManualResetEventSlim(false);
            ready = signal;

            var listener = new Thread(() => RunMessageLoop(signal))
            {
                IsBackground = true,
                Name = "DeviceControl.RawInputHotkeys",
            };

            thread = listener;
            listener.Start();

            if (!signal.Wait(StartupTimeout))
            {
                StopCore();
                throw new TimeoutException("The raw input hotkey listener did not start in time.");
            }

            if (startupError is not null)
            {
                var error = startupError;
                startupError = null;
                StopCore();
                throw new InvalidOperationException("The raw input hotkey listener failed to start.", error);
            }

            SyncExtraInputListeners();
        }
    }

    public void Stop()
    {
        lock (lifecycleLock)
        {
            StopCore();
        }
    }

    public void SetBindings(IEnumerable<HotkeyBinding> newBindings)
    {
        ArgumentNullException.ThrowIfNull(newBindings);

        var byCombo = new Dictionary<HotkeyCombo, HotkeyBinding>();
        var ordered = new List<HotkeyBinding>();

        foreach (var binding in newBindings)
        {
            if (binding is null)
            {
                throw new ArgumentException("The binding list must not contain null entries.", nameof(newBindings));
            }

            if (string.IsNullOrWhiteSpace(binding.ActionId))
            {
                throw new ArgumentException(
                    $"Hotkey '{binding.Combo.Display}' has no action id.",
                    nameof(newBindings));
            }

            if (!HotkeyParser.IsValid(binding.Combo, out var error))
            {
                throw new ArgumentException(error, nameof(newBindings));
            }

            if (!byCombo.TryAdd(binding.Combo, binding))
            {
                throw new ArgumentException(
                    $"Duplicate hotkey binding '{binding.Combo.Display}'.",
                    nameof(newBindings));
            }

            ordered.Add(binding);
        }

        var bindingArray = ordered.ToArray();
        var needsMouse = bindingArray.Any(static b => b.Combo.IsMouseButton);

        IntPtr handleToSync;
        bool isRunning;
        lock (stateLock)
        {
            Volatile.Write(ref bindings, new BindingSet(byCombo, bindingArray));
            hasMouseBindings = needsMouse;
            isRunning = running;
            handleToSync = isRunning ? windowHandle : IntPtr.Zero;
        }

        if (handleToSync != IntPtr.Zero)
        {
            Win32.PostMessage(handleToSync, Win32.WmAppSyncMouse, IntPtr.Zero, IntPtr.Zero);
        }

        if (isRunning)
        {
            SyncExtraInputListeners();
        }
    }

    public HotkeyConflictReport Check(IEnumerable<HotkeyCombo> combos) => conflictChecker.Check(combos);

    public bool ProcessRawInputBuffer(ReadOnlySpan<byte> rawInput)
    {
        if (stopping)
        {
            return false;
        }

        if (!RawInputDecoder.TryDecode(rawInput, out var input))
        {
            return ProcessMouseRawInputBuffer(rawInput);
        }

        HotkeyBinding? matched = null;
        lock (stateLock)
        {
            if (!input.IsKeyDown)
            {
                downKeys.Remove(input.VirtualKey);
                return false;
            }

            if (VirtualKeys.TryMapModifier(input.VirtualKey, out _))
            {
                downKeys.Add(input.VirtualKey);
                return false;
            }

            // Raw input repeats make codes while a key is held; fire once per physical press.
            if (!downKeys.Add(input.VirtualKey))
            {
                return false;
            }

            // Derive the modifier set from the physical keyboard: a missed break event
            // (Ctrl+Alt+Del, Win+L, UAC, RDP reconnect, unplug) must not latch a modifier.
            var modifiers = ReconcileModifiers();

            if (!VirtualKeys.TryMapKey(input.VirtualKey, out var key))
            {
                return false;
            }

            var combo = new HotkeyCombo(modifiers, key);
            if (Volatile.Read(ref bindings).ByCombo.TryGetValue(combo, out var binding))
            {
                matched = binding;
            }
        }

        if (matched is null)
        {
            return false;
        }

        RaisePressed(matched);
        return true;
    }

    public void Dispose()
    {
        Stop();
        gamepadListener.Dispose();
        midiListener.Dispose();
        GC.SuppressFinalize(this);
    }

    private bool ProcessMouseRawInputBuffer(ReadOnlySpan<byte> rawInput)
    {
        if (!RawInputDecoder.TryDecodeMouseButtonFlags(rawInput, out var buttonFlags) || buttonFlags == 0)
        {
            return false;
        }

        var pressedButtons = RawInputDecoder.EnumeratePressedMouseButtons(buttonFlags);
        if (pressedButtons.Count == 0)
        {
            return false;
        }

        List<HotkeyBinding>? matchedBindings = null;
        lock (stateLock)
        {
            var modifiers = ReconcileModifiers();
            var currentBindings = Volatile.Read(ref bindings).ByCombo;

            foreach (var buttonKey in pressedButtons)
            {
                var combo = new HotkeyCombo(modifiers, buttonKey);
                if (currentBindings.TryGetValue(combo, out var binding))
                {
                    matchedBindings ??= new List<HotkeyBinding>(1);
                    matchedBindings.Add(binding);
                }
            }
        }

        if (matchedBindings is null || matchedBindings.Count == 0)
        {
            return false;
        }

        foreach (var binding in matchedBindings)
        {
            RaisePressed(binding);
        }

        return true;
    }

    private void OnExternalTriggerKey(HotkeyKey key)
    {
        if (stopping || !running)
        {
            return;
        }

        var combo = new HotkeyCombo(HotkeyModifiers.None, key);
        if (Volatile.Read(ref bindings).ByCombo.TryGetValue(combo, out var binding))
        {
            RaisePressed(binding);
        }
    }

    private void SyncExtraInputListeners()
    {
        var active = running && !stopping;
        var current = Volatile.Read(ref bindings).Ordered;

        HashSet<HotkeyKey>? gamepadKeys = null;
        HashSet<HotkeyKey>? midiKeys = null;

        if (active)
        {
            foreach (var binding in current)
            {
                if (binding.Combo.IsGamepadButton)
                {
                    gamepadKeys ??= new HashSet<HotkeyKey>();
                    gamepadKeys.Add(binding.Combo.Key);
                }
                else if (binding.Combo.IsMidiTrigger)
                {
                    midiKeys ??= new HashSet<HotkeyKey>();
                    midiKeys.Add(binding.Combo.Key);
                }
            }
        }

        gamepadListener.Configure(active && gamepadKeys is not null, gamepadKeys);
        midiListener.Configure(active && midiKeys is not null, midiKeys);
    }

    private HotkeyModifiers ReconcileModifiers()
    {
        var modifiers = HotkeyModifiers.None;
        foreach (var virtualKey in VirtualKeys.PhysicalModifierKeys)
        {
            if (isKeyPhysicallyDown(virtualKey) && VirtualKeys.TryMapModifier(virtualKey, out var modifier))
            {
                modifiers |= modifier;
            }
        }

        downKeys.RemoveWhere(virtualKey =>
            VirtualKeys.TryMapModifier(virtualKey, out var tracked) && (modifiers & tracked) == 0);

        return modifiers;
    }

    private void StopCore()
    {
        IntPtr handle;
        lock (stateLock)
        {
            stopping = true;
            running = false;
            handle = windowHandle;
        }

        gamepadListener.Stop();
        midiListener.Stop();

        var listener = thread;
        if (handle != IntPtr.Zero)
        {
            Win32.PostMessage(handle, Win32.WmQuit, IntPtr.Zero, IntPtr.Zero);
        }

        if (listener is null)
        {
            DisposeReady();
            return;
        }

        if (listener == Thread.CurrentThread)
        {
            // Called from the listener thread (for example inside a Pressed handler): WM_QUIT is
            // only posted, so waiting here would deadlock. The loop checks `stopping` before it
            // decodes anything else and clears the thread field; `ready` is released by the next
            // Start()/Stop()/Dispose().
            return;
        }

        try
        {
            if (joinListener(listener, stopTimeout))
            {
                // The listener is gone, so nothing can still be waiting on `ready`.
                DisposeReady();
            }
        }
        catch (ThreadStateException)
        {
            // The thread never started; there is nothing to join.
            DisposeReady();
        }
        catch (ArgumentOutOfRangeException)
        {
            // An unusable timeout must not turn Stop() into a throwing API.
        }
    }

    private void DisposeReady()
    {
        var signal = ready;
        ready = null;
        signal?.Dispose();
    }

    private void RunMessageLoop(ManualResetEventSlim signal)
    {
        MessageOnlyWindow? window = null;
        try
        {
            window = new MessageOnlyWindow(OnRawInputMessage, SyncMouseRegistration);
            window.Create();

            var device = new Win32.RawInputDevice
            {
                UsagePage = Win32.HidUsagePageGenericDesktop,
                Usage = Win32.HidUsageKeyboard,
                Flags = Win32.RidevInputSink,
                Target = window.Handle,
            };

            if (!Win32.RegisterRawInputDevices(
                    new[] { device },
                    1,
                    (uint)Marshal.SizeOf<Win32.RawInputDevice>()))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "Could not register the raw keyboard input device.");
            }

            lock (stateLock)
            {
                windowHandle = window.Handle;
                running = true;
            }

            SyncMouseRegistration();
            signal.Set();

            while (!stopping && Win32.GetMessage(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                if (stopping)
                {
                    // Stop() from inside a Pressed handler posts WM_QUIT behind queued WM_INPUT
                    // messages; never decode them once the stop was requested.
                    break;
                }

                Win32.TranslateMessage(ref message);
                Win32.DispatchMessage(ref message);
            }
        }
        catch (Exception ex)
        {
            startupError ??= ex;
            lock (stateLock)
            {
                running = false;
            }

            signal.Set();
        }
        finally
        {
            UnregisterRawInput();
            window?.Destroy();
            lock (stateLock)
            {
                running = false;
                windowHandle = IntPtr.Zero;
            }

            signal.Set();
            CompleteStop();
        }
    }

    private void CompleteStop()
    {
        Interlocked.CompareExchange(ref thread, null, Thread.CurrentThread);
    }

    private void OnRawInputMessage(IntPtr rawInput)
    {
        if (stopping)
        {
            return;
        }

        var headerSize = (uint)RawInputDecoder.HeaderSize;
        uint size = 0;
        var result = Win32.GetRawInputData(rawInput, Win32.RidInput, null, ref size, headerSize);
        if (result == uint.MaxValue || size == 0)
        {
            return;
        }

        if (buffer.Length < size)
        {
            buffer = new byte[size];
        }

        var written = (uint)buffer.Length;
        result = Win32.GetRawInputData(rawInput, Win32.RidInput, buffer, ref written, headerSize);
        if (result == uint.MaxValue || result == 0 || result > buffer.Length)
        {
            return;
        }

        ProcessRawInputBuffer(buffer.AsSpan(0, (int)result));
    }

    private void RaisePressed(HotkeyBinding binding)
    {
        var handler = Pressed;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler(this, new HotkeyPressedEventArgs(binding.Combo, binding.ActionId));
        }
        catch (Exception exception)
        {
            // A subscriber failure must not tear down the input loop, but should still be observable.
            try
            {
                diagnostics($"raw input hotkey subscriber failed for '{binding.ActionId}': {exception.GetType().Name}: {exception.Message}");
            }
            catch (Exception)
            {
            }
        }
    }

    private void SyncMouseRegistration()
    {
        bool wantMouse;
        IntPtr handle;
        lock (stateLock)
        {
            wantMouse = hasMouseBindings;
            handle = windowHandle;
        }

        if (wantMouse == Volatile.Read(ref mouseRegistered))
        {
            return;
        }

        if (wantMouse && handle == IntPtr.Zero)
        {
            return;
        }

        var mouseDevice = new Win32.RawInputDevice
        {
            UsagePage = Win32.HidUsagePageGenericDesktop,
            Usage = Win32.HidUsageMouse,
            Flags = wantMouse ? Win32.RidevInputSink : Win32.RidevRemove,
            Target = wantMouse ? handle : IntPtr.Zero,
        };

        if (Win32.RegisterRawInputDevices(
                new[] { mouseDevice },
                1,
                (uint)Marshal.SizeOf<Win32.RawInputDevice>()))
        {
            Volatile.Write(ref mouseRegistered, wantMouse);
        }
        else if (wantMouse)
        {
            diagnostics($"Could not register raw mouse input device (Win32 {Marshal.GetLastWin32Error()}).");
        }
    }

    private void UnregisterRawInput()
    {
        var keyboard = new Win32.RawInputDevice
        {
            UsagePage = Win32.HidUsagePageGenericDesktop,
            Usage = Win32.HidUsageKeyboard,
            Flags = Win32.RidevRemove,
            Target = IntPtr.Zero,
        };

        Win32.RegisterRawInputDevices(new[] { keyboard }, 1, (uint)Marshal.SizeOf<Win32.RawInputDevice>());

        if (Volatile.Read(ref mouseRegistered))
        {
            var mouse = new Win32.RawInputDevice
            {
                UsagePage = Win32.HidUsagePageGenericDesktop,
                Usage = Win32.HidUsageMouse,
                Flags = Win32.RidevRemove,
                Target = IntPtr.Zero,
            };

            Win32.RegisterRawInputDevices(new[] { mouse }, 1, (uint)Marshal.SizeOf<Win32.RawInputDevice>());
            Volatile.Write(ref mouseRegistered, false);
        }
    }

    private sealed class BindingSet
    {
        internal static readonly BindingSet Empty = new(
            new Dictionary<HotkeyCombo, HotkeyBinding>(),
            Array.Empty<HotkeyBinding>());

        internal BindingSet(
            Dictionary<HotkeyCombo, HotkeyBinding> byCombo,
            HotkeyBinding[] ordered)
        {
            ByCombo = byCombo;
            Ordered = new ReadOnlyCollection<HotkeyBinding>((HotkeyBinding[])ordered.Clone());
        }

        internal Dictionary<HotkeyCombo, HotkeyBinding> ByCombo { get; }

        internal IReadOnlyList<HotkeyBinding> Ordered { get; }
    }
}
