using System.Diagnostics;
using System.Globalization;
using DeviceControl.App.Windows.Actions.Screen;
using DeviceControl.App.Windows.Startup;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Theme;

public sealed partial class AppearancePage
{
    private void OnChooseCurtainImageClicked(object? sender, EventArgs e)
    {
        var picked = pickCurtainImage(CurrentTheme.CurtainImagePath);
        if (string.IsNullOrWhiteSpace(picked))
        {
            return;
        }

        if (PrivacyCurtainImageLoader.IsSupportedVideoExtension(picked))
        {
            var videoCheck = PrivacyCurtainImageLoader.TryValidateVideo(picked);
            if (!videoCheck.IsValid)
            {
                statusLabel.Text = videoCheck.ErrorMessage ?? "Selected file could not be validated as a Privacy Curtain video.";
                return;
            }

            var videoTheme = CurrentTheme with
            {
                CurtainImagePath = videoCheck.NormalizedPath,
            };

            ApplyLiveUserEdit(videoTheme, raisePreviewIfValid: true);
            statusLabel.Text = "Selected looping video for Privacy Curtain (solid black remains the fallback).";
            return;
        }

        var check = PrivacyCurtainImageLoader.TryLoad(picked);
        if (!check.HasImage)
        {
            statusLabel.Text = check.ErrorMessage ?? "Selected file could not be loaded as a Privacy Curtain image.";
            return;
        }

        var updated = CurrentTheme with
        {
            CurtainImagePath = picked.Trim(),
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
        statusLabel.Text = check.Data!.IsAnimated
            ? "Selected animated GIF for Privacy Curtain (solid black remains the fallback)."
            : "Selected custom image for Privacy Curtain (solid black remains the fallback).";
    }

    private void OnClearCurtainImageClicked(object? sender, EventArgs e)
    {
        var updated = CurrentTheme with
        {
            CurtainImagePath = null,
            CurtainImageScaleMode = CurtainImageScaleMode.Fit,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
        statusLabel.Text = "Privacy Curtain reset to default black screen.";
    }

    private void OnCurtainScaleSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (IsLoading || isSyncingUi || curtainScaleComboBox.SelectedItem is not CurtainImageScaleMode scaleMode)
        {
            return;
        }

        var updated = CurrentTheme with
        {
            CurtainImageScaleMode = scaleMode,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
    }

    private void OnCurtainMonitorScopeSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (IsLoading || isSyncingUi || curtainMonitorScopeComboBox.SelectedItem is not CurtainMonitorScope monitorScope)
        {
            return;
        }

        var updated = CurrentTheme with
        {
            CurtainMonitorScope = monitorScope,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
    }

    private void OnCurtainVideoSoundCheckedChanged(object? sender, EventArgs e)
    {
        if (IsLoading || isSyncingUi)
        {
            return;
        }

        var updated = CurrentTheme with
        {
            CurtainVideoPlayAudio = curtainVideoSoundCheckBox.Checked,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
    }

    private void OnActionSoundCheckedChanged(object? sender, EventArgs e)
    {
        if (IsLoading || isSyncingUi)
        {
            return;
        }

        var updated = CurrentTheme with
        {
            ActionFeedbackSound = actionSoundCheckBox.Checked,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
    }

    private void OnShareMirrorClicked(object? sender, EventArgs e)
    {
        var chosenMonitor = (shareMirrorMonitorComboBox.SelectedItem as ShareMirrorMonitorChoice)?.DeviceName
            ?? CurrentTheme.ShareMirrorMonitorDeviceName;

        bool nowOpen;
        try
        {
            nowOpen = services.ToggleShareMirror(chosenMonitor);
        }
        catch (Exception ex)
        {
            statusLabel.Text = "Could not toggle Share Mirror: " + ex.Message;
            return;
        }

        SyncShareMirrorButtonText();
        statusLabel.Text = nowOpen
            ? "Share Mirror opened (screen-share this window for viewer-only Privacy Curtain)."
            : "Share Mirror closed.";
    }

    private void OnShareMirrorMonitorSelectedIndexChanged(object? sender, EventArgs e)
    {
        if (IsLoading || isSyncingUi || shareMirrorMonitorComboBox.SelectedItem is not ShareMirrorMonitorChoice choice)
        {
            return;
        }

        var updated = CurrentTheme with
        {
            ShareMirrorMonitorDeviceName = choice.DeviceName,
        };

        ApplyLiveUserEdit(updated, raisePreviewIfValid: true);
        services.SetShareMirrorMonitor(choice.DeviceName);
    }

    private void OnHostShareMirrorChanged(bool _)
    {
        if (IsDisposed)
        {
            return;
        }

        if (IsHandleCreated && InvokeRequired)
        {
            try
            {
                BeginInvoke((MethodInvoker)SyncShareMirrorButtonText);
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
            {
            }

            return;
        }

        SyncShareMirrorButtonText();
    }

    private void SyncShareMirrorButtonText()
    {
        shareMirrorButton.Text = services.IsShareMirrorOpen ? "Close Mirror" : "Share Mirror";
    }

    private void PopulateShareMirrorMonitors(string? savedDeviceName)
    {
        shareMirrorMonitorComboBox.BeginUpdate();
        try
        {
            shareMirrorMonitorComboBox.Items.Clear();

            var choices = services.GetShareMirrorMonitors();
            var matchedIndex = 0;
            for (var i = 0; i < choices.Count; i++)
            {
                var choice = choices[i];
                var idx = shareMirrorMonitorComboBox.Items.Add(choice);
                if (!string.IsNullOrWhiteSpace(savedDeviceName)
                    && !string.IsNullOrWhiteSpace(choice.DeviceName)
                    && string.Equals(choice.DeviceName, savedDeviceName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    matchedIndex = idx;
                }
            }

            if (matchedIndex == 0 && !string.IsNullOrWhiteSpace(savedDeviceName))
            {
                var trimmed = savedDeviceName.Trim();
                matchedIndex = shareMirrorMonitorComboBox.Items.Add(
                    new ShareMirrorMonitorChoice(trimmed, $"{trimmed} (offline)", false));
            }

            if (shareMirrorMonitorComboBox.Items.Count > 0)
            {
                shareMirrorMonitorComboBox.SelectedIndex = matchedIndex;
            }
        }
        finally
        {
            shareMirrorMonitorComboBox.EndUpdate();
        }
    }

    private static string FormatCurtainSummary(
        string? path,
        CurtainImageScaleMode scaleMode,
        bool playVideoAudio)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "Black screen (default)";
        }

        var trimmed = path.Trim();
        var fileName = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = trimmed;
        }

        if (!PrivacyCurtainImageLoader.IsSupportedMediaExtension(trimmed))
        {
            return $"{fileName} (unsupported \u2014 black fallback)";
        }

        if (!File.Exists(trimmed))
        {
            return $"{fileName} (missing \u2014 black fallback)";
        }

        if (PrivacyCurtainImageLoader.IsSupportedVideoExtension(trimmed))
        {
            var audioLabel = playVideoAudio ? "Sound on" : "Muted";
            return $"{fileName} (Video, {scaleMode}, {audioLabel})";
        }

        return string.Equals(Path.GetExtension(trimmed), ".gif", StringComparison.OrdinalIgnoreCase)
            ? $"{fileName} (GIF, {scaleMode})"
            : $"{fileName} ({scaleMode})";
    }

    private string? DefaultPickCurtainImage(string? currentPath)
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Choose Privacy Curtain Image, GIF, or Video",
            Filter = "Curtain media (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.mp4;*.webm)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.mp4;*.webm|Images & GIFs (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif|Videos (*.mp4;*.webm)|*.mp4;*.webm|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
            RestoreDirectory = true,
        };

        if (!string.IsNullOrWhiteSpace(currentPath))
        {
            try
            {
                var directory = Path.GetDirectoryName(currentPath.Trim());
                if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
                {
                    dialog.InitialDirectory = directory;
                }
            }
            catch (ArgumentException)
            {
            }
        }

        return dialog.ShowDialog(FindForm()) == DialogResult.OK ? dialog.FileName : null;
    }
}
