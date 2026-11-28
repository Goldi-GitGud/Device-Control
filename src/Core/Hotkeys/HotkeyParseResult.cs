namespace DeviceControl.Core.Hotkeys;

/// <summary>
/// Result of parsing a hotkey string. Failures carry a human-readable message that can be
/// surfaced directly in configuration diagnostics.
/// </summary>
public readonly struct HotkeyParseResult
{
    private HotkeyParseResult(bool isSuccess, HotkeyCombo combo, string? error)
    {
        IsSuccess = isSuccess;
        Combo = combo;
        Error = error;
    }

    /// <summary>True when <see cref="Combo"/> was produced.</summary>
    public bool IsSuccess { get; }

    /// <summary>The parsed combo, or <c>default</c> when parsing failed.</summary>
    public HotkeyCombo Combo { get; }

    /// <summary>The reason parsing failed, or null on success.</summary>
    public string? Error { get; }

    /// <summary>Creates a successful result.</summary>
    public static HotkeyParseResult Success(HotkeyCombo combo) => new(true, combo, null);

    /// <summary>Creates a failed result.</summary>
    public static HotkeyParseResult Failure(string error) => new(false, default, error);
}
