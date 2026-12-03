using DeviceControl.Core.Actions;
using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using DeviceControl.Core.Panic;
using Xunit;

namespace DeviceControl.Core.Tests.Config;

public sealed class ConfigProfileTests
{
    [Fact]
    public void ConfigDocument_RoundTripsNamedProfiles_AndAllowsTriggerBindings()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dc-profiles-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var path = Path.Combine(tempDir, "config.json");

        try
        {
            var doc = new ConfigDocument
            {
                Profiles = new[]
                {
                    new ConfigProfile
                    {
                        Id = "profile.meeting",
                        Name = "Meeting Privacy",
                        Includes = new[]
                        {
                            ConfigProfileTarget.Mic,
                            ConfigProfileTarget.Camera,
                            ConfigProfileTarget.Screen,
                            ConfigProfileTarget.Obs,
                        },
                    },
                },
                Triggers = new[]
                {
                    new ConfigTrigger { Hotkey = "Ctrl+Alt+F9", Action = "profile.meeting" },
                },
            };

            var save = ConfigWriter.Save(path, doc);
            Assert.True(save.IsSuccess, string.Join("; ", save.Errors));

            var loaded = ConfigLoader.LoadFile(path);
            Assert.True(loaded.IsSuccess, string.Join("; ", loaded.Errors));

            var profile = Assert.Single(loaded.Config!.GetProfiles());
            Assert.Equal("profile.meeting", profile.Id);
            Assert.Equal("Meeting Privacy", profile.Name);
            Assert.Equal(
                new[]
                {
                    ConfigProfileTarget.Mic,
                    ConfigProfileTarget.Camera,
                    ConfigProfileTarget.Screen,
                    ConfigProfileTarget.Obs,
                },
                profile.Includes);
            Assert.Equal("profile.meeting", Assert.Single(loaded.Config.Triggers).Action);
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void Validator_RejectsInvalidProfileIdsDuplicatesAndEmptyIncludes()
    {
        const string json = """
        {
          "schemaVersion": 1,
          "actions": [
            { "id": "launch.app", "type": "launch", "executable": "C:\\Windows\\System32\\notepad.exe" }
          ],
          "profiles": [
            { "id": "not-profile", "name": "Bad Prefix", "includes": ["mic"] },
            { "id": "profile.dup", "name": " ", "includes": [] },
            { "id": "profile.dup", "name": "Duplicate", "includes": ["mic", "mic", "unknown"] }
          ]
        }
        """;

        var result = ConfigLoader.Parse(json);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Errors, e => e.Path == "$.profiles[0].id" && e.Message.Contains("profile."));
        Assert.Contains(result.Errors, e => e.Path == "$.profiles[1].name" && e.Message.Contains("empty"));
        Assert.Contains(result.Errors, e => e.Path == "$.profiles[1].includes" && e.Message.Contains("at least one"));
        Assert.Contains(result.Errors, e => e.Path == "$.profiles[2].id" && e.Message.Contains("duplicate"));
        Assert.Contains(result.Errors, e => e.Path == "$.profiles[2].includes[1]" && e.Message.Contains("duplicate"));
        Assert.Contains(result.Errors, e => e.Path == "$.profiles[2].includes[2]" && e.Message.Contains("unknown"));
    }

    [Fact]
    public async Task ProfileActionHandler_RunsIncludedTargetsInParallelAndAggregatesPartial()
    {
        var executed = new List<string>();
        var gate = new object();
        var profile = new ConfigProfile
        {
            Id = "profile.stream-privacy",
            Name = "Stream Privacy",
            Includes = new[] { ConfigProfileTarget.Mic, ConfigProfileTarget.Screen, ConfigProfileTarget.Obs },
        };

        var handler = new ProfileActionHandler(
            profile,
            (memberActionId, _, _) =>
            {
                lock (gate)
                {
                    executed.Add(memberActionId);
                }

                if (memberActionId == ConfigActionCatalog.ObsPrivacyOff)
                {
                    return Task.FromResult(new ActionResult
                    {
                        ActionId = memberActionId,
                        DeviceKey = "obs",
                        Layer = ActionLayer.UserSession,
                        Mechanism = "obs-websocket-v5",
                        Status = ActionStatus.Failed,
                        Duration = TimeSpan.Zero,
                        Message = "OBS not running",
                    });
                }

                return Task.FromResult(new ActionResult
                {
                    ActionId = memberActionId,
                    DeviceKey = memberActionId,
                    Layer = ActionLayer.UserSession,
                    Mechanism = "test",
                    Status = ActionStatus.Ok,
                    VerifiedState = "off",
                    Duration = TimeSpan.Zero,
                });
            });

        var result = await handler.ExecuteAsync(
            new ActionContext
            {
                ActionId = "profile.stream-privacy",
                DeviceKey = "panic",
                Layer = ActionLayer.UserSession,
                Trigger = "hotkey",
            },
            CancellationToken.None);

        Assert.Equal("profile-composite", handler.Mechanism);
        Assert.Contains("mic.off", executed);
        Assert.Contains("screen.off", executed);
        Assert.Contains("obs.privacy.off", executed);
        Assert.Equal(ActionStatus.Partial, result.Status);
        Assert.Equal("2/3 off, 1 failed", result.VerifiedState);
        Assert.Contains("Stream Privacy", result.Message);
    }
}
