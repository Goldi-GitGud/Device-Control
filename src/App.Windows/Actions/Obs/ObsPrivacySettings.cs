namespace DeviceControl.App.Windows.Actions.Obs;

public sealed record ObsPrivacySettings
{
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 4455;
    public const int DefaultConnectTimeoutMs = 3000;
    public const int MinPort = 1;
    public const int MaxPort = 65535;
    public const int MinConnectTimeoutMs = 100;
    public const int MaxConnectTimeoutMs = 60000;

    public string Host { get; init; } = DefaultHost;

    public int Port { get; init; } = DefaultPort;

    public string PrivacySceneName { get; init; } = string.Empty;

    public string? ProtectedPasswordBase64 { get; init; }

    public int ConnectTimeoutMs { get; init; } = DefaultConnectTimeoutMs;

    public bool HasPassword => !string.IsNullOrWhiteSpace(ProtectedPasswordBase64);

    public int EffectiveConnectTimeoutMs => Math.Clamp(ConnectTimeoutMs, MinConnectTimeoutMs, MaxConnectTimeoutMs);

    public static ObsPrivacySettings Default => new();

    public static string NormalizeHost(string? host)
    {
        var trimmed = host?.Trim() ?? string.Empty;
        return string.IsNullOrEmpty(trimmed) ? DefaultHost : trimmed;
    }

    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        var trimmed = host.Trim();
        return string.Equals(trimmed, "127.0.0.1", StringComparison.Ordinal)
            || string.Equals(trimmed, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "::1", StringComparison.Ordinal);
    }

    public bool TryValidate(out string? errorMessage)
    {
        var normalizedHost = NormalizeHost(Host);
        if (!IsLoopbackHost(normalizedHost))
        {
            errorMessage = $"OBS WebSocket host '{Host}' is not allowed. Only loopback hosts (127.0.0.1, localhost, ::1) are permitted.";
            return false;
        }

        if (Port is < MinPort or > MaxPort)
        {
            errorMessage = $"OBS WebSocket port {Port} must be between {MinPort} and {MaxPort}.";
            return false;
        }

        if (ConnectTimeoutMs is < MinConnectTimeoutMs or > MaxConnectTimeoutMs)
        {
            errorMessage = $"OBS WebSocket timeout {ConnectTimeoutMs} ms must be between {MinConnectTimeoutMs} and {MaxConnectTimeoutMs} ms.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    public Uri BuildWebSocketUri()
    {
        var normalizedHost = NormalizeHost(Host);
        if (!IsLoopbackHost(normalizedHost))
        {
            throw new InvalidOperationException(
                $"OBS WebSocket host '{Host}' is not permitted; only loopback hosts (127.0.0.1, localhost, ::1) are allowed.");
        }

        if (Port is < MinPort or > MaxPort)
        {
            throw new ArgumentOutOfRangeException(nameof(Port), Port, $"Port must be between {MinPort} and {MaxPort}.");
        }

        var uriHost = string.Equals(normalizedHost, "::1", StringComparison.Ordinal)
            ? "[::1]"
            : normalizedHost.ToLowerInvariant();

        return new Uri($"ws://{uriHost}:{Port}", UriKind.Absolute);
    }
}
