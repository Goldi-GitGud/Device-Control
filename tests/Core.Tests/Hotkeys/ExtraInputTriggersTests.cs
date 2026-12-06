using DeviceControl.Core.Hotkeys;
using Xunit;

namespace DeviceControl.Core.Tests.Hotkeys;

public sealed class ExtraInputTriggersTests
{
    [Theory]
    [InlineData("MouseX1", HotkeyModifiers.None, HotkeyKey.MouseX1, "MouseX1")]
    [InlineData("MouseBack", HotkeyModifiers.None, HotkeyKey.MouseX1, "MouseX1")]
    [InlineData("xbutton1", HotkeyModifiers.None, HotkeyKey.MouseX1, "MouseX1")]
    [InlineData("MouseX2", HotkeyModifiers.None, HotkeyKey.MouseX2, "MouseX2")]
    [InlineData("MouseForward", HotkeyModifiers.None, HotkeyKey.MouseX2, "MouseX2")]
    [InlineData("XButton2", HotkeyModifiers.None, HotkeyKey.MouseX2, "MouseX2")]
    [InlineData("MouseMiddle", HotkeyModifiers.None, HotkeyKey.MouseMiddle, "MouseMiddle")]
    [InlineData("mbutton", HotkeyModifiers.None, HotkeyKey.MouseMiddle, "MouseMiddle")]
    [InlineData("Ctrl+MouseX1", HotkeyModifiers.Control, HotkeyKey.MouseX1, "Ctrl+MouseX1")]
    [InlineData("Ctrl+Shift+MouseX2", HotkeyModifiers.Control | HotkeyModifiers.Shift, HotkeyKey.MouseX2, "Ctrl+Shift+MouseX2")]
    public void MouseTriggers_ParseFormatAndValidateCleanly(
        string text,
        HotkeyModifiers expectedModifiers,
        HotkeyKey expectedKey,
        string expectedDisplay)
    {
        Assert.True(HotkeyParser.TryParse(text, out var combo, out var error), error);
        Assert.Equal(HotkeyTriggerKind.Mouse, combo.Kind);
        Assert.True(combo.IsMouseButton);
        Assert.False(combo.IsGamepadButton);
        Assert.False(combo.IsMidiTrigger);
        Assert.Equal(expectedModifiers, combo.Modifiers);
        Assert.Equal(expectedKey, combo.Key);
        Assert.Equal(expectedDisplay, combo.Display);
        Assert.True(combo.IsValid);
    }

    [Theory]
    [InlineData("GamepadA", HotkeyKey.GamepadA)]
    [InlineData("GamepadB", HotkeyKey.GamepadB)]
    [InlineData("GamepadX", HotkeyKey.GamepadX)]
    [InlineData("GamepadY", HotkeyKey.GamepadY)]
    [InlineData("GamepadLB", HotkeyKey.GamepadLB)]
    [InlineData("GamepadLeftShoulder", HotkeyKey.GamepadLB)]
    [InlineData("GamepadRB", HotkeyKey.GamepadRB)]
    [InlineData("GamepadRightShoulder", HotkeyKey.GamepadRB)]
    [InlineData("GamepadBack", HotkeyKey.GamepadBack)]
    [InlineData("GamepadView", HotkeyKey.GamepadBack)]
    [InlineData("GamepadStart", HotkeyKey.GamepadStart)]
    [InlineData("GamepadMenu", HotkeyKey.GamepadStart)]
    [InlineData("GamepadL3", HotkeyKey.GamepadL3)]
    [InlineData("GamepadLeftStick", HotkeyKey.GamepadL3)]
    [InlineData("GamepadR3", HotkeyKey.GamepadR3)]
    [InlineData("GamepadRightStick", HotkeyKey.GamepadR3)]
    [InlineData("GamepadUp", HotkeyKey.GamepadUp)]
    [InlineData("GamepadDPadUp", HotkeyKey.GamepadUp)]
    [InlineData("GamepadDown", HotkeyKey.GamepadDown)]
    [InlineData("GamepadLeft", HotkeyKey.GamepadLeft)]
    [InlineData("GamepadRight", HotkeyKey.GamepadRight)]
    [InlineData("GamepadLBRB", HotkeyKey.GamepadLBRB)]
    [InlineData("GamepadBackStart", HotkeyKey.GamepadBackStart)]
    [InlineData("GamepadL3R3", HotkeyKey.GamepadL3R3)]
    public void GamepadTriggers_ParseAndValidateCleanly(string text, HotkeyKey expectedKey)
    {
        Assert.True(HotkeyParser.TryParse(text, out var combo, out var error), error);
        Assert.Equal(HotkeyTriggerKind.Gamepad, combo.Kind);
        Assert.True(combo.IsGamepadButton);
        Assert.Equal(expectedKey, combo.Key);
        Assert.Equal(HotkeyModifiers.None, combo.Modifiers);
        Assert.True(combo.IsValid);
    }

    [Theory]
    [InlineData("MidiNote0", HotkeyKey.MidiNote0)]
    [InlineData("midinote60", HotkeyKey.MidiNote60)]
    [InlineData("MidiNote127", HotkeyKey.MidiNote127)]
    [InlineData("MidiCC0", HotkeyKey.MidiCC0)]
    [InlineData("midicc64", HotkeyKey.MidiCC64)]
    [InlineData("MidiCC127", HotkeyKey.MidiCC127)]
    public void MidiTriggers_ParseAndValidateCleanly(string text, HotkeyKey expectedKey)
    {
        Assert.True(HotkeyParser.TryParse(text, out var combo, out var error), error);
        Assert.Equal(HotkeyTriggerKind.Midi, combo.Kind);
        Assert.True(combo.IsMidiTrigger);
        Assert.Equal(expectedKey, combo.Key);
        Assert.Equal(HotkeyModifiers.None, combo.Modifiers);
        Assert.True(combo.IsValid);
    }

    [Theory]
    [InlineData("Ctrl+GamepadA")]
    [InlineData("Alt+GamepadLBRB")]
    [InlineData("Shift+MidiNote60")]
    [InlineData("Win+MidiCC64")]
    public void GamepadAndMidiTriggers_RejectKeyboardModifiers(string text)
    {
        Assert.False(HotkeyParser.TryParse(text, out _, out var error));
        Assert.Contains("does not support keyboard modifiers", error, StringComparison.OrdinalIgnoreCase);
    }
}
