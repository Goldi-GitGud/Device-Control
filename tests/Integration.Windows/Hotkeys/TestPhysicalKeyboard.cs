using DeviceControl.App.Windows.Hotkeys;

namespace DeviceControl.Integration.Windows.Hotkeys;

/// <summary>
/// Stands in for <c>GetAsyncKeyState</c> so modifier reconciliation can be tested without reading
/// (or posting) real keyboard state.
/// </summary>
internal sealed class TestPhysicalKeyboard
{
    private readonly HashSet<int> held = new();

    internal bool IsDown(int virtualKey) => held.Contains(virtualKey);

    internal void Hold(params int[] virtualKeys) => held.UnionWith(virtualKeys);

    internal void Release(params int[] virtualKeys) => held.ExceptWith(virtualKeys);
}

/// <summary>
/// Process-wide synthetic physical state for the acceptance harness, which has no real keyboard.
/// </summary>
internal static class SyntheticPhysicalKeyboard
{
    internal static readonly TestPhysicalKeyboard Instance = new();
}

/// <summary>
/// Creates providers wired to a <see cref="TestPhysicalKeyboard"/> instead of the real keyboard.
/// </summary>
internal static class TestHotkeyProvider
{
    internal static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    internal static RawInputHotkeyProvider Create(
        TestPhysicalKeyboard keyboard,
        TimeSpan? stopTimeout = null,
        Func<Thread, TimeSpan, bool>? joinListener = null) =>
        new(keyboard.IsDown, stopTimeout ?? StopTimeout, joinListener);
}
