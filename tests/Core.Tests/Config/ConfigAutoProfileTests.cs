using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Core.Tests.Config;

public sealed class ConfigAutoProfileTests
{
    [Fact]
    public void EmptyAutoProfiles_OmittedFromSerializedJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dc-autop-omit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var path = Path.Combine(tempDir, "config.json");
            var doc = new ConfigDocument
            {
                AutoProfiles = Array.Empty<ConfigAutoProfileRule>(),
            };

            var save = ConfigWriter.Save(path, doc);
            Assert.True(save.IsSuccess);

            var written = File.ReadAllText(path);
            Assert.DoesNotContain("autoProfiles", written, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AutoProfiles_RoundTripsAndValidatesCleanly()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "profiles": [
            { "id": "profile.meeting", "name": "Meeting", "includes": ["mic", "camera"] }
          ],
          "autoProfiles": [
            { "process": "  ZOOM.EXE ", "profile": "profile.meeting", "restoreOnExit": false }
          ]
        }
        """;

        var parsed = ConfigLoader.Parse(json);
        Assert.True(parsed.IsSuccess, string.Join("; ", parsed.Errors.Select(e => e.Message)));

        var rule = Assert.Single(parsed.Config!.GetAutoProfiles());
        Assert.Equal("zoom.exe", rule.Process);
        Assert.Equal("profile.meeting", rule.Profile);
        Assert.False(rule.RestoreOnExit);
    }

    [Fact]
    public void AutoProfiles_RejectsUnknownProfileDuplicateProcessAndPaths()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "profiles": [
            { "id": "profile.meeting", "name": "Meeting", "includes": ["mic"] }
          ],
          "autoProfiles": [
            { "process": "zoom.exe", "profile": "profile.meeting" },
            { "process": "ZOOM", "profile": "profile.missing" },
            { "process": "C:\\bad\\app.exe", "profile": "profile.meeting", "restoreOnExit": true }
          ]
        }
        """;

        var parsed = ConfigLoader.Parse(json);
        Assert.False(parsed.IsSuccess);
        Assert.Contains(parsed.Errors, e => e.Path == "$.autoProfiles[1].process");
        Assert.Contains(parsed.Errors, e => e.Path == "$.autoProfiles[1].profile");
        Assert.Contains(parsed.Errors, e => e.Path == "$.autoProfiles[2].process");
    }
}
