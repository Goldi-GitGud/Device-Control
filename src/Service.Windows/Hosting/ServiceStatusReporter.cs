using System.Runtime.InteropServices;
using DeviceControl.Core.Logging;

namespace DeviceControl.Service.Windows.Hosting;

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
