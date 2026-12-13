using System.ComponentModel;
using DeviceControl.App.Windows.Hotkeys;
using DeviceControl.Core.Hotkeys;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

public sealed class HotkeyCaptureBox : UserControl
{
    private const int WmContextMenu = 0x007B;
    private const int WmNcRButtonDown = 0x00A4;
    private const int WmNcRButtonUp = 0x00A5;
    private const int WmNcMButtonDown = 0x00A7;
    private const int WmNcMButtonUp = 0x00A8;
    private const int WmNcXButtonDown = 0x00AB;
    private const int WmNcXButtonUp = 0x00AC;
    private const int WmRButtonDown = 0x0204;
    private const int WmRButtonUp = 0x0205;
    private const int WmMButtonDown = 0x0207;
    private const int WmMButtonUp = 0x0208;
    private const int WmXButtonDown = 0x020B;
    private const int WmXButtonUp = 0x020C;
    private const int WmAppCommand = 0x0319;
    private const int PostCaptureReleaseWindowMs = 600;

    internal const string RightClickNotSupportedMessage =
        "Right-click cannot be bound as a shortcut. Use Middle-click or mouse side buttons (MouseX1 / MouseX2).";

    private readonly CaptureTextBox textBox;
    private readonly Button recordButton;

    private readonly bool enableHardwareCapture;
    private readonly Func<Keys> getModifierKeys;

    private MouseCaptureMessageFilter? mouseCaptureFilter;
    private long swallowMouseReleaseUntilTick;
    private XInputGamepadListener? captureGamepad;
    private WinMmMidiListener? captureMidi;
    private bool isRecording;
    private bool programmaticTextChange;
    private bool leftWinDown;
    private bool rightWinDown;
    private string preRecordText = string.Empty;
    private string? lastCaptureError;

    public HotkeyCaptureBox()
        : this(enableHardwareCapture: true)
    {
    }

