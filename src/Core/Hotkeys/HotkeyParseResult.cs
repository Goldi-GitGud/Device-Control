namespace DeviceControl.Core.Hotkeys;

public readonly struct HotkeyParseResult
{
    private HotkeyParseResult(bool isSuccess, HotkeyCombo combo, string? error)
    {
        IsSuccess = isSuccess;
        Combo = combo;
        Error = error;
    }

    public bool IsSuccess { get; }

    public HotkeyCombo Combo { get; }

    public string? Error { get; }

    public static HotkeyParseResult Success(HotkeyCombo combo) => new(true, combo, null);

    public static HotkeyParseResult Failure(string error) => new(false, default, error);
}
