using DeviceControl.Core.Actions;

namespace DeviceControl.App.Windows.Actions.Bluetooth;

/// <summary>
/// The Bluetooth cut: turn every Bluetooth radio off, on, or over, then read the state back.
/// </summary>
/// <remarks>
/// <para>
/// <b>Mechanism.</b> <c>radio-state</c>, the L1 mechanism selected for Bluetooth (decision 10).
/// The app performs the cut and the service restores it; the M3-2 gate proved that the service,
/// running as LocalSystem in session 0, can do both through the same WinRT API.
/// </para>
/// <para>
/// <b>Never toggle a radio the platform will not let us read or change.</b> A radio held by a
/// hardware or policy switch <see cref="BluetoothRadioPower.Disabled"/> or reporting
/// <see cref="BluetoothRadioPower.Unknown"/> is reported as failed for "on" and is never written
/// to. Reporting "off" for such a radio is honest only because it does not radiate: the verified
/// state says <c>disabled</c>, and the recovery reporter does not record a change when the state
/// did not move.
/// </para>
/// <para>
/// <b>Acknowledgement is not the change.</b> One item is produced per radio; an item succeeds
/// only when a fresh enumeration reports the requested state within the controller's bounded
/// wait. There is no silent fallback and no success claim for a late or failed readback.
/// </para>
/// <para>
/// <b>Toggle means "off unless everything is off".</b> Panic and a tray toggle both expect a
/// second press to reverse the first, so the target is <c>off</c> as soon as any radio is on.
/// </para>
/// </remarks>
public sealed class BluetoothActionHandler : IActionHandler, IDisposable
{
    /// <summary>The stable mechanism label reported to the dispatcher and the tray.</summary>
    public const string MechanismName = "radio-state";

    /// <summary>The off action registered by <see cref="BluetoothActionHandlerProvider"/>.</summary>
    public const string OffActionId = "bluetooth.off";

    /// <summary>The on action registered by <see cref="BluetoothActionHandlerProvider"/>.</summary>
    public const string OnActionId = "bluetooth.on";

    /// <summary>The toggle action registered by <see cref="BluetoothActionHandlerProvider"/>.</summary>
    public const string ToggleActionId = "bluetooth.toggle";

    private readonly IBluetoothRadioController controller;
    private readonly Action<string>? diagnostics;
    private readonly SemaphoreSlim gate = new(1, 1);
    private int disposed;

    /// <summary>Creates the handler.</summary>
    /// <param name="controller">Radio operations; defaults to the real WinRT implementation.</param>
    /// <param name="diagnostics">Sink for radio notes that are not action failures.</param>
    public BluetoothActionHandler(
        IBluetoothRadioController? controller = null,
        Action<string>? diagnostics = null)
    {
        this.controller = controller ?? new WindowsBluetoothRadioController();
        this.diagnostics = diagnostics;
    }

    /// <inheritdoc />
    public string Mechanism => MechanismName;

