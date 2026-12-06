using System.Buffers.Binary;
using System.Windows.Forms;
using DeviceControl.App.Windows.Hotkeys;
using DeviceControl.App.Windows.Ui.Shortcuts;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Integration.Windows.Ui;
using Xunit;

namespace DeviceControl.Integration.Windows.Hotkeys;

public sealed class ExtraInputProviderTests
{
    private static byte[] MouseBuffer(ushort buttonFlags, uint type = 0)
    {
        var headerSize = RawInputDecoder.HeaderSize;
        var buffer = new byte[headerSize + RawInputDecoder.MouseDataSize];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, type);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(4), (uint)buffer.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(headerSize + 4, 2), buttonFlags);
        return buffer;
    }

    [Fact]
    public void RawInputProvider_DecodesStandaloneAndModifiedMouseButtonsAndIgnoresMotion()
    {
        var held = new HashSet<int>();
        using var provider = new RawInputHotkeyProvider(
            vk => held.Contains(vk),
            TimeSpan.FromSeconds(5));

        var pressed = new List<HotkeyPressedEventArgs>();
        provider.Pressed += (_, e) => pressed.Add(e);

        provider.SetBindings(new[]
        {
            new HotkeyBinding(HotkeyParser.Parse("MouseX1"), "mic.toggle"),
            new HotkeyBinding(HotkeyParser.Parse("Ctrl+MouseX2"), "camera.toggle"),
            new HotkeyBinding(HotkeyParser.Parse("MouseMiddle"), "screen.toggle"),
        });

        // Motion only (usButtonFlags == 0) must not fire anything.
        Assert.False(provider.ProcessRawInputBuffer(MouseBuffer(0x0000)));
        Assert.Empty(pressed);

        // Standalone MouseX1
        Assert.True(provider.ProcessRawInputBuffer(MouseBuffer(Win32.RiMouseButton4Down)));
        Assert.Single(pressed);
        Assert.Equal("mic.toggle", pressed[0].ActionId);
        Assert.Equal(HotkeyKey.MouseX1, pressed[0].Combo.Key);

        // Ctrl+MouseX2 without Ctrl held must not match Ctrl+MouseX2 binding.
        Assert.False(provider.ProcessRawInputBuffer(MouseBuffer(Win32.RiMouseButton5Down)));
        Assert.Single(pressed);

        // With Ctrl physically held, MouseX2 matches Ctrl+MouseX2.
        held.Add(TestRawInput.VkControl);
        Assert.True(provider.ProcessRawInputBuffer(MouseBuffer(Win32.RiMouseButton5Down)));
        Assert.Equal(2, pressed.Count);
        Assert.Equal("camera.toggle", pressed[1].ActionId);

        // Release Ctrl -> MouseMiddle matches standalone MouseMiddle.
        held.Clear();
        Assert.True(provider.ProcessRawInputBuffer(MouseBuffer(Win32.RiMouseMiddleButtonDown)));
        Assert.Equal(3, pressed.Count);
        Assert.Equal("screen.toggle", pressed[2].ActionId);
    }

    [Fact]
    public async Task RawInputProvider_LiveStartSetBindingsToMouse_RegistersAndDispatchesMouseInput()
    {
        var held = new HashSet<int>();
        using var provider = new RawInputHotkeyProvider(
            vk => held.Contains(vk),
            TimeSpan.FromSeconds(5));

        var pressed = new List<HotkeyPressedEventArgs>();
        using var received = new ManualResetEventSlim(false);
        provider.Pressed += (_, e) =>
        {
            pressed.Add(e);
            received.Set();
        };

        provider.SetBindings(new[]
        {
            new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle"),
        });

        provider.Start();
        try
        {
            Assert.False(provider.IsMouseRawInputRegistered);

            provider.SetBindings(new[]
            {
                new HotkeyBinding(HotkeyParser.Parse("MouseX1"), "mic.toggle"),
            });

            var registeredDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            while (!provider.IsMouseRawInputRegistered && DateTime.UtcNow < registeredDeadline)
            {
                await Task.Delay(10);
            }

            Assert.True(provider.IsMouseRawInputRegistered);
            Assert.True(provider.ProcessRawInputBuffer(MouseBuffer(Win32.RiMouseButton4Down)));
            Assert.True(received.Wait(TimeSpan.FromSeconds(2)));
            Assert.Single(pressed);
            Assert.Equal(HotkeyKey.MouseX1, pressed[0].Combo.Key);

            provider.SetBindings(Array.Empty<HotkeyBinding>());
            var unregisteredDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
            while (provider.IsMouseRawInputRegistered && DateTime.UtcNow < unregisteredDeadline)
            {
                await Task.Delay(10);
            }

            Assert.False(provider.IsMouseRawInputRegistered);
        }
        finally
        {
            provider.Stop();
        }
    }

    [Fact]
    public void XInputGamepadListener_DetectsRisingEdgesSuppressesChordsAndHandlesSlots()
    {
        var source = new FakeXInputSource();
        source.SetConnected(0, buttons: 0);

        var fired = new List<HotkeyKey>();
        using var listener = new XInputGamepadListener(source, key => fired.Add(key));
        listener.ConfigureForTest(
            new HashSet<HotkeyKey> { HotkeyKey.GamepadA, HotkeyKey.GamepadLB, HotkeyKey.GamepadRB, HotkeyKey.GamepadLBRB });

        // First poll with A held fires once; second poll while still held does not repeat.
        source.SetConnected(0, buttons: 0x1000);
        listener.PollOnce();
        listener.PollOnce();
        Assert.Equal(new[] { HotkeyKey.GamepadA }, fired);

        // Release A, press again -> fires again.
        source.SetConnected(0, buttons: 0);
        listener.PollOnce();
        source.SetConnected(0, buttons: 0x1000);
        listener.PollOnce();
        Assert.Equal(new[] { HotkeyKey.GamepadA, HotkeyKey.GamepadA }, fired);

        // Press LB + RB simultaneously -> fires GamepadLBRB ONLY (suppresses LB & RB).
        fired.Clear();
        source.SetConnected(0, buttons: 0);
        listener.PollOnce();
        source.SetConnected(0, buttons: 0x0100 | 0x0200);
        listener.PollOnce();
        Assert.Equal(new[] { HotkeyKey.GamepadLBRB }, fired);

        // Slot 2 reconnects with a button already held -> ignored until a new rising edge.
        fired.Clear();
        source.SetConnected(2, buttons: 0x1000);
        listener.PollOnce();
        Assert.Empty(fired);

        source.SetConnected(2, buttons: 0);
        listener.PollOnce();
        source.SetConnected(2, buttons: 0x1000);
        listener.PollOnce();
        Assert.Equal(new[] { HotkeyKey.GamepadA }, fired);
    }

    [Fact]
    public void WinMmMidiListener_DecodesNoteOnAndCcRisingEdgesWithLazyLifecycle()
    {
        var midiSource = new FakeMidiInputSource();
        using var provider = new RawInputHotkeyProvider(
            _ => false,
            TimeSpan.FromSeconds(5),
            joinListener: null,
            diagnostics: null,
            xinputSource: new FakeXInputSource(),
            midiSource: midiSource);

        var fired = new List<HotkeyPressedEventArgs>();
        provider.Pressed += (_, e) => fired.Add(e);

        provider.Start();
        try
        {
            // No MIDI bindings -> MIDI source must not open.
            Assert.Equal(0, midiSource.StartCount);

            // Adding a MIDI binding opens the MIDI source lazily.
            provider.SetBindings(new[]
            {
                new HotkeyBinding(HotkeyParser.Parse("MidiNote60"), "mic.toggle"),
                new HotkeyBinding(HotkeyParser.Parse("MidiCC64"), "screen.toggle"),
            });
            Assert.Equal(1, midiSource.StartCount);
            Assert.True(midiSource.IsStarted);

            // Note On C4 (ch 0, note 60, vel 100): 0x00643C90 -> fires.
            midiSource.Emit(0, 0x00643C90u);
            // Note On vel 0 (Note Off): 0x00003C90 -> ignored.
            midiSource.Emit(0, 0x00003C90u);
            // Note Off 0x80: 0x00403C80 -> ignored.
            midiSource.Emit(0, 0x00403C80u);
            // CC 64 high (vel 127): 0x007F40B0 -> fires once.
            midiSource.Emit(0, 0x007F40B0u);
            // CC 64 repeated high (vel 100): 0x006440B0 -> ignored until released < 64.
            midiSource.Emit(0, 0x006440B0u);
            // CC 64 low (vel 0): 0x000040B0 -> re-arms, then high again fires.
            midiSource.Emit(0, 0x000040B0u);
            midiSource.Emit(0, 0x007F40B0u);

            Assert.Equal(3, fired.Count);
            Assert.Equal(HotkeyKey.MidiNote60, fired[0].Combo.Key);
            Assert.Equal(HotkeyKey.MidiCC64, fired[1].Combo.Key);
            Assert.Equal(HotkeyKey.MidiCC64, fired[2].Combo.Key);

            // Removing MIDI bindings closes the MIDI source cleanly.
            provider.SetBindings(new[]
            {
                new HotkeyBinding(HotkeyParser.Parse("F13"), "mic.off"),
            });
            Assert.False(midiSource.IsStarted);
        }
        finally
        {
            provider.Stop();
        }
    }

    [Fact]
    public void Win32HotkeyConflictChecker_SkipsNonKeyboardTriggersCleanly()
    {
        var checker = new Win32HotkeyConflictChecker();
        var report = checker.Check(new[]
        {
            HotkeyParser.Parse("MouseX1"),
            HotkeyParser.Parse("Ctrl+MouseX2"),
            HotkeyParser.Parse("GamepadLBRB"),
            HotkeyParser.Parse("MidiNote60"),
            HotkeyParser.Parse("MidiCC64"),
        });

        Assert.Empty(report.Conflicts);
    }

    [Fact]
    public void HotkeyCaptureBox_CapturesMouseSideButtonsGamepadAndMidiTriggers()
    {
        StaTestRunner.Run(() =>
        {
            using var box = new HotkeyCaptureBox(enableHardwareCapture: false);

            // Capture standalone MouseX1
            box.SetRecording(true);
            Assert.True(box.HandleCaptureMouseDown(MouseButtons.XButton1, HotkeyModifiers.None));
            Assert.False(box.IsRecording);
            Assert.Equal("MouseX1", box.HotkeyText);

            // Capture Ctrl+MouseX2
            box.SetRecording(true);
            Assert.True(box.HandleCaptureMouseDown(MouseButtons.XButton2, HotkeyModifiers.Control));
            Assert.False(box.IsRecording);
            Assert.Equal("Ctrl+MouseX2", box.HotkeyText);

            // Left mouse click stays ignored for capture
            box.SetRecording(true);
            Assert.False(box.HandleCaptureMouseDown(MouseButtons.Left, HotkeyModifiers.None));
            Assert.True(box.IsRecording);

            // Capture Gamepad and MIDI external keys
            Assert.True(box.HandleCaptureExternalTrigger(HotkeyKey.GamepadLBRB));
            Assert.False(box.IsRecording);
            Assert.Equal("GamepadLBRB", box.HotkeyText);

            box.SetRecording(true);
            Assert.True(box.HandleCaptureExternalTrigger(HotkeyKey.MidiNote60));
            Assert.False(box.IsRecording);
            Assert.Equal("MidiNote60", box.HotkeyText);
        });
    }

    private sealed class FakeXInputSource : IXInputSource
    {
        private readonly bool[] connected = new bool[4];
        private readonly ushort[] buttons = new ushort[4];

        public void SetConnected(int slot, ushort buttons)
        {
            connected[slot] = true;
            this.buttons[slot] = buttons;
        }

        public bool TryGetButtons(int userIndex, out ushort buttons)
        {
            if (userIndex is >= 0 and <= 3 && connected[userIndex])
            {
                buttons = this.buttons[userIndex];
                return true;
            }

            buttons = 0;
            return false;
        }
    }

    private sealed class FakeMidiInputSource : IMidiInputSource
    {
        private Action<int, uint>? callback;

        public int StartCount { get; private set; }

        public bool IsStarted { get; private set; }

        public bool Start(Action<int, uint> onShortMessage, Action<string> diagnostics)
        {
            StartCount++;
            callback = onShortMessage;
            IsStarted = true;
            return true;
        }

        public void Stop()
        {
            IsStarted = false;
            callback = null;
        }

        public void Emit(int deviceIndex, uint shortMessage) =>
            callback?.Invoke(deviceIndex, shortMessage);

        public void Dispose() => Stop();
    }
}
