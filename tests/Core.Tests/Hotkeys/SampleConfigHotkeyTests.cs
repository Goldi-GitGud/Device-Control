using System.Text.Json;
using DeviceControl.Core.Hotkeys;
using Xunit;

namespace DeviceControl.Core.Tests.Hotkeys;

public sealed class SampleConfigHotkeyTests
{
    [Fact]
    public void EverySampleConfigHotkeyParses()
    {
        var samplePath = Path.Combine(FindRepositoryRoot(), "config", "sample.json");
        Assert.True(File.Exists(samplePath), $"sample config not found at {samplePath}");

        using var document = JsonDocument.Parse(File.ReadAllText(samplePath));
        var triggers = document.RootElement.GetProperty("triggers");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;

        foreach (var trigger in triggers.EnumerateArray())
        {
            var text = trigger.GetProperty("hotkey").GetString();
            Assert.True(
                HotkeyParser.TryParse(text, out var combo, out var error),
                $"sample hotkey '{text}' did not parse: {error}");

            Assert.True(combo.IsValid);
            Assert.False(string.IsNullOrWhiteSpace(combo.Display));
            Assert.True(seen.Add(combo.Canonical), $"sample config repeats hotkey '{combo.Display}'");
            count++;
        }

        Assert.True(count > 0, "sample config has no triggers");
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DeviceControl.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the repository root (DeviceControl.sln).");
    }
}
