using System.Collections.ObjectModel;
using DeviceControl.App.Windows.Hotkeys;
using DeviceControl.Core.Hotkeys;
using Xunit;

namespace DeviceControl.Integration.Windows.Hotkeys;

public sealed class RawInputHotkeyProviderTests
{
    [Fact]
    public void StartAndStop_AreIdempotent()
    {
        using var provider = TestHotkeyProvider.Create(new TestPhysicalKeyboard());

        Assert.False(provider.IsRunning);

        provider.Start();
        Assert.True(provider.IsRunning);

        provider.Start();
        Assert.True(provider.IsRunning);

        provider.Stop();
        Assert.False(provider.IsRunning);

        provider.Stop();
        Assert.False(provider.IsRunning);

        // A restart proves the message-loop thread really ended.
        provider.Start();
        Assert.True(provider.IsRunning);
        provider.Stop();
        Assert.False(provider.IsRunning);
    }

    [Fact]
    public void Stop_DestroysTheListenerWindow()
    {
        using var provider = TestHotkeyProvider.Create(new TestPhysicalKeyboard());

        provider.Start();
        var handle = provider.WindowHandle;
        Assert.NotEqual(IntPtr.Zero, handle);
        Assert.True(Win32.IsWindow(handle));

        provider.Stop();

        Assert.False(Win32.IsWindow(handle));
        Assert.Equal(IntPtr.Zero, provider.WindowHandle);
    }

    [Fact]
    public void Pressed_FiresForBoundCombo()
    {
        var keyboard = new TestPhysicalKeyboard();
        using var provider = TestHotkeyProvider.Create(keyboard);
        var events = new List<HotkeyPressedEventArgs>();
        provider.Pressed += (_, args) => events.Add(args);
        provider.SetBindings(new[] { new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle") });

        PressCtrlAlt(provider, keyboard);
        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));

        var pressed = Assert.Single(events);
        Assert.Equal(HotkeyParser.Parse("Ctrl+Alt+M"), pressed.Combo);
        Assert.Equal("mic.toggle", pressed.ActionId);
    }

