using System.Windows.Forms;
using DeviceControl.App.Windows.Ui.Shortcuts;
using DeviceControl.Core.Hotkeys;
using Xunit;

namespace DeviceControl.Integration.Windows.Ui.Shortcuts;

public sealed class HotkeyCaptureTests
{
    [Fact]
    public void Decoder_WhenNotRecording_IgnoresAllKeystrokes()
    {
        var letter = HotkeyCaptureDecoder.ProcessKeyDown(Keys.M, isRecording: false);
        var combo = HotkeyCaptureDecoder.ProcessKeyDown(Keys.Control | Keys.Alt | Keys.M, isRecording: false);
        var f13 = HotkeyCaptureDecoder.ProcessKeyDown(Keys.F13, isRecording: false);
        var esc = HotkeyCaptureDecoder.ProcessKeyDown(Keys.Escape, isRecording: false);

        Assert.Equal(HotkeyCaptureOutcomeKind.Ignored, letter.Kind);
        Assert.Equal(HotkeyCaptureOutcomeKind.Ignored, combo.Kind);
        Assert.Equal(HotkeyCaptureOutcomeKind.Ignored, f13.Kind);
        Assert.Equal(HotkeyCaptureOutcomeKind.Ignored, esc.Kind);
    }

    [Fact]
    public void Decoder_WhileRecording_CapturesModifiersPlusKeyAndStandaloneF13ToF24()
    {
        var ctrlAltM = HotkeyCaptureDecoder.ProcessKeyDown(
            Keys.Control | Keys.Alt | Keys.M,
            isRecording: true);

        Assert.Equal(HotkeyCaptureOutcomeKind.Captured, ctrlAltM.Kind);
        Assert.True(ctrlAltM.ShouldStopRecording);
        Assert.Equal(new HotkeyCombo(HotkeyModifiers.Control | HotkeyModifiers.Alt, HotkeyKey.M), ctrlAltM.Combo);
        Assert.Equal("Ctrl+Alt+M", ctrlAltM.DisplayText);

        var ctrlAltNum1 = HotkeyCaptureDecoder.ProcessKeyDown(
            Keys.Control | Keys.Alt | Keys.NumPad1,
            isRecording: true);

        Assert.Equal(HotkeyCaptureOutcomeKind.Captured, ctrlAltNum1.Kind);
        Assert.Equal(new HotkeyCombo(HotkeyModifiers.Control | HotkeyModifiers.Alt, HotkeyKey.Num1), ctrlAltNum1.Combo);
        Assert.Equal("Ctrl+Alt+Num1", ctrlAltNum1.DisplayText);

        var winShiftF24 = HotkeyCaptureDecoder.ProcessKeyDown(
            Keys.Shift | Keys.F24,
            isRecording: true,
            extraModifiers: HotkeyModifiers.Win);

        Assert.Equal(HotkeyCaptureOutcomeKind.Captured, winShiftF24.Kind);
        Assert.Equal(new HotkeyCombo(HotkeyModifiers.Win | HotkeyModifiers.Shift, HotkeyKey.F24), winShiftF24.Combo);
        Assert.Equal("Win+Shift+F24", winShiftF24.DisplayText);

        for (var offset = 0; offset < 12; offset++)
        {
            var keysF = Keys.F13 + offset;
            var result = HotkeyCaptureDecoder.ProcessKeyDown(keysF, isRecording: true);
            Assert.Equal(HotkeyCaptureOutcomeKind.Captured, result.Kind);
            Assert.Equal((HotkeyKey)((int)HotkeyKey.F13 + offset), result.Combo!.Value.Key);
            Assert.Equal(HotkeyModifiers.None, result.Combo!.Value.Modifiers);
            Assert.Equal($"F{13 + offset}", result.DisplayText);
        }
    }