    internal HotkeyCaptureBox(bool enableHardwareCapture, Func<Keys>? getModifierKeys = null)
    {
        this.enableHardwareCapture = enableHardwareCapture;
        this.getModifierKeys = getModifierKeys ?? (static () => ModifierKeys);
        SuspendLayout();

        AutoScaleMode = AutoScaleMode.Dpi;
        Margin = new Padding(0);
        Padding = new Padding(0);
        MinimumSize = new Size(180, 26);

        var layout = new RowPanel
        {
            Dock = DockStyle.Fill,
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        layout.SuspendLayout();

        textBox = new CaptureTextBox(this)
        {
            MinimumSize = new Size(96, 0),
            PlaceholderText = "Type or record (Ctrl+Alt+M, F13, MouseX1, GamepadLBRB, MidiNote60)",
            AccessibleName = "Hotkey input",
            TabIndex = 0,
            Margin = new Padding(0),
        };
        textBox.TextChanged += OnInnerTextChanged;
        textBox.Leave += OnInnerControlLeave;

        recordButton = new Button
        {
            Text = "Record",
            AccessibleName = "Record hotkey",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(68, 26),
            TabIndex = 1,
            Margin = new Padding(0),
        };
        recordButton.Click += OnRecordButtonClicked;
        recordButton.Leave += OnInnerControlLeave;

        layout.Controls.Add(textBox);
        layout.Controls.Add(recordButton);
        layout.SetFillWeight(textBox, 1f);
        Controls.Add(layout);

        Height = 26;
        layout.ResumeLayout(performLayout: false);
        ResumeLayout(performLayout: true);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var recPref = recordButton.GetPreferredSize(Size.Empty);
        var btnW = Math.Max(recordButton.MinimumSize.Width, recPref.Width);
        var btnH = Math.Max(recordButton.MinimumSize.Height, recPref.Height);
        var h = Math.Max(btnH, textBox.PreferredHeight);
        var minW = Math.Max(180, textBox.MinimumSize.Width + 6 + btnW);
        return new Size(proposedSize.Width > 0 ? Math.Max(minW, proposedSize.Width) : minW, h);
    }

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsRecording => isRecording;

    internal bool IsMouseCaptureFilterInstalled => mouseCaptureFilter is not null;

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string HotkeyText
    {
        get => textBox.Text;
        set
        {
            var normalized = value ?? string.Empty;
            var wasRecording = isRecording;
            swallowMouseReleaseUntilTick = 0;
            UninstallMouseCaptureFilter();
            if (wasRecording)
            {
                isRecording = false;
                leftWinDown = false;
                rightWinDown = false;
                StopCaptureListeners();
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
            swallowMouseReleaseUntilTick = 0;
            SetCaptureError(null);
            recordButton.Text = "Cancel";
            recordButton.AccessibleName = "Cancel hotkey recording";
            if (CanFocus && textBox.CanFocus)
            {
                textBox.Focus();
            }

            InstallMouseCaptureFilter();
            StartCaptureListeners();
            RecordingChanged?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            DisarmRecording(restorePriorText: true);
        }
    }

    public bool TryGetCombo(out HotkeyCombo combo, out string? error) =>
        HotkeyParser.TryParse(HotkeyText, out combo, out error);

    public bool HandleCaptureMouseDown(MouseButtons button, HotkeyModifiers modifiers = HotkeyModifiers.None)
    {
        if (!isRecording)
        {
            return false;
        }

        if (button == MouseButtons.Right)
        {
            SetCaptureError(RightClickNotSupportedMessage);
            SetTextProgrammatically(preRecordText);
            return true;
        }

        HotkeyKey? key = button switch
        {
            MouseButtons.Middle => HotkeyKey.MouseMiddle,
            MouseButtons.XButton1 => HotkeyKey.MouseX1,
            MouseButtons.XButton2 => HotkeyKey.MouseX2,
            _ => null,
        };

        if (key is null)
        {
            return false;
        }

        if (mouseCaptureFilter is not null)
        {
            swallowMouseReleaseUntilTick = Environment.TickCount64 + PostCaptureReleaseWindowMs;
        }

        return CommitCapturedCombo(new HotkeyCombo(modifiers, key.Value), keepMouseFilterForRelease: mouseCaptureFilter is not null);
    }

    internal bool PreFilterCaptureMessage(ref Message m)
    {
        if (IsDisposed)
        {
            swallowMouseReleaseUntilTick = 0;
            UninstallMouseCaptureFilter();
            return false;
        }

        if (isRecording)
        {
            if (m.Msg is WmRButtonDown or WmNcRButtonDown)
            {
                HandleCaptureMouseDown(MouseButtons.Right);
                return true;
            }

            if (m.Msg is WmRButtonUp or WmNcRButtonUp or WmContextMenu)
            {
                return true;
            }

            if (TryMapCaptureMouseDownButton(ref m, out var button))
            {
                HandleCaptureMouseDown(button, ReadCurrentCaptureModifiers());
                return true;
            }

            if (m.Msg == WmAppCommand)
            {
                return true;
            }

            return false;
        }

        if (swallowMouseReleaseUntilTick != 0 && Environment.TickCount64 <= swallowMouseReleaseUntilTick)
        {
            if (m.Msg is WmXButtonUp or WmNcXButtonUp or WmMButtonUp or WmNcMButtonUp)
            {
                swallowMouseReleaseUntilTick = 0;
                UninstallMouseCaptureFilter();
                return true;
            }

            if (m.Msg == WmAppCommand)
            {
                return true;
            }

            return false;
        }

        swallowMouseReleaseUntilTick = 0;
        UninstallMouseCaptureFilter();
        return false;
    }

    public bool HandleCaptureExternalTrigger(HotkeyKey key)
    {
        if (!isRecording)
        {
            return false;
        }

        var combo = new HotkeyCombo(HotkeyModifiers.None, key);
        if (!HotkeyParser.IsValid(combo, out _))
        {
            return false;
        }

        return CommitCapturedCombo(combo);
    }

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
                swallowMouseReleaseUntilTick = 0;
                UninstallMouseCaptureFilter();
                StopCaptureListeners();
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
                swallowMouseReleaseUntilTick = 0;
                UninstallMouseCaptureFilter();
                StopCaptureListeners();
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
        var heldFromWinForms = HotkeyCaptureDecoder.ModifiersFromWinForms(getModifierKeys());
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
            swallowMouseReleaseUntilTick = 0;
            UninstallMouseCaptureFilter();
            StopAndDisposeCaptureListeners();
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
        swallowMouseReleaseUntilTick = 0;
        UninstallMouseCaptureFilter();
        StopCaptureListeners();
        SetCaptureError(null);
        UpdateRecordButtonIdle();

        if (restorePriorText)
        {
            SetTextProgrammatically(preRecordText);
        }

        RecordingChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool CommitCapturedCombo(HotkeyCombo combo, bool keepMouseFilterForRelease = false)
    {
        SetCaptureError(null);
        isRecording = false;
        leftWinDown = false;
        rightWinDown = false;
        if (!keepMouseFilterForRelease)
        {
            swallowMouseReleaseUntilTick = 0;
            UninstallMouseCaptureFilter();
        }

        StopCaptureListeners();
        UpdateRecordButtonIdle();
        SetTextProgrammatically(combo.Display);
        RecordingChanged?.Invoke(this, EventArgs.Empty);
        HotkeyTextChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void InstallMouseCaptureFilter()
    {
        if (mouseCaptureFilter is not null)
        {
            return;
        }

        mouseCaptureFilter = new MouseCaptureMessageFilter(this);
        Application.AddMessageFilter(mouseCaptureFilter);
    }

    private void UninstallMouseCaptureFilter()
    {
        var filter = mouseCaptureFilter;
        if (filter is null)
        {
            return;
        }

        mouseCaptureFilter = null;
        Application.RemoveMessageFilter(filter);
    }

    private static bool TryMapCaptureMouseDownButton(ref Message m, out MouseButtons button)
    {
        switch (m.Msg)
        {
            case WmMButtonDown:
            case WmNcMButtonDown:
                button = MouseButtons.Middle;
                return true;

            case WmXButtonDown:
            case WmNcXButtonDown:
                var xButton = (int)((unchecked((ulong)m.WParam.ToInt64()) >> 16) & 0xFFFF);
                button = xButton switch
                {
                    1 => MouseButtons.XButton1,
                    2 => MouseButtons.XButton2,
                    _ => MouseButtons.None,
                };
                return button != MouseButtons.None;

            default:
                button = MouseButtons.None;
                return false;
        }
    }

    private sealed class MouseCaptureMessageFilter : IMessageFilter
    {
        private readonly HotkeyCaptureBox owner;

        public MouseCaptureMessageFilter(HotkeyCaptureBox owner)
        {
            this.owner = owner;
        }

        public bool PreFilterMessage(ref Message m) => owner.PreFilterCaptureMessage(ref m);
    }

    private void StartCaptureListeners()
    {
        if (!enableHardwareCapture)
        {
            return;
        }

        captureGamepad ??= new XInputGamepadListener(null, OnExternalCaptureKey);
        captureMidi ??= new WinMmMidiListener(null, OnExternalCaptureKey);
        captureGamepad.Configure(true, boundGamepadKeys: null, captureAnyMode: true);
        captureMidi.Configure(true, boundMidiKeys: null, captureAnyMode: true);
    }

    private void StopCaptureListeners()
    {
        captureGamepad?.Stop();
        captureMidi?.Stop();
    }

    private void StopAndDisposeCaptureListeners()
    {
        StopCaptureListeners();
        captureGamepad?.Dispose();
        captureGamepad = null;
        captureMidi?.Dispose();
        captureMidi = null;
    }

    private void OnExternalCaptureKey(HotkeyKey key)
    {
        if (!isRecording || IsDisposed)
        {
            return;
        }

        try
        {
            if (InvokeRequired && IsHandleCreated)
            {
                BeginInvoke(() =>
                {
                    if (!IsDisposed && isRecording)
                    {
                        HandleCaptureExternalTrigger(key);
                    }
                });
            }
            else if (!InvokeRequired)
            {
                HandleCaptureExternalTrigger(key);
            }
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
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

    private HotkeyModifiers ReadCurrentCaptureModifiers() =>
        HotkeyCaptureDecoder.ModifiersFromWinForms(getModifierKeys()) | CurrentTrackedWinModifiers();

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

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (owner.IsRecording && e.Button is MouseButtons.Right or MouseButtons.Middle or MouseButtons.XButton1 or MouseButtons.XButton2)
            {
                if (owner.HandleCaptureMouseDown(e.Button, owner.ReadCurrentCaptureModifiers()))
                {
                    return;
                }
            }

            base.OnMouseDown(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (owner.IsRecording && m.Msg == WmAppCommand)
            {
                m.Result = new IntPtr(1);
                return;
            }

            if (owner.IsRecording && m.Msg == WmContextMenu)
            {
                m.Result = IntPtr.Zero;
                return;
            }

            base.WndProc(ref m);
        }
    }
}
