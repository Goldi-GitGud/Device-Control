using DeviceControl.Core.Config;
using DeviceControl.Core.Models;
using Xunit;

namespace DeviceControl.Core.Tests.Config;

public sealed class ConfigValidationRulesTests
{
    [Theory]
    [InlineData("launch.app", true)]
    [InlineData("profile.meeting-work_1", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData(".leading.dot", false)]
    [InlineData("UpperCase", false)]
    [InlineData("has space", false)]
    public void IsValidActionId_EnforcesIdSyntax(string? id, bool expected)
    {
        Assert.Equal(expected, ConfigValidationRules.IsValidActionId(id));
    }

    [Fact]
    public void ValidateAbsolutePathText_RejectsRelativeDirectoryControlAndDevicePaths()
    {
        var cases = new (string? Path, string Fragment)[]
        {
            ("", "must not be empty"),
            ("relative\\tool.exe", "fully qualified absolute path"),
            ("C:\\Tools\\", "not a directory"),
            ("C:\\Tools\\bad\n.exe", "control characters"),
            ("\\\\.\\PhysicalDrive0", "not be a device path"),
            ("\\\\?\\GLOBALROOT\\Device\\Harddisk0", "not be a device path"),
            (new string('a', ConfigValidationRules.MaxPathLength + 1), "at most"),
        };

        foreach (var (candidate, fragment) in cases)
        {
            var errors = new List<ConfigError>();
            ConfigValidationRules.ValidateAbsolutePathText(candidate, "$.test", "executable", errors);
            var error = Assert.Single(errors);
            Assert.Contains(fragment, error.Message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ValidateArgumentList_EnforcesCountAndElementLength()
    {
        var tooMany = Enumerable.Repeat("arg", ConfigValidationRules.MaxArgumentCount + 1).ToArray();
        var countErrors = new List<ConfigError>();
        ConfigValidationRules.ValidateArgumentList(tooMany, "$.args", countErrors);
        Assert.Contains("at most 64", Assert.Single(countErrors).Message, StringComparison.Ordinal);

        var longArg = new string('x', ConfigValidationRules.MaxArgumentLength + 1);
        var itemErrors = new List<ConfigError>();
        ConfigValidationRules.ValidateArgumentList(new[] { "ok", longArg }, "$.args", itemErrors);
        var itemError = Assert.Single(itemErrors);
        Assert.Equal("$.args[1]", itemError.Path);
        Assert.Contains("at most 8192", itemError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateTriggerActionReference_ChecksWhitespaceAndKnownIds()
    {
        var known = new HashSet<string>(StringComparer.Ordinal) { "mic.toggle", "profile.meeting" };

        var emptyErrors = new List<ConfigError>();
        ConfigValidationRules.ValidateTriggerActionReference(" ", "$.t.action", known, emptyErrors);
        Assert.Equal("must not be empty", Assert.Single(emptyErrors).Message);

        var spaceErrors = new List<ConfigError>();
        ConfigValidationRules.ValidateTriggerActionReference(" mic.toggle ", "$.t.action", known, spaceErrors);
        Assert.Equal("must not have leading or trailing whitespace", Assert.Single(spaceErrors).Message);

        var unknownErrors = new List<ConfigError>();
        ConfigValidationRules.ValidateTriggerActionReference("missing.action", "$.t.action", known, unknownErrors);
        Assert.Equal("unknown action id 'missing.action'", Assert.Single(unknownErrors).Message);

        var validErrors = new List<ConfigError>();
        ConfigValidationRules.ValidateTriggerActionReference("profile.meeting", "$.t.action", known, validErrors);
        Assert.Empty(validErrors);
    }
}