    [Fact]
    public void Decoder_WhileRecording_ModifierOnlyDisplaysPendingWithoutFinalizing()
    {
        var ctrlOnly = HotkeyCaptureDecoder.ProcessKeyDown(Keys.Control | Keys.ControlKey, isRecording: true);
        Assert.Equal(HotkeyCaptureOutcomeKind.PendingModifiers, ctrlOnly.Kind);
        Assert.False(ctrlOnly.ShouldStopRecording);
        Assert.Null(ctrlOnly.Combo);
        Assert.Equal(HotkeyModifiers.Control, ctrlOnly.PendingModifiers);
        Assert.Equal("Ctrl+...", ctrlOnly.DisplayText);

        var winAltOnly = HotkeyCaptureDecoder.ProcessKeyDown(
            Keys.Alt | Keys.Menu,
            isRecording: true,
            extraModifiers: HotkeyModifiers.Win);
        Assert.Equal(HotkeyCaptureOutcomeKind.PendingModifiers, winAltOnly.Kind);
        Assert.False(winAltOnly.ShouldStopRecording);
        Assert.Null(winAltOnly.Combo);
        Assert.Equal(HotkeyModifiers.Win | HotkeyModifiers.Alt, winAltOnly.PendingModifiers);
        Assert.Equal("Win+Alt+...", winAltOnly.DisplayText);
    }

    [Fact]
    public void Decoder_WhileRecording_EscapeCancelsAndBackspaceOrDeleteClears()
    {
        var cancelled = HotkeyCaptureDecoder.ProcessKeyDown(Keys.Escape, isRecording: true);
        Assert.Equal(HotkeyCaptureOutcomeKind.Cancelled, cancelled.Kind);
        Assert.True(cancelled.ShouldStopRecording);
        Assert.Null(cancelled.Combo);

        var clearedBack = HotkeyCaptureDecoder.ProcessKeyDown(Keys.Back, isRecording: true);
        Assert.Equal(HotkeyCaptureOutcomeKind.Cleared, clearedBack.Kind);
        Assert.True(clearedBack.ShouldStopRecording);
        Assert.Equal(string.Empty, clearedBack.DisplayText);

        var clearedDel = HotkeyCaptureDecoder.ProcessKeyDown(Keys.Delete, isRecording: true);
        Assert.Equal(HotkeyCaptureOutcomeKind.Cleared, clearedDel.Kind);
        Assert.True(clearedDel.ShouldStopRecording);
        Assert.Equal(string.Empty, clearedDel.DisplayText);

        // Modified Delete/Backspace remains a valid captured combo rather than clearing.
        var ctrlDelete = HotkeyCaptureDecoder.ProcessKeyDown(Keys.Control | Keys.Delete, isRecording: true);
        Assert.Equal(HotkeyCaptureOutcomeKind.Captured, ctrlDelete.Kind);
        Assert.Equal("Ctrl+Delete", ctrlDelete.DisplayText);
    }

    [Fact]
    public void Decoder_WhileRecording_RejectsBareLetterOrF1ToF12WithoutMutating()
    {
        var bareM = HotkeyCaptureDecoder.ProcessKeyDown(Keys.M, isRecording: true);
        Assert.Equal(HotkeyCaptureOutcomeKind.Invalid, bareM.Kind);
        Assert.False(bareM.ShouldStopRecording);
        Assert.Null(bareM.Combo);
        Assert.NotNull(bareM.ErrorMessage);

        var bareF5 = HotkeyCaptureDecoder.ProcessKeyDown(Keys.F5, isRecording: true);
        Assert.Equal(HotkeyCaptureOutcomeKind.Invalid, bareF5.Kind);
        Assert.False(bareF5.ShouldStopRecording);
        Assert.Null(bareF5.Combo);
        Assert.NotNull(bareF5.ErrorMessage);
    }

