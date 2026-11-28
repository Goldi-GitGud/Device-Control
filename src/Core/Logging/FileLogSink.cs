using System.Text;

namespace DeviceControl.Core.Logging;

/// <summary>
/// Appends JSON Lines to a per-process file with size-based rotation.
/// </summary>
/// <remarks>
/// <para>
/// The sink is thread-safe: one lock covers writing, rotation, and disposal, so concurrent
/// entries never interleave inside a line. Every line is flushed before the call returns.
/// </para>
/// <para>
/// Rotation renames the full file to <c>&lt;name&gt;.1</c>, shifts older archives up, and
/// deletes the archive with the highest suffix. With
/// <see cref="DefaultMaxRotatedFiles"/> five archives (<c>.1</c> through <c>.5</c>) are kept
/// next to the current file.
/// </para>
/// <para>
/// Logging must never break the application. An unwritable directory, a locked file, or a
/// failed rename records <see cref="LastError"/> and increments <see cref="FailedWriteCount"/>
/// instead of throwing. A later write retries opening the file.
/// </para>
/// </remarks>
public sealed class FileLogSink : ILogSink
{
    /// <summary>Default rotation threshold: 5 MB.</summary>
    public const long DefaultMaxFileBytes = 5 * 1024 * 1024;

    /// <summary>Default number of rotated files kept next to the current file.</summary>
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

    /// <summary>
    /// Creates a sink for <paramref name="fileName"/> under <paramref name="directory"/>.
    /// The directory is created on the first write; construction touches no disk.
    /// </summary>
    /// <param name="directory">Log directory, for example <c>%LOCALAPPDATA%\DeviceControl\logs</c>.</param>
    /// <param name="fileName">File name, conventionally <c>app-&lt;pid&gt;.log</c>.</param>
    /// <param name="maxFileBytes">Rotate when the current file would exceed this size.</param>
    /// <param name="maxRotatedFiles">Number of <c>.1</c>...<c>.N</c> archives to keep. Zero truncates instead.</param>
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

    /// <summary>The directory this sink writes into.</summary>
    public string DirectoryPath => _directory;

    /// <summary>Full path of the current (non-rotated) file.</summary>
    public string FilePath => Path.Combine(_directory, _fileName);

    /// <summary>The last I/O failure, or null when the sink is healthy.</summary>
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

    /// <summary>Number of writes that could not be persisted.</summary>
    public int FailedWriteCount => Volatile.Read(ref _failedWrites);

    /// <inheritdoc />
    public void Write(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        WriteLine(LogJson.Serialize(entry));
    }

    /// <inheritdoc />
    public void Flush()
    {
        lock (_gate)
        {
            FlushLocked();
        }
    }

    /// <inheritdoc />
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
