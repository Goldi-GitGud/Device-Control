using System.Runtime.InteropServices;
using DeviceControl.Core.Logging;

namespace DeviceControl.Service.Windows.Hosting;

/// <summary>
/// Owns the <c>SERVICE_STATUS_HANDLE</c> and reports every lifecycle transition.
/// </summary>
/// <remarks>
/// All reports are serialized by one lock because the control handler runs on a thread
/// owned by the service control manager while the service main thread also reports.
/// Checkpoints increase on each <c>STOP_PENDING</c> report and reset to zero for
/// <c>RUNNING</c> and <c>STOPPED</c>, as the Win32 contract requires.
/// </remarks>
internal sealed class ServiceStatusReporter
{
    private readonly IntPtr _handle;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private ServiceNativeMethods.ServiceStatus _current;

    internal ServiceStatusReporter(IntPtr handle, ILogger logger)
    {
        _handle = handle;
        _logger = logger;
        _current = new ServiceNativeMethods.ServiceStatus
        {
            ServiceType = ServiceNativeMethods.ServiceWin32OwnProcess,
            CurrentState = ServiceNativeMethods.ServiceStopped,
        };
    }

    /// <summary>Reports <c>START_PENDING</c> with checkpoint 1.</summary>
    internal void StartPending(TimeSpan waitHint)
    {
        lock (_gate)
        {
            _current = new ServiceNativeMethods.ServiceStatus
            {
                ServiceType = ServiceNativeMethods.ServiceWin32OwnProcess,
                CurrentState = ServiceNativeMethods.ServiceStartPending,
                ControlsAccepted = 0,
                CheckPoint = 1,
                WaitHint = Milliseconds(waitHint),
            };

            ReportLocked("START_PENDING");
        }
    }

    /// <summary>Reports <c>RUNNING</c> and accepts STOP, SHUTDOWN, and PARAMCHANGE.</summary>
    internal void Running()
    {
        lock (_gate)
        {
            _current = new ServiceNativeMethods.ServiceStatus
            {
                ServiceType = ServiceNativeMethods.ServiceWin32OwnProcess,
                CurrentState = ServiceNativeMethods.ServiceRunning,
                ControlsAccepted = ServiceNativeMethods.ServiceAcceptStop
                    | ServiceNativeMethods.ServiceAcceptShutdown
                    | ServiceNativeMethods.ServiceAcceptParamChange,
                CheckPoint = 0,
                WaitHint = 0,
            };

            ReportLocked("RUNNING");
        }
    }

    /// <summary>Reports <c>STOP_PENDING</c> with an incrementing checkpoint.</summary>
    internal void StopPending(TimeSpan waitHint)
    {
        lock (_gate)
        {
            _current.CurrentState = ServiceNativeMethods.ServiceStopPending;
            _current.ControlsAccepted = 0;
            _current.CheckPoint++;
            _current.WaitHint = Milliseconds(waitHint);
            ReportLocked("STOP_PENDING");
        }
    }

    /// <summary>Reports <c>STOPPED</c>, using a service-specific error for a non-zero exit code.</summary>
    internal void Stopped(int exitCode, TimeSpan waitHint)
    {
        lock (_gate)
        {
            _current.CurrentState = ServiceNativeMethods.ServiceStopped;
            _current.ControlsAccepted = 0;
            _current.CheckPoint = 0;
            _current.WaitHint = Milliseconds(waitHint);

            if (exitCode == 0)
            {
                _current.Win32ExitCode = 0;
                _current.ServiceSpecificExitCode = 0;
            }
            else
            {
                _current.Win32ExitCode = ServiceNativeMethods.ErrorServiceSpecificError;
                _current.ServiceSpecificExitCode = unchecked((uint)exitCode);
            }

            ReportLocked("STOPPED");
        }
    }

    /// <summary>Re-reports the current status without changing it (INTERROGATE).</summary>
    internal void ReportCurrent()
    {
        lock (_gate)
        {
            ReportLocked("INTERROGATE");
        }
    }

    private void ReportLocked(string stateName)
    {
        if (ServiceNativeMethods.SetServiceStatus(_handle, ref _current))
        {
            return;
        }

        var error = Marshal.GetLastWin32Error();
        _logger.Warning(
            "SetServiceStatus(" + stateName + ") failed with Win32 error " + error + ".",
            "service.status.failed");
    }

    private static uint Milliseconds(TimeSpan value)
        => value <= TimeSpan.Zero ? 0 : (uint)Math.Min(value.TotalMilliseconds, uint.MaxValue);
}
