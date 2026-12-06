using DeviceControl.App.Windows.Ui.Theme;
using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Hotkeys;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Shortcuts;

public sealed partial class ShortcutsPage
{
    public async Task PreviewSelectedActionAsync()
    {
        if (isPreviewRunning || IsDisposed)
        {
            return;
        }

        var actionId = GetSelectedActionIdForPreview();
        if (string.IsNullOrWhiteSpace(actionId))
        {
            await SetPreviewResultTextAsync("Select a trigger or action to test.").ConfigureAwait(true);
            return;
        }

        isPreviewRunning = true;
        previewActionButton.Enabled = false;
        UiThemeApplier.UpdateSemanticForeColor(previewResultLabel, SystemColors.GrayText);
        previewResultLabel.Text = $"Testing '{FormatActionDisplay(actionId)}'...";

        previewCts?.Cancel();
        previewCts?.Dispose();
        previewCts = new CancellationTokenSource();
        var token = previewCts.Token;

        try
        {
            var result = await services.RunActionAsync(actionId, "ui-test", token).ConfigureAwait(true);
            await SetPreviewResultTextAsync(FormatActionResult(result), isError: result.Status == ActionStatus.Failed)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            await SetPreviewResultTextAsync("Action test cancelled.", isError: false).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            await SetPreviewResultTextAsync($"Action test failed: {ex.Message}", isError: true).ConfigureAwait(true);
        }
        finally
        {
            isPreviewRunning = false;
            await RestorePreviewButtonStateAsync().ConfigureAwait(true);
        }
    }

    private async void OnPreviewActionClicked(object? sender, EventArgs e)
    {
        try
        {
            await PreviewSelectedActionAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            await SetPreviewResultTextAsync($"Action test failed: {ex.Message}", isError: true).ConfigureAwait(true);
        }
    }

    private string? GetSelectedActionIdForPreview()
    {
        var selected = GetSelectedTriggerActionId();
        if (!string.IsNullOrWhiteSpace(selected))
        {
            return selected;
        }

        var index = SelectedTriggerIndex;
        if (index >= 0 && index < triggers.Count && !string.IsNullOrWhiteSpace(triggers[index].Action))
        {
            return triggers[index].Action;
        }

        return null;
    }

    private static string FormatActionResult(ActionResult result)
    {
        var parts = new List<string>
        {
            $"{FormatActionDisplay(result.ActionId)}: {result.Status} ({result.Mechanism})",
        };

        if (!string.IsNullOrWhiteSpace(result.VerifiedState))
        {
            parts.Add($"state={result.VerifiedState}");
        }

        if (!string.IsNullOrWhiteSpace(result.Message))
        {
            parts.Add(result.Message);
        }

        if (!string.IsNullOrWhiteSpace(result.Detail))
        {
            parts.Add(result.Detail);
        }

        if (result.Failure is { } failure)
        {
            parts.Add($"failure={failure}");
        }

        return string.Join(" — ", parts);
    }

    private async Task SetPreviewResultTextAsync(string text, bool isError = false)
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired && IsHandleCreated)
        {
            await InvokeAsync(() =>
            {
                if (!IsDisposed && !Disposing)
                {
                    UiThemeApplier.UpdateSemanticForeColor(
                        previewResultLabel,
                        isError ? UiThemeApplier.ErrorSemanticColor : SystemColors.GrayText);
                    previewResultLabel.Text = text;
                }
            }).ConfigureAwait(true);
            return;
        }

        UiThemeApplier.UpdateSemanticForeColor(
            previewResultLabel,
            isError ? UiThemeApplier.ErrorSemanticColor : SystemColors.GrayText);
        previewResultLabel.Text = text;
    }

    private async Task RestorePreviewButtonStateAsync()
    {
        if (IsDisposed || Disposing)
        {
            return;
        }

        if (InvokeRequired && IsHandleCreated)
        {
            await InvokeAsync(() =>
            {
                if (!IsDisposed && !Disposing)
                {
                    UpdateButtonStates();
                }
            }).ConfigureAwait(true);
            return;
        }

        UpdateButtonStates();
    }
}
