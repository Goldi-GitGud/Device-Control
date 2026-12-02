using System.ComponentModel;
using DeviceControl.App.Windows.Hotkeys;
using DeviceControl.Core.Hotkeys;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

public sealed class HotkeyCaptureBox : UserControl
{
    private readonly CaptureTextBox textBox;
    private readonly Button recordButton;

    private bool isRecording;
    private bool programmaticTextChange;
    private bool leftWinDown;
    private bool rightWinDown;
    private string preRecordText = string.Empty;
    private string? lastCaptureError;

    public HotkeyCaptureBox()
    {
        SuspendLayout();

        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = new Padding(0);
        Padding = new Padding(0);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        textBox = new CaptureTextBox(this)
        {
            Dock = DockStyle.Fill,
            MinimumSize = new Size(160, 0),
            PlaceholderText = "Type or record (e.g. Ctrl+Alt+M, F13)",
            AccessibleName = "Hotkey input",
            TabIndex = 0,
            Margin = new Padding(0, 0, 6, 0),
        };
        textBox.TextChanged += OnInnerTextChanged;
        textBox.Leave += OnInnerControlLeave;

        recordButton = new Button
        {
            Text = "Record",
            AccessibleName = "Record hotkey",
            AutoSize = true,
            MinimumSize = new Size(76, 26),
            TabIndex = 1,
            Margin = new Padding(0),
        };
        recordButton.Click += OnRecordButtonClicked;
        recordButton.Leave += OnInnerControlLeave;

        layout.Controls.Add(textBox, 0, 0);
        layout.Controls.Add(recordButton, 1, 0);
        Controls.Add(layout);

        ResumeLayout(performLayout: true);
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsRecording => isRecording;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string HotkeyText
    {
        get => textBox.Text;
        set
        {
            var normalized = value ?? string.Empty;
            var wasRecording = isRecording;
            if (wasRecording)
            {
                isRecording = false;
                leftWinDown = false;
                rightWinDown = false;
                UpdateRecordButtonIdle();
            }

            var textChanged = !string.Equals(textBox.Text, normalized, StringComparison.Ordinal);
            if (textChanged)
            {
                SetTextProgrammatically(normalized);
            }

            SetCaptureError(null);

            if (wasRecording)
            {
                RecordingChanged?.Invoke(this, EventArgs.Empty);
            }

            if (textChanged)
            {
                HotkeyTextChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string? LastCaptureError => lastCaptureError;

    public event EventHandler? HotkeyTextChanged;

    public event EventHandler? RecordingChanged;

    public event EventHandler? CaptureErrorChanged;

    public void SetRecording(bool recording)
    {
        if (recording == isRecording)
        {
            return;
        }

        if (recording)
        {
            preRecordText = textBox.Text;
            isRecording = true;
            leftWinDown = false;
            rightWinDown = false;
            SetCaptureError(null);
            recordButton.Text = "Cancel";
            recordButton.AccessibleName = "Cancel hotkey recording";
            if (CanFocus && textBox.CanFocus)
            {
                textBox.Focus();
            }

            RecordingChanged?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            DisarmRecording(restorePriorText: true);
        }
    }

    public bool TryGetCombo(out HotkeyCombo combo, out string? error) =>
        HotkeyParser.TryParse(HotkeyText, out combo, out error);

    public bool HandleCaptureKeyDown(Keys keyData, HotkeyModifiers extraModifiers = HotkeyModifiers.None)
    {
        if (!isRecording)
        {
            return false;
        }

        var virtualKey = (int)(keyData & Keys.KeyCode);
        UpdateTrackedWinKey(virtualKey, isDown: true);

        var combinedExtra = extraModifiers | CurrentTrackedWinModifiers();
        var result = HotkeyCaptureDecoder.ProcessKeyDown(keyData, isRecording: true, combinedExtra);

        switch (result.Kind)
        {
            case HotkeyCaptureOutcomeKind.PendingModifiers:
                SetCaptureError(null);
                SetTextProgrammatically(result.DisplayText ?? string.Empty);
                return true;

            case HotkeyCaptureOutcomeKind.Captured:
                SetCaptureError(null);
                isRecording = false;
                leftWinDown = false;
                rightWinDown = false;
                UpdateRecordButtonIdle();
                SetTextProgrammatically(result.DisplayText ?? string.Empty);
                RecordingChanged?.Invoke(this, EventArgs.Empty);
                HotkeyTextChanged?.Invoke(this, EventArgs.Empty);
                return true;

            case HotkeyCaptureOutcomeKind.Cleared:
                SetCaptureError(null);
                isRecording = false;
                leftWinDown = false;
                rightWinDown = false;
                UpdateRecordButtonIdle();
                SetTextProgrammatically(string.Empty);
                RecordingChanged?.Invoke(this, EventArgs.Empty);
                HotkeyTextChanged?.Invoke(this, EventArgs.Empty);
                return true;

            case HotkeyCaptureOutcomeKind.Cancelled:
                DisarmRecording(restorePriorText: true);
                return true;

            case HotkeyCaptureOutcomeKind.Invalid:
                SetCaptureError(result.ErrorMessage);
                SetTextProgrammatically(preRecordText);
                return true;

            default:
                return false;
        }
    }

    public void HandleCaptureKeyUp(Keys keyData)
    {
        if (!isRecording)
        {
            return;
        }

        var virtualKey = (int)(keyData & Keys.KeyCode);
        UpdateTrackedWinKey(virtualKey, isDown: false);

        if (!VirtualKeys.TryMapModifier(virtualKey, out _))
        {
            return;
        }

        var remaining = CurrentTrackedWinModifiers();
        var heldFromWinForms = HotkeyCaptureDecoder.ModifiersFromWinForms(ModifierKeys);
        if (VirtualKeys.TryMapModifier(virtualKey, out var releasedModifier))
        {
            heldFromWinForms &= ~releasedModifier;
        }

        remaining |= heldFromWinForms;
        SetTextProgrammatically(
            remaining != HotkeyModifiers.None
                ? HotkeyCaptureDecoder.FormatPendingModifiers(remaining)
                : preRecordText);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            textBox.TextChanged -= OnInnerTextChanged;
            textBox.Leave -= OnInnerControlLeave;
            recordButton.Click -= OnRecordButtonClicked;
            recordButton.Leave -= OnInnerControlLeave;
        }

        base.Dispose(disposing);
    }

    private void OnRecordButtonClicked(object? sender, EventArgs e) => SetRecording(!isRecording);

    private void OnInnerControlLeave(object? sender, EventArgs e)
    {
        if (isRecording && !ContainsFocus)
        {
            DisarmRecording(restorePriorText: true);
        }
    }

    private void OnInnerTextChanged(object? sender, EventArgs e)
    {
        if (programmaticTextChange || isRecording)
        {
            return;
        }

        SetCaptureError(null);
        HotkeyTextChanged?.Invoke(this, EventArgs.Empty);
    }

    private void DisarmRecording(bool restorePriorText)
    {
        if (!isRecording)
        {
            return;
        }

        isRecording = false;
        leftWinDown = false;
        rightWinDown = false;
        SetCaptureError(null);
        UpdateRecordButtonIdle();

        if (restorePriorText)
        {
            SetTextProgrammatically(preRecordText);
        }

        RecordingChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateRecordButtonIdle()
    {
        recordButton.Text = "Record";
        recordButton.AccessibleName = "Record hotkey";
    }

    private void SetTextProgrammatically(string text)
    {
        if (string.Equals(textBox.Text, text, StringComparison.Ordinal))
        {
            return;
        }

        programmaticTextChange = true;
        try
        {
            textBox.Text = text;
            textBox.SelectionStart = textBox.TextLength;
        }
        finally
        {
            programmaticTextChange = false;
        }
    }

    private void SetCaptureError(string? error)
    {
        if (string.Equals(lastCaptureError, error, StringComparison.Ordinal))
        {
            return;
        }

        lastCaptureError = error;
        CaptureErrorChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateTrackedWinKey(int virtualKey, bool isDown)
    {
        if (virtualKey == 0x5B)
        {
            leftWinDown = isDown;
        }
        else if (virtualKey == 0x5C)
        {
            rightWinDown = isDown;
        }
    }

    private HotkeyModifiers CurrentTrackedWinModifiers() =>
        (leftWinDown || rightWinDown) ? HotkeyModifiers.Win : HotkeyModifiers.None;

    private sealed class CaptureTextBox : TextBox
    {
        private readonly HotkeyCaptureBox owner;

        public CaptureTextBox(HotkeyCaptureBox owner)
        {
            this.owner = owner;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (owner.IsRecording)
            {
                if (owner.HandleCaptureKeyDown(keyData))
                {
                    return true;
                }
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (owner.IsRecording && owner.HandleCaptureKeyDown(e.KeyData))
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            base.OnKeyDown(e);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (owner.IsRecording)
            {
                e.Handled = true;
                return;
            }

            base.OnKeyPress(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (owner.IsRecording)
            {
                owner.HandleCaptureKeyUp(e.KeyData);
                e.Handled = true;
                return;
            }

            base.OnKeyUp(e);
        }
    }
}