    /// <inheritdoc />
    public async ValueTask<ActionHandlerResult> ExecuteAsync(
        ActionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryParseCommand(context.ActionId, out var command))
        {
            return ActionHandlerResult.Failed(
                $"BLUETOOTH action '{context.ActionId}' is not handled by the radio-state mechanism.",
                "Only bluetooth.off, bluetooth.on, and bluetooth.toggle are handled here.");
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ApplyAsync(command, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        gate.Dispose();
    }

    private async ValueTask<ActionHandlerResult> ApplyAsync(
        BluetoothCommand command,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<BluetoothRadio> radios;
        try
        {
            radios = await controller.EnumerateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ActionHandlerResult.Failed(
                $"BLUETOOTH {Describe(command)} (radio-state) could not enumerate radios.",
                exception.GetType().Name + ": " + exception.Message);
        }

        if (radios.Count == 0)
        {
            diagnostics?.Invoke("bluetooth: no radio reported by the platform");
            return ActionHandlerResult.Ok(
                "no bluetooth radio",
                $"BLUETOOTH {Describe(command)} (radio-state): no bluetooth radio.");
        }

        var target = command == BluetoothCommand.Toggle && radios.Any(radio => radio.Power == BluetoothRadioPower.On)
            ? BluetoothRadioPower.Off
            : command switch
            {
                BluetoothCommand.Off => BluetoothRadioPower.Off,
                _ => BluetoothRadioPower.On,
            };

        var items = new List<ActionItemResult>(radios.Count);
        foreach (var radio in radios)
        {
            cancellationToken.ThrowIfCancellationRequested();
            items.Add(await ApplyToRadioAsync(radio, target, cancellationToken).ConfigureAwait(false));
        }

        var okCount = items.Count(item => item.Status == ActionStatus.Ok);
        var stateWord = target == BluetoothRadioPower.On ? BluetoothRadioStates.On : BluetoothRadioStates.Off;
        var message = $"BLUETOOTH {Describe(command)} (radio-state): {okCount}/{items.Count} radio(s) verified.";
        var failures = string.Join("; ", items
            .Where(item => item.Status != ActionStatus.Ok)
            .Select(item => item.ItemId + ": " + item.Detail));

        if (okCount == 0)
        {
            return new ActionHandlerResult
            {
                Status = ActionStatus.Failed,
                VerifiedState = null,
                Message = message,
                Detail = failures,
                Items = items,
            };
        }

        return ActionHandlerResult.FromItems(
            stateWord + " " + okCount + "/" + items.Count,
            items,
            message,
            failures.Length == 0 ? null : failures);
    }

    private async ValueTask<ActionItemResult> ApplyToRadioAsync(
        BluetoothRadio radio,
        BluetoothRadioPower target,
        CancellationToken cancellationToken)
    {
        var prior = BluetoothRadioStates.Describe(radio.Power);

        if (radio.Power == BluetoothRadioPower.Disabled)
        {
            // The switch belongs to the machine, not to this app. "Off" does not need a write;
            // "on" cannot be honoured and says so instead of writing and hoping.
            return target == BluetoothRadioPower.Off
                ? Item(radio, ActionStatus.Ok, prior, BluetoothRadioStates.Disabled,
                    "already off: the radio is disabled by hardware or policy")
                : Item(radio, ActionStatus.Failed, prior, BluetoothRadioStates.Disabled,
                    "the radio is disabled by hardware or policy",
                    "the platform holds the radio off; the app must not override it");
        }

        if (radio.Power == BluetoothRadioPower.Unknown)
        {
            return Item(radio, ActionStatus.Failed, prior, BluetoothRadioStates.Unknown,
                "the radio state could not be read",
                "an unreadable state is not a safe write target");
        }

        if (radio.Power == target)
        {
            return Item(radio, ActionStatus.Ok, prior, prior,
                "already " + BluetoothRadioStates.Describe(target));
        }

        BluetoothRadioSetResult set;
        try
        {
            set = await controller
                .SetPowerAsync(radio.Id, target, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Item(radio, ActionStatus.Failed, prior, null,
                "the platform call failed",
                exception.GetType().Name + ": " + exception.Message);
        }

        if (!set.Accepted)
        {
            return Item(radio, ActionStatus.Failed, prior, null,
                "the platform refused the change",
                set.Detail);
        }

        var observed = await controller
            .WaitForPowerAsync(radio.Id, target, cancellationToken)
            .ConfigureAwait(false);
        var verified = BluetoothRadioStates.Describe(observed);

        if (observed != target)
        {
            return Item(radio, ActionStatus.Failed, prior, verified,
                "the radio did not reach the requested state",
                "readback reported " + verified);
        }

        return Item(radio, ActionStatus.Ok, prior, verified, "changed to " + verified);
    }

    private static ActionItemResult Item(
        BluetoothRadio radio,
        ActionStatus status,
        string? prior,
        string? verified,
        string? message,
        string? detail = null) =>
        new()
        {
            ItemId = radio.Id,
            Status = status,
            PriorState = prior,
            VerifiedState = verified,
            Message = message,
            Detail = detail,
        };

    private static bool TryParseCommand(string actionId, out BluetoothCommand command)
    {
        switch (actionId)
        {
            case OffActionId:
                command = BluetoothCommand.Off;
                return true;
            case OnActionId:
                command = BluetoothCommand.On;
                return true;
            case ToggleActionId:
                command = BluetoothCommand.Toggle;
                return true;
            default:
                command = default;
                return false;
        }
    }

    private static string Describe(BluetoothCommand command) =>
        command switch
        {
            BluetoothCommand.Off => "off",
            BluetoothCommand.On => "on",
            _ => "toggle",
        };

    private enum BluetoothCommand
    {
        Off = 0,
        On = 1,
        Toggle = 2,
    }
}
