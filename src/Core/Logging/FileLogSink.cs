using System.Text;

namespace DeviceControl.Core.Logging;

public sealed class FileLogSink : ILogSink
{
    public const long DefaultMaxFileBytes = 5 * 1024 * 1024;

    public const int DefaultMaxRotatedFiles = 5;

    private readonly string _directory;
    private readonly string _fileName;
    private readonly long _maxFileBytes;
    private readonly int _maxRotatedFiles;
    private readonly object _gate = new();

    private FileStream? _stream;
    private long _length;
    private string? _lastError;
    private int _failedWrites;
    private bool _disposed;

    public FileLogSink(
        string directory,
        string fileName,
        long maxFileBytes = DefaultMaxFileBytes,
        int maxRotatedFiles = DefaultMaxRotatedFiles)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        if (maxFileBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFileBytes), maxFileBytes, "The limit must be positive.");
        }

        if (maxRotatedFiles < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxRotatedFiles), maxRotatedFiles, "The archive count must not be negative.");
        }

        _directory = directory;
        _fileName = fileName;
        _maxFileBytes = maxFileBytes;
        _maxRotatedFiles = maxRotatedFiles;
    }

    public string DirectoryPath => _directory;

    public string FilePath => Path.Combine(_directory, _fileName);

    public string? LastError
    {
        get
        {
            lock (_gate)
            {
                return _lastError;
            }
        }
    }

    public int FailedWriteCount => Volatile.Read(ref _failedWrites);

    public void Write(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        WriteLine(LogJson.Serialize(entry));
    }

    public void Flush()
    {
        lock (_gate)
        {
            FlushLocked();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            FlushLocked();
            CloseStreamLocked();
        }
    }

    private void WriteLine(string line)
    {
        lock (_gate)
        {
            if (_disposed || !EnsureOpenLocked())
            {
                return;
            }

            // Always "\n": JSON Lines is one object per line on every platform.
            var payload = Encoding.UTF8.GetBytes(line + "\n");
            if (_length > 0 && _length + payload.Length > _maxFileBytes)
            {
                RotateLocked();
                if (_stream is null)
                {
                    return;
                }
            }

            try
            {
                _stream!.Write(payload, 0, payload.Length);
                _stream!.Flush();
                _length += payload.Length;
            }
            catch (Exception exception) when (IsIoFailure(exception))
            {
                RecordFailureLocked(exception);
                CloseStreamLocked();
            }
        }
    }

    private bool EnsureOpenLocked()
    {
        if (_stream is not null)
        {
            return true;
        }

        try
        {
            Directory.CreateDirectory(_directory);
            _stream = new FileStream(
                FilePath,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 4096,
                FileOptions.None);
            _length = _stream.Length;
            return true;
        }
        catch (Exception exception) when (IsIoFailure(exception))
        {
            RecordFailureLocked(exception);
            return false;
        }
    }

    private void RotateLocked()
    {
        CloseStreamLocked();

        try
        {
            if (_maxRotatedFiles == 0)
            {
                File.Delete(FilePath);
            }
            else
            {
                var oldest = RotatedPath(_maxRotatedFiles);
                if (File.Exists(oldest))
                {
                    File.Delete(oldest);
                }

                for (var index = _maxRotatedFiles - 1; index >= 1; index--)
                {
                    var source = RotatedPath(index);
                    if (File.Exists(source))
                    {
                        File.Move(source, RotatedPath(index + 1), overwrite: true);
                    }
                }

                if (File.Exists(FilePath))
                {
                    File.Move(FilePath, RotatedPath(1), overwrite: true);
                }
            }
        }
        catch (Exception exception) when (IsIoFailure(exception))
        {
            RecordFailureLocked(exception);
        }

        _length = 0;
        EnsureOpenLocked();
    }

    private string RotatedPath(int index) => FilePath + "." + index;

    private void FlushLocked()
    {
        try
        {
            _stream?.Flush();
        }
        catch (Exception exception) when (IsIoFailure(exception))
        {
            RecordFailureLocked(exception);
        }
    }

    private void CloseStreamLocked()
    {
        var stream = _stream;
        _stream = null;
        if (stream is null)
        {
            return;
        }

        try
        {
            stream.Flush();
            stream.Dispose();
        }
        catch (Exception exception) when (IsIoFailure(exception))
        {
            RecordFailureLocked(exception);
        }
    }

    private void RecordFailureLocked(Exception exception)
    {
        _lastError = exception.GetType().Name + ": " + exception.Message;
        Interlocked.Increment(ref _failedWrites);
    }

    private static bool IsIoFailure(Exception exception)
        => exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException
            or System.Security.SecurityException;
}
