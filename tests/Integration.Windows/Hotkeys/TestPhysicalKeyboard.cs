using DeviceControl.App.Windows.Hotkeys;

namespace DeviceControl.Integration.Windows.Hotkeys;

internal sealed class TestPhysicalKeyboard
{
    private readonly HashSet<int> held = new();

    internal bool IsDown(int virtualKey) => held.Contains(virtualKey);

    internal void Hold(params int[] virtualKeys) => held.UnionWith(virtualKeys);

    internal void Release(params int[] virtualKeys) => held.ExceptWith(virtualKeys);
}

internal static class SyntheticPhysicalKeyboard
{
    internal static readonly TestPhysicalKeyboard Instance = new();
}

internal static class TestHotkeyProvider
{
    internal static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    internal static RawInputHotkeyProvider Create(
        TestPhysicalKeyboard keyboard,
        TimeSpan? stopTimeout = null,
        Func<Thread, TimeSpan, bool>? joinListener = null,
        Action<string>? diagnostics = null) =>
        new(keyboard.IsDown, stopTimeout ?? StopTimeout, joinListener, diagnostics);
}
