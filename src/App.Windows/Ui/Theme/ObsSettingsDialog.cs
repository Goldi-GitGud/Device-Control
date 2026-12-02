using System.Windows.Forms;
using DeviceControl.App.Windows.Actions.Obs;
using DeviceControl.App.Windows.Startup;

namespace DeviceControl.App.Windows.Ui.Theme;

public sealed class ObsSettingsDialog : Form
{
    private readonly string settingsPath;
    private readonly IObsSceneClient client;
    private readonly ObsPrivacySettings initialSettings;

    private readonly TextBox hostTextBox;
    private readonly NumericUpDown portNumeric;
    private readonly TextBox privacySceneTextBox;
    private readonly TextBox passwordTextBox;
    private readonly CheckBox clearPasswordCheckBox;
    private readonly Label statusLabel;
    private readonly Button testConnectionButton;
    private readonly Button saveButton;
    private readonly Button cancelButton;

    private CancellationTokenSource? testCts;

    public ObsSettingsDialog(
        UiTheme? theme = null,
        string? settingsPath = null,
        IObsSceneClient? client = null)
    {
        this.settingsPath = string.IsNullOrWhiteSpace(settingsPath)
            ? AppPaths.DefaultObsSettingsPath
            : settingsPath;
        this.client = client ?? new ObsWebSocketClient();

        var load = ObsSettingsStore.LoadOrDefault(this.settingsPath);
        initialSettings = load.Settings;

        Text = "OBS Privacy Scene Settings";
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(470, 320);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(14),
            Margin = new Padding(0),
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var introLabel = new Label
        {
            Text = "Connects locally via OBS WebSocket v5 (obs.privacy.off / obs.privacy.on / obs.privacy.toggle).",
            AutoSize = true,
            MaximumSize = new Size(440, 0),
            Margin = new Padding(0, 0, 0, 10),
        };

        var formTable = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            ColumnCount = 2,
            RowCount = 5,
            Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(0),
        };
        formTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 128F));
        formTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        for (var i = 0; i < 5; i++)
        {
            formTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        hostTextBox = new TextBox
        {
            Name = "obsHostTextBox",
            AccessibleName = "OBS WebSocket host",
            Text = initialSettings.Host,
            Dock = DockStyle.Fill,
            PlaceholderText = "127.0.0.1, localhost, or ::1",
            Margin = new Padding(0, 2, 0, 6),
        };

        portNumeric = new NumericUpDown
        {
            Name = "obsPortNumeric",
            AccessibleName = "OBS WebSocket port",
            Minimum = ObsPrivacySettings.MinPort,
            Maximum = ObsPrivacySettings.MaxPort,
            Value = Math.Clamp(initialSettings.Port, ObsPrivacySettings.MinPort, ObsPrivacySettings.MaxPort),
            Width = 96,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 2, 0, 6),
        };

        privacySceneTextBox = new TextBox
        {
            Name = "obsPrivacySceneTextBox",
            AccessibleName = "OBS Privacy Scene name",
            Text = initialSettings.PrivacySceneName,
            Dock = DockStyle.Fill,
            PlaceholderText = "e.g. BRB or Privacy Screen",
            Margin = new Padding(0, 2, 0, 6),
        };

        passwordTextBox = new TextBox
        {
            Name = "obsPasswordTextBox",
            AccessibleName = "OBS WebSocket password",
            UseSystemPasswordChar = true,
            Dock = DockStyle.Fill,
            PlaceholderText = initialSettings.HasPassword
                ? "Saved (encrypted) - leave blank to keep"
                : "Optional WebSocket password",
            Margin = new Padding(0, 2, 0, 4),
        };

        clearPasswordCheckBox = new CheckBox
        {
            Name = "obsClearPasswordCheckBox",
            AccessibleName = "Clear saved password",
            Text = "Clear saved password",
            AutoSize = true,
            Enabled = initialSettings.HasPassword,
            Visible = initialSettings.HasPassword,
            Margin = new Padding(0, 0, 0, 4),
        };
        clearPasswordCheckBox.CheckedChanged += (_, _) =>
        {
            passwordTextBox.Enabled = !clearPasswordCheckBox.Checked;
        };

        formTable.Controls.Add(CreateFieldLabel("Host (local only):"), 0, 0);
        formTable.Controls.Add(hostTextBox, 1, 0);
        formTable.Controls.Add(CreateFieldLabel("Port:"), 0, 1);
        formTable.Controls.Add(portNumeric, 1, 1);
        formTable.Controls.Add(CreateFieldLabel("Privacy scene:"), 0, 2);
        formTable.Controls.Add(privacySceneTextBox, 1, 2);
        formTable.Controls.Add(CreateFieldLabel("Password:"), 0, 3);
        formTable.Controls.Add(passwordTextBox, 1, 3);
        formTable.Controls.Add(clearPasswordCheckBox, 1, 4);

        statusLabel = new Label
        {
            Name = "obsStatusLabel",
            AccessibleName = "OBS connection status",
            Text = load.Warning ?? (initialSettings.HasPassword
                ? "Password is stored encrypted with Windows DPAPI for your user account."
                : "Configure OBS Tools -> WebSocket Server Settings (port 4455 by default)."),
            ForeColor = SystemColors.GrayText,
            Dock = DockStyle.Fill,
            AutoSize = false,
            Margin = new Padding(0, 0, 0, 8),
        };

        var buttonsFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Size = Size.Empty,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };

        cancelButton = new Button
        {
            Name = "obsCancelButton",
            Text = "Cancel",
            DialogResult = DialogResult.Cancel,
            AutoSize = true,
            MinimumSize = new Size(82, 28),
            Margin = new Padding(0),
        };

        saveButton = new Button
        {
            Name = "obsSaveButton",
            Text = "Save",
            AutoSize = true,
            MinimumSize = new Size(82, 28),
            Margin = new Padding(0, 0, 8, 0),
        };
        saveButton.Click += OnSaveClicked;

        testConnectionButton = new Button
        {
            Name = "obsTestConnectionButton",
            Text = "Test Connection",
            AutoSize = true,
            MinimumSize = new Size(122, 28),
            Margin = new Padding(0, 0, 12, 0),
        };
        testConnectionButton.Click += OnTestConnectionClicked;

        buttonsFlow.Controls.Add(cancelButton);
        buttonsFlow.Controls.Add(saveButton);
        buttonsFlow.Controls.Add(testConnectionButton);

        root.Controls.Add(introLabel, 0, 0);
        root.Controls.Add(formTable, 0, 1);
        root.Controls.Add(statusLabel, 0, 2);
        root.Controls.Add(buttonsFlow, 0, 3);

        Controls.Add(root);
        AcceptButton = saveButton;
        CancelButton = cancelButton;

        UiThemeApplier.Apply(this, theme ?? UiTheme.SystemDefault);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            testCts?.Cancel();
            testCts?.Dispose();
            testCts = null;
        }

        base.Dispose(disposing);
    }

    private static Label CreateFieldLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 5, 8, 4),
    };

    private bool TryBuildDraft(out ObsPrivacySettings draft, out string? password, out string? error)
    {
        draft = new ObsPrivacySettings
        {
            Host = ObsPrivacySettings.NormalizeHost(hostTextBox.Text),
            Port = (int)portNumeric.Value,
            PrivacySceneName = privacySceneTextBox.Text.Trim(),
            ProtectedPasswordBase64 = clearPasswordCheckBox.Checked ? null : initialSettings.ProtectedPasswordBase64,
            ConnectTimeoutMs = initialSettings.EffectiveConnectTimeoutMs,
        };

        if (!draft.TryValidate(out error))
        {
            password = null;
            return false;
        }

        if (clearPasswordCheckBox.Checked)
        {
            password = null;
            return true;
        }

        if (!string.IsNullOrEmpty(passwordTextBox.Text))
        {
            password = passwordTextBox.Text;
            return true;
        }

        if (!ObsSettingsStore.TryUnprotectPassword(draft.ProtectedPasswordBase64, out password, out error))
        {
            return false;
        }

        return true;
    }

    private async void OnTestConnectionClicked(object? sender, EventArgs e)
    {
        if (!TryBuildDraft(out var draft, out var password, out var error))
        {
            statusLabel.Text = error!;
            return;
        }

        testCts?.Cancel();
        testCts?.Dispose();
        testCts = new CancellationTokenSource();
        var token = testCts.Token;

        testConnectionButton.Enabled = false;
        saveButton.Enabled = false;
        statusLabel.Text = $"Connecting to {draft.BuildWebSocketUri()}...";

        try
        {
            var result = await client.TestConnectionAsync(draft, password, token);
            if (IsDisposed || Disposing)
            {
                return;
            }

            if (!result.IsSuccess)
            {
                statusLabel.Text = string.IsNullOrWhiteSpace(result.Detail)
                    ? result.ErrorMessage!
                    : $"{result.ErrorMessage} {result.Detail}";
                return;
            }

            var snapshot = result.Value!;
            var scenesPreview = snapshot.SceneNames.Count == 0
                ? "none"
                : string.Join(", ", snapshot.SceneNames.Take(6));
            var sceneMatch = string.IsNullOrWhiteSpace(draft.PrivacySceneName)
                ? "Enter a Privacy Scene name to save."
                : snapshot.SceneNames.Contains(draft.PrivacySceneName, StringComparer.Ordinal)
                    ? $"Privacy Scene '{draft.PrivacySceneName}' found."
                    : $"Warning: '{draft.PrivacySceneName}' was not listed in OBS scenes.";

            statusLabel.Text = $"Connected. Current scene: '{snapshot.CurrentSceneName}'. Scenes: {scenesPreview}. {sceneMatch}";
        }
        catch (OperationCanceledException)
        {
            // Form closed or newer test started.
        }
        finally
        {
            if (!IsDisposed && !Disposing)
            {
                testConnectionButton.Enabled = true;
                saveButton.Enabled = true;
            }
        }
    }

    private void OnSaveClicked(object? sender, EventArgs e)
    {
        var draft = new ObsPrivacySettings
        {
            Host = ObsPrivacySettings.NormalizeHost(hostTextBox.Text),
            Port = (int)portNumeric.Value,
            PrivacySceneName = privacySceneTextBox.Text.Trim(),
            ProtectedPasswordBase64 = initialSettings.ProtectedPasswordBase64,
            ConnectTimeoutMs = initialSettings.EffectiveConnectTimeoutMs,
        };

        if (!draft.TryValidate(out var error))
        {
            statusLabel.Text = error!;
            return;
        }

        try
        {
            var enteredPassword = string.IsNullOrEmpty(passwordTextBox.Text) ? null : passwordTextBox.Text;
            ObsSettingsStore.Save(
                settingsPath,
                draft,
                newPlaintextPassword: enteredPassword,
                clearPassword: clearPasswordCheckBox.Checked);

            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            statusLabel.Text = $"Failed to save OBS settings: {ex.Message}";
        }
    }
}
