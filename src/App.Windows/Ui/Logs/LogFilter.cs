namespace DeviceControl.App.Windows.Ui.Logs;

/// <summary>
/// Applies <see cref="LogFilterCriteria"/> to loaded log entries.
/// </summary>
public static class LogFilter
{
    /// <summary>Returns all entries in <paramref name="entries"/> matching <paramref name="criteria"/>.</summary>
    public static IReadOnlyList<LoadedLogEntry> Apply(
        IEnumerable<LoadedLogEntry> entries,
        LogFilterCriteria? criteria)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var list = new List<LoadedLogEntry>();
        foreach (var item in entries)
        {
            if (item is not null && Matches(item, criteria))
            {
                list.Add(item);
            }
        }

        return Array.AsReadOnly(list.ToArray());
    }

    /// <summary>Returns true when <paramref name="item"/> satisfies all non-empty constraints in <paramref name="criteria"/>.</summary>
    public static bool Matches(LoadedLogEntry item, LogFilterCriteria? criteria)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (criteria is null)
        {
            return true;
        }

        if (!MatchesSource(item.Source, criteria.Source))
        {
            return false;
        }

        if (criteria.Level is { } targetLevel)
        {
            var matchesLevel = criteria.LevelMode == LogLevelFilterMode.Exact
                ? item.Entry.Level == targetLevel
                : item.Entry.Level >= targetLevel;
            if (!matchesLevel)
            {
                return false;
            }
        }

        if (!MatchesSubstring(item.Entry.ActionId, criteria.ActionId))
        {
            return false;
        }

        if (!MatchesSubstring(item.Entry.Result, criteria.Result))
        {
            return false;
        }

        if (!MatchesSearchText(item, criteria.SearchText))
        {
            return false;
        }

        return true;
    }

    private static bool MatchesSource(string entrySource, string? filterSource)
    {
        if (string.IsNullOrWhiteSpace(filterSource))
        {
            return true;
        }

        var trimmed = filterSource.Trim();
        if (string.Equals(trimmed, LogFilterCriteria.AllSource, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return string.Equals(entrySource, trimmed, StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesSubstring(string? candidate, string? filterValue)
    {
        if (string.IsNullOrWhiteSpace(filterValue))
        {
            return true;
        }

        if (string.IsNullOrEmpty(candidate))
        {
            return false;
        }

        return candidate.Contains(filterValue.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesSearchText(LoadedLogEntry item, string? searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return true;
        }

        var needle = searchText.Trim();
        var entry = item.Entry;

        return ContainsIgnoreCase(entry.Event, needle)
            || ContainsIgnoreCase(entry.Message, needle)
            || ContainsIgnoreCase(entry.Detail, needle)
            || ContainsIgnoreCase(entry.Failure, needle)
            || ContainsIgnoreCase(entry.Trigger, needle);
    }

    private static bool ContainsIgnoreCase(string? value, string needle) =>
        !string.IsNullOrEmpty(value) && value.Contains(needle, StringComparison.OrdinalIgnoreCase);
}
