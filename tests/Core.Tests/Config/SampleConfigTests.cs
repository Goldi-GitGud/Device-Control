using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Core.Tests.Config;

public sealed class SampleConfigTests
{
    [Fact]
    public void SampleConfig_LoadsCleanlyAndCoversEveryV1Action()
    {
        var samplePath = Path.Combine(FindRepositoryRoot(), "config", "sample.json");
        Assert.True(File.Exists(samplePath), $"sample config not found at {samplePath}");

        var result = ConfigLoader.LoadFile(samplePath);
        Assert.True(result.IsSuccess, Describe(result));

        var config = result.Config!;
        Assert.Equal(ConfigDocument.CurrentSchemaVersion, config.SchemaVersion);
        Assert.Equal(ConfigLogLevel.Info, config.Settings.Logging.Level);
        Assert.True(config.Settings.Autostart);
        Assert.Equal(ConfigPanic.DefaultIncludes.ToArray(), config.Settings.Panic.Includes.ToArray());

        var ids = config.Actions.Select(action => action.Id).ToArray();
        Assert.All(ConfigActionCatalog.BuiltInActionIds, id => Assert.Contains(id, ids));

        Assert.All(
            config.Actions.Where(action => action.Type == ConfigActionType.Device),
            action => Assert.Equal(ConfigActionCatalog.AutoDevice, action.Device));

        var panic = Assert.Single(config.Actions, action => action.Id == ConfigActionCatalog.PanicAll);
        Assert.Equal(ConfigActionType.Panic, panic.Type);

        var panicRestore = Assert.Single(config.Actions, action => action.Id == ConfigActionCatalog.PanicRestore);
        Assert.Equal(ConfigActionType.Panic, panicRestore.Type);

        var launch = Assert.Single(config.Actions, action => action.Type == ConfigActionType.Launch);
        Assert.False(string.IsNullOrWhiteSpace(launch.Executable));
        Assert.NotNull(launch.Arguments);

        var audio = Assert.Single(config.Actions, action => action.Type == ConfigActionType.Audio);
        Assert.False(string.IsNullOrWhiteSpace(audio.File));

        Assert.True(config.Triggers.Count >= 2);

        var knownIds = config.Actions
            .Select(action => action.Id)
            .Concat(ConfigActionCatalog.BuiltInActionIds)
            .ToHashSet(StringComparer.Ordinal);
        Assert.All(config.Triggers, trigger => Assert.Contains(trigger.Action, knownIds));
    }

    [Fact]
    public void SampleConfig_ReSavedBytesAreIdentical()
    {
        var samplePath = Path.Combine(FindRepositoryRoot(), "config", "sample.json");
        var load = ConfigLoader.LoadFile(samplePath);
        Assert.True(load.IsSuccess, Describe(load));

        var directory = Path.Combine(
            Path.GetTempPath(),
            "device-control-core-tests",
            Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "sample.json");

        try
        {
            var save = ConfigWriter.Save(path, load.Config!);
            Assert.True(save.IsSuccess, Describe(save));

            Assert.Equal(File.ReadAllBytes(samplePath), File.ReadAllBytes(path));
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // Best effort cleanup.
            }
            catch (UnauthorizedAccessException)
            {
                // Best effort cleanup.
            }
        }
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

    private static string Describe(ConfigLoadResult result) =>
        string.Join(Environment.NewLine, result.Errors.Select(error => error.ToString()));

    private static string Describe(ConfigSaveResult result) =>
        string.Join(Environment.NewLine, result.Errors.Select(error => error.ToString()));
}