    [Fact]
    public void CaptureBox_ArmedLifecycle_SupportsPendingModifiersEscapeCancelClearAndTyping()
    {
        StaTestRunner.Run(() =>
        {
            using var box = new HotkeyCaptureBox();
            box.HotkeyText = "Ctrl+Alt+M";

            // Non-recording typing is never hijacked.
            Assert.False(box.IsRecording);
            Assert.False(box.HandleCaptureKeyDown(Keys.Escape));
            Assert.False(box.HandleCaptureKeyDown(Keys.A));
            Assert.Equal("Ctrl+Alt+M", box.HotkeyText);

            // Arm via the Record toggle button.
            var recordButton = FindButton(box, "Record hotkey");
            recordButton.PerformClick();
            Assert.True(box.IsRecording);

            // Modifier-only shows pending preview without finalizing.
            Assert.True(box.HandleCaptureKeyDown(Keys.Control | Keys.ControlKey));
            Assert.True(box.IsRecording);
            Assert.Equal("Ctrl+...", box.HotkeyText);

            // Escape cancels recording and restores prior combo without mutation.
            Assert.True(box.HandleCaptureKeyDown(Keys.Escape));
            Assert.False(box.IsRecording);
            Assert.Equal("Ctrl+Alt+M", box.HotkeyText);

            // Re-arm and capture standalone F13.
            recordButton.PerformClick();
            Assert.True(box.IsRecording);
            Assert.True(box.HandleCaptureKeyDown(Keys.F13));
            Assert.False(box.IsRecording);
            Assert.Equal("F13", box.HotkeyText);
            Assert.True(box.TryGetCombo(out var f13Combo, out _));
            Assert.Equal(new HotkeyCombo(HotkeyModifiers.None, HotkeyKey.F13), f13Combo);

            // Re-arm and clear via Backspace.
            recordButton.PerformClick();
            Assert.True(box.HandleCaptureKeyDown(Keys.Back));
            Assert.False(box.IsRecording);
            Assert.Equal(string.Empty, box.HotkeyText);

            // Direct typing validates live via HotkeyParser.TryParse.
            var innerTextBox = FindControl<TextBox>(box, c => c.AccessibleName == "Hotkey input")!;
            innerTextBox.Text = "shift+win+f24";
            Assert.True(box.TryGetCombo(out var typedCombo, out var parseError));
            Assert.Null(parseError);
            Assert.Equal("Win+Shift+F24", typedCombo.Display);
        });
    }

    [Fact]
    public void CaptureBox_SettingHotkeyText_DisarmsRecordingClearsErrorAndFlushesPendingText()
    {
        StaTestRunner.Run(() =>
        {
            using var box = new HotkeyCaptureBox();
            var errorEvents = 0;
            var recordingEvents = 0;
            var textEvents = 0;
            string? observedTextDuringErrorChanged = null;
            string? observedTextDuringRecordingChanged = null;

            box.CaptureErrorChanged += (_, _) =>
            {
                errorEvents++;
                observedTextDuringErrorChanged = box.HotkeyText;
            };
            box.RecordingChanged += (_, _) =>
            {
                recordingEvents++;
                observedTextDuringRecordingChanged = box.HotkeyText;
            };
            box.HotkeyTextChanged += (_, _) => textEvents++;

            box.HotkeyText = "Ctrl+Alt+M";
            Assert.Equal(1, textEvents);

            // Arm recording, hold modifier, then trigger invalid bare key error.
            box.SetRecording(true);
            Assert.True(box.HandleCaptureKeyDown(Keys.Control | Keys.ControlKey));
            Assert.Equal("Ctrl+...", box.HotkeyText);
            Assert.True(box.HandleCaptureKeyDown(Keys.M));
            Assert.NotNull(box.LastCaptureError);
            Assert.True(box.HandleCaptureKeyDown(Keys.Control | Keys.ControlKey));
            Assert.Equal("Ctrl+...", box.HotkeyText);
            Assert.True(box.HandleCaptureKeyDown(Keys.M));
            Assert.NotNull(box.LastCaptureError);

            var errorsBeforeFlush = errorEvents;
            var recordingBeforeFlush = recordingEvents;
            var textsBeforeFlush = textEvents;

            // Flushing HotkeyText to empty disarms, clears LastCaptureError, and fires events with clean state.
            box.HotkeyText = string.Empty;

            Assert.False(box.IsRecording);
            Assert.Null(box.LastCaptureError);
            Assert.Equal(string.Empty, box.HotkeyText);
            Assert.True(errorEvents > errorsBeforeFlush);
            Assert.True(recordingEvents > recordingBeforeFlush);
            Assert.True(textEvents > textsBeforeFlush);
            Assert.Equal(string.Empty, observedTextDuringErrorChanged);
            Assert.Equal(string.Empty, observedTextDuringRecordingChanged);
        });
    }

    private static Button FindButton(Control root, string accessibleName)
    {
        var button = FindControl<Button>(root, c => c.AccessibleName == accessibleName);
        Assert.NotNull(button);
        return button!;
    }

    private static T? FindControl<T>(Control root, Func<T, bool> predicate) where T : Control
    {
        foreach (Control child in root.Controls)
        {
            if (child is T typed && predicate(typed))
            {
                return typed;
            }

            var nested = FindControl(child, predicate);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
