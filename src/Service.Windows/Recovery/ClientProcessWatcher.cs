using System.Runtime.InteropServices;
using DeviceControl.Service.Windows.Ipc;
using Microsoft.Win32.SafeHandles;

namespace DeviceControl.Service.Windows.Recovery;

public interface IClientProcessWatcher
{
    IClientProcessWatch? TryWatch(uint processId, Action onExited);
}

public interface IClientProcessWatch : IDisposable
{
    uint ProcessId { get; }
}

public sealed class WindowsClientProcessWatcher : IClientProcessWatcher
{
    public static WindowsClientProcessWatcher Instance { get; } = new();

    private WindowsClientProcessWatcher()
    {
    }

    public IClientProcessWatch? TryWatch(uint processId, Action onExited)
    {
        ArgumentNullException.ThrowIfNull(onExited);

        if (processId == 0)
        {
            return null;
        }

        var rawHandle = IpcNativeMethods.OpenProcess(
            IpcNativeMethods.ProcessSynchronize,
            inheritHandle: false,
            processId);
        if (rawHandle == IntPtr.Zero)
        {
            return null;
        }

        SafeWaitHandle? safeHandle = null;
        NativeProcessWaitHandle? waitHandle = null;
        try
        {
            safeHandle = new SafeWaitHandle(rawHandle, ownsHandle: true);
            waitHandle = new NativeProcessWaitHandle(safeHandle);
            return new ProcessWatch(processId, waitHandle, onExited);
        }
        catch
        {
            if (waitHandle is not null)
            {
                waitHandle.Dispose();
            }
            else if (safeHandle is not null)
            {
                safeHandle.Dispose();
            }
            else
            {
                _ = IpcNativeMethods.CloseHandle(rawHandle);
            }

            throw;
        }
    }

    private sealed class NativeProcessWaitHandle : WaitHandle
    {
        public NativeProcessWaitHandle(SafeWaitHandle handle)
        {
            SafeWaitHandle = handle;
        }
    }

    private sealed class ProcessWatch : IClientProcessWatch
    {
        private readonly NativeProcessWaitHandle _waitHandle;
        private readonly Action _onExited;
        private readonly RegisteredWaitHandle _registered;
        private int _disposed;
        private int _signaled;

        public ProcessWatch(uint processId, NativeProcessWaitHandle waitHandle, Action onExited)
        {
            ProcessId = processId;
            _waitHandle = waitHandle;
            _onExited = onExited;
            _registered = ThreadPool.RegisterWaitForSingleObject(
                _waitHandle,
                OnWaitSignaled,
                state: null,
                millisecondsTimeOutInterval: Timeout.Infinite,
                executeOnlyOnce: true);
        }

        public uint ProcessId { get; }

        private void OnWaitSignaled(object? state, bool timedOut)
        {
            _ = state;
            if (timedOut || Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            if (Interlocked.Exchange(ref _signaled, 1) != 0)
            {
                return;
            }

            try
            {
                _onExited();
            }
            catch
            {
                // Keep thread-pool wait callbacks from crashing the service process.
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            using (var unregistered = new ManualResetEvent(false))
            {
                if (_registered.Unregister(unregistered))
                {
                    unregistered.WaitOne(TimeSpan.FromSeconds(5));
                }
            }

            _waitHandle.Dispose();
        }
    }
}