    [Fact]
    public void Pressed_DoesNotFireWithoutTheModifier()
    {
        using var provider = TestHotkeyProvider.Create(new TestPhysicalKeyboard());
        var fired = 0;
        provider.Pressed += (_, _) => fired++;
        provider.SetBindings(new[] { new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle") });

        Assert.False(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));
        Assert.Equal(0, fired);

        provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: false));
        provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkControl, 0x1D, keyDown: true));
        Assert.False(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));
        Assert.Equal(0, fired);
    }

    [Fact]
    public void Pressed_FiresForBareF13WithoutModifier()
    {
        using var provider = TestHotkeyProvider.Create(new TestPhysicalKeyboard());
        var events = new List<HotkeyPressedEventArgs>();
        provider.Pressed += (_, args) => events.Add(args);
        provider.SetBindings(new[] { new HotkeyBinding(HotkeyParser.Parse("F13"), "panic.all") });

        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkF13, 0x64, keyDown: true)));

        var pressed = Assert.Single(events);
        Assert.Equal(HotkeyParser.Parse("F13"), pressed.Combo);
        Assert.Equal("panic.all", pressed.ActionId);
    }

    [Fact]
    public void RepeatedMakeEvents_FireOnceUntilTheKeyIsReleased()
    {
        var keyboard = new TestPhysicalKeyboard();
        using var provider = TestHotkeyProvider.Create(keyboard);
        var fired = 0;
        provider.Pressed += (_, _) => fired++;
        provider.SetBindings(new[] { new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle") });

        PressCtrlAlt(provider, keyboard);

        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));
        Assert.False(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));
        Assert.Equal(1, fired);

        provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: false));
        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));
        Assert.Equal(2, fired);
    }

    [Fact]
    public void SetBindings_ReplacesTheActiveSetSoAStaleBindingCannotFire()
    {
        var keyboard = new TestPhysicalKeyboard();
        using var provider = TestHotkeyProvider.Create(keyboard);
        var events = new List<HotkeyPressedEventArgs>();
        provider.Pressed += (_, args) => events.Add(args);
        provider.SetBindings(new[] { new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle") });

        PressCtrlAlt(provider, keyboard);
        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));
        Assert.Single(events);

        provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: false));

        provider.SetBindings(new[] { new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+C"), "camera.toggle") });

        // The old binding must be gone immediately; modifiers are still physically held.
        Assert.False(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));
        Assert.Single(events);

        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkC, 0x2E, keyDown: true)));
        Assert.Equal(2, events.Count);
        Assert.Equal("camera.toggle", events[1].ActionId);
        Assert.Equal(HotkeyParser.Parse("Ctrl+Alt+C"), events[1].Combo);
    }

    [Fact]
    public void Bindings_ReturnsTheActiveSetInOrder()
    {
        using var provider = TestHotkeyProvider.Create(new TestPhysicalKeyboard());
        var first = new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle");
        var second = new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+C"), "camera.toggle");

        provider.SetBindings(new[] { first, second });

        Assert.Equal(new[] { first, second }, provider.Bindings);
    }

    [Fact]
    public void Bindings_IsAReadOnlySnapshot()
    {
        using var provider = TestHotkeyProvider.Create(new TestPhysicalKeyboard());
        var binding = new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle");
        var other = new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+C"), "camera.toggle");
        provider.SetBindings(new[] { binding });

        var bindings = provider.Bindings;

        Assert.IsType<ReadOnlyCollection<HotkeyBinding>>(bindings);
        Assert.Throws<NotSupportedException>(() => ((IList<HotkeyBinding>)bindings)[0] = other);
        Assert.Same(binding, Assert.Single(provider.Bindings));
    }

    [Fact]
    public void SetBindings_RejectsDuplicateAndInvalidBindings()
    {
        using var provider = TestHotkeyProvider.Create(new TestPhysicalKeyboard());
        var combo = HotkeyParser.Parse("Ctrl+Alt+M");

        Assert.Throws<ArgumentException>(() =>
            provider.SetBindings(new[]
            {
                new HotkeyBinding(combo, "mic.toggle"),
                new HotkeyBinding(combo, "camera.toggle"),
            }));

        Assert.Throws<ArgumentException>(() =>
            provider.SetBindings(new[] { new HotkeyBinding(combo, " ") }));

        Assert.Throws<ArgumentException>(() =>
            provider.SetBindings(new[]
            {
                new HotkeyBinding(new HotkeyCombo(HotkeyModifiers.None, HotkeyKey.F12), "mic.toggle"),
            }));
    }

    [Fact]
    public void ProcessRawInputBuffer_IgnoresUnknownKeysAndNonKeyboardInput()
    {
        var keyboard = new TestPhysicalKeyboard();
        using var provider = TestHotkeyProvider.Create(keyboard);
        var fired = 0;
        provider.Pressed += (_, _) => fired++;
        provider.SetBindings(new[] { new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle") });
        PressCtrlAlt(provider, keyboard);

        Assert.False(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(0xE8, 0x00, keyDown: true)));
        Assert.False(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true, type: 0)));
        Assert.Equal(0, fired);
    }

    [Fact]
    public void LatchedModifiers_DoNotFireAfterAMissedBreak()
    {
        var keyboard = new TestPhysicalKeyboard();
        using var provider = TestHotkeyProvider.Create(keyboard);
        var fired = 0;
        provider.Pressed += (_, _) => fired++;
        provider.SetBindings(new[] { new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle") });

        // Make codes for Ctrl and Alt arrive, but their break events never do: Ctrl+Alt+Del,
        // Win+L, UAC, an RDP reconnect or a keyboard unplug all leave the tracked set latched.
        provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkControl, 0x1D, keyDown: true));
        provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkAlt, 0x38, keyDown: true));

        // The physical keyboard reports both modifiers up, so a plain M must not mute the mic.
        Assert.False(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));
        Assert.Equal(0, fired);
    }

    [Fact]
    public void Modifiers_AreReadFromThePhysicalKeyboardWhenTheMakeEventWasMissed()
    {
        var keyboard = new TestPhysicalKeyboard();
        keyboard.Hold(TestRawInput.VkControl, TestRawInput.VkAlt);
        using var provider = TestHotkeyProvider.Create(keyboard);
        var events = new List<HotkeyPressedEventArgs>();
        provider.Pressed += (_, args) => events.Add(args);
        provider.SetBindings(new[] { new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle") });

        // No raw modifier events at all; the physical state alone must satisfy the binding.
        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));

        var pressed = Assert.Single(events);
        Assert.Equal(HotkeyParser.Parse("Ctrl+Alt+M"), pressed.Combo);
        Assert.Equal("mic.toggle", pressed.ActionId);
    }

    [Fact]
    public void TrackedModifiers_SelfHealAfterAMissedBreak()
    {
        var keyboard = new TestPhysicalKeyboard();
        using var provider = TestHotkeyProvider.Create(keyboard);
        var fired = 0;
        provider.Pressed += (_, _) => fired++;
        provider.SetBindings(new[] { new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle") });

        provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkControl, 0x1D, keyDown: true));
        provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkAlt, 0x38, keyDown: true));

        // The stale entries are pruned even though no break events ever arrived...
        provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true));
        provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: false));
        Assert.Equal(0, fired);

        // ...and a genuinely held Ctrl+Alt still matches afterwards.
        keyboard.Hold(TestRawInput.VkControl, TestRawInput.VkAlt);
        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));
        Assert.Equal(1, fired);
    }

    [Fact]
    public void Stop_FromInsideThePressedHandler_IgnoresLaterInputAndAllowsRestart()
    {
        var keyboard = new TestPhysicalKeyboard();
        keyboard.Hold(TestRawInput.VkControl, TestRawInput.VkAlt);
        using var provider = TestHotkeyProvider.Create(keyboard);
        var fired = 0;

        EventHandler<HotkeyPressedEventArgs>? handler = (_, _) =>
        {
            fired++;
            provider.Stop();
        };

        provider.SetBindings(new[] { new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle") });
        provider.Pressed += handler;
        provider.Start();
        Assert.True(provider.IsRunning);

        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));
        Assert.Equal(1, fired);
        Assert.False(provider.IsRunning);

        // Delivered after "stopped": a queued WM_INPUT must not raise Pressed again.
        Assert.False(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: false)));
        Assert.False(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));
        Assert.Equal(1, fired);

        provider.Pressed -= handler;
        provider.Pressed += (_, _) => fired++;

        // A later start must work and decode again.
        provider.Start();
        Assert.True(provider.IsRunning);
        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));
        Assert.Equal(2, fired);
        provider.Stop();
    }

    [Fact]
    public void Stop_IsBestEffortWhenTheJoinTimesOut()
    {
        var keyboard = new TestPhysicalKeyboard();
        var provider = TestHotkeyProvider.Create(
            keyboard,
            stopTimeout: TimeSpan.FromMilliseconds(1),
            joinListener: static (_, _) => false);

        try
        {
            provider.Start();
            Assert.True(provider.IsRunning);

            // Simulates a listener that is still alive when the stop timeout elapses.
            provider.Stop();
            Assert.False(provider.IsRunning);

            // Neither a second Stop() nor Dispose() may throw or re-report the timeout.
            provider.Stop();
            Assert.False(provider.IsRunning);
            provider.Dispose();
        }
        finally
        {
            provider.Dispose();
        }
    }

    private static void PressCtrlAlt(RawInputHotkeyProvider provider, TestPhysicalKeyboard keyboard)
    {
        provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkControl, 0x1D, keyDown: true));
        provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkAlt, 0x38, keyDown: true));
        keyboard.Hold(TestRawInput.VkControl, TestRawInput.VkAlt);
    }

    [Fact]
    public void Pressed_DistinguishesNumpadKeysFromTopRowDigits()
    {
        var keyboard = new TestPhysicalKeyboard();
        using var provider = TestHotkeyProvider.Create(keyboard);
        var events = new List<HotkeyPressedEventArgs>();
        provider.Pressed += (_, args) => events.Add(args);
        provider.SetBindings(new[]
        {
            new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+1"), "audio.digit"),
            new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+Num1"), "audio.numpad"),
            new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+NumAdd"), "screen.toggle"),
        });

        PressCtrlAlt(provider, keyboard);
        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkNumpad1, 0x4F, keyDown: true)));
        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkNumAdd, 0x4E, keyDown: true)));
        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkDigit1, 0x02, keyDown: true)));

        Assert.Equal(3, events.Count);
        Assert.Equal("audio.numpad", events[0].ActionId);
        Assert.Equal(HotkeyKey.Num1, events[0].Combo.Key);
        Assert.Equal("screen.toggle", events[1].ActionId);
        Assert.Equal(HotkeyKey.NumAdd, events[1].Combo.Key);
        Assert.Equal("audio.digit", events[2].ActionId);
        Assert.Equal(HotkeyKey.Digit1, events[2].Combo.Key);
    }

    [Fact]
    public void Pressed_LogsSubscriberExceptionAndContinuesDeliveringSubsequentHotkeys()
    {
        var keyboard = new TestPhysicalKeyboard();
        var logs = new List<string>();
        using var provider = TestHotkeyProvider.Create(keyboard, diagnostics: logs.Add);
        var delivered = new List<string>();

        provider.Pressed += (_, args) =>
        {
            if (args.ActionId == "mic.toggle")
            {
                throw new InvalidOperationException("simulated subscriber failure");
            }

            delivered.Add(args.ActionId ?? string.Empty);
        };

        provider.SetBindings(new[]
        {
            new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+M"), "mic.toggle"),
            new HotkeyBinding(HotkeyParser.Parse("Ctrl+Alt+C"), "camera.toggle"),
        });

        PressCtrlAlt(provider, keyboard);
        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkM, 0x32, keyDown: true)));
        Assert.True(provider.ProcessRawInputBuffer(TestRawInput.Keyboard(TestRawInput.VkC, 0x2E, keyDown: true)));

        var diagnostic = Assert.Single(logs);
        Assert.Contains("mic.toggle", diagnostic, StringComparison.Ordinal);
        Assert.Contains("simulated subscriber failure", diagnostic, StringComparison.Ordinal);
        Assert.Equal(new[] { "camera.toggle" }, delivered);
    }
}
