using System.Text;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Logs;

public sealed class LogsPage : SettingsPageBase
{
    private readonly ISettingsHostServices services;
    private readonly Func<string?> pickExportPath;
    private readonly LocalLogReader logReader = new();
    private readonly LocalLogExporter logExporter = new();

    private readonly ComboBox logLevelComboBox;
    private readonly Button refreshButton;
    private readonly Button exportButton;

    private readonly ComboBox sourceFilterComboBox;
    private readonly ComboBox levelFilterComboBox;
    private readonly CheckBox exactLevelCheckBox;
    private readonly TextBox actionIdFilterTextBox;
    private readonly TextBox resultFilterTextBox;
    private readonly TextBox searchTextBox;
    private readonly Button clearFiltersButton;

    private readonly Label statusLabel;
    private readonly DataGridView logGrid;
    private readonly TextBox detailTextBox;

    private IReadOnlyList<LoadedLogEntry> allEntries = Array.Empty<LoadedLogEntry>();
    private IReadOnlyList<LoadedLogEntry> filteredEntries = Array.Empty<LoadedLogEntry>();
    private LogReadResult? lastReadResult;
    private LogExportResult? lastExportResult;
    private CancellationTokenSource? refreshCts;
    private CancellationTokenSource? exportCts;
    private bool isDisposed;

    public LogsPage(ISettingsHostServices services, Func<string?>? pickExportPath = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        this.services = services;
        this.pickExportPath = pickExportPath ?? DefaultPickExportPath;

        SuspendLayout();

        BackColor = SystemColors.Control;
        ForeColor = SystemColors.ControlText;
        UiFactory.EnableDoubleBuffering(this);

        var rootLayout = new StackPanel
        {
            Dock = DockStyle.Fill,
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        rootLayout.SuspendLayout();

        // Row 0: Logging level setting + Refresh / Export Bundle actions.
        var headerLayout = new RowPanel
        {
            Spacing = 12,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        headerLayout.SuspendLayout();

        var loggingSettingRow = new RowPanel
        {
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        loggingSettingRow.SuspendLayout();

        var logLevelLabel = UiFactory.Label("Log &Level:", useMnemonic: true);

        logLevelComboBox = new ComboBox
        {
            AccessibleName = "Config log level",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 130,
            TabIndex = 0,
        };
        foreach (var level in Enum.GetValues<ConfigLogLevel>())
        {
            logLevelComboBox.Items.Add(level);
        }

        logLevelComboBox.SelectedItem = ConfigLogLevel.Info;
        logLevelComboBox.SelectedIndexChanged += OnConfigLogLevelChanged;

        loggingSettingRow.Controls.Add(logLevelLabel);
        loggingSettingRow.Controls.Add(logLevelComboBox);

        var actionRow = new RowPanel
        {
            Spacing = 8,
            RightAlign = true,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        actionRow.SuspendLayout();

        refreshButton = UiFactory.Button("&Refresh", "Refresh logs", OnRefreshButtonClicked, new Size(88, 28), Padding.Empty, tabIndex: 1);
        exportButton = UiFactory.Button("&Export Bundle...", "Export bundle", OnExportButtonClicked, new Size(120, 28), Padding.Empty, tabIndex: 2);

        actionRow.Controls.Add(refreshButton);
        actionRow.Controls.Add(exportButton);

        headerLayout.Controls.Add(loggingSettingRow);
        headerLayout.Controls.Add(actionRow);
        headerLayout.SetFillWeight(loggingSettingRow, 1f);

        // Row 1: Wrapping filter strip.
        var filterRow = new RowPanel
        {
            Wrap = true,
            Spacing = 6,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        filterRow.SuspendLayout();

        var sourceLabel = UiFactory.Label("Source:");
        sourceFilterComboBox = new ComboBox
        {
            AccessibleName = "Source filter",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 92,
            TabIndex = 3,
            Margin = new Padding(0, 0, 6, 0),
        };
        sourceFilterComboBox.Items.AddRange(new object[]
        {
            LogFilterCriteria.AllSource,
            LogFilterCriteria.AppSource,
            LogFilterCriteria.ServiceSource,
        });
        sourceFilterComboBox.SelectedIndex = 0;
        sourceFilterComboBox.SelectedIndexChanged += OnFilterControlChanged;

        var levelFilterLabel = UiFactory.Label("Severity:");
        levelFilterComboBox = new ComboBox
        {
            AccessibleName = "Severity filter",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 112,
            TabIndex = 4,
            Margin = new Padding(0, 0, 4, 0),
        };
        levelFilterComboBox.Items.AddRange(new object[]
        {
            new LevelFilterOption("All", null),
            new LevelFilterOption("Trace", LogLevel.Trace),
            new LevelFilterOption("Debug", LogLevel.Debug),
            new LevelFilterOption("Information", LogLevel.Information),
            new LevelFilterOption("Warning", LogLevel.Warning),
            new LevelFilterOption("Error", LogLevel.Error),
        });
        levelFilterComboBox.SelectedIndex = 0;
        levelFilterComboBox.SelectedIndexChanged += OnFilterControlChanged;

        exactLevelCheckBox = UiFactory.CheckBox(
            "Exact",
            "Exact level match",
            OnFilterControlChanged,
            new Padding(0, 0, 6, 0));
        exactLevelCheckBox.TabIndex = 5;

        var actionIdLabel = UiFactory.Label("Action:");
        actionIdFilterTextBox = new TextBox
        {
            AccessibleName = "Action ID filter",
            PlaceholderText = "Action ID",
            Width = 110,
            TabIndex = 6,
            Margin = new Padding(0, 0, 6, 0),
        };
        actionIdFilterTextBox.TextChanged += OnFilterControlChanged;

        var resultLabel = UiFactory.Label("Result:");
        resultFilterTextBox = new TextBox
        {
            AccessibleName = "Result filter",
            PlaceholderText = "Ok / Failed",
            Width = 90,
            TabIndex = 7,
            Margin = new Padding(0, 0, 6, 0),
        };
        resultFilterTextBox.TextChanged += OnFilterControlChanged;

        var searchLabel = UiFactory.Label("Search:");
        searchTextBox = new TextBox
        {
            AccessibleName = "Search logs",
            PlaceholderText = "Event, message, detail...",
            Width = 160,
            TabIndex = 8,
            Margin = new Padding(0, 0, 4, 0),
        };
        searchTextBox.TextChanged += OnFilterControlChanged;

        clearFiltersButton = UiFactory.Button("Clear", "Clear filters", OnClearFiltersClicked, new Size(64, 24), Padding.Empty, tabIndex: 9);

        filterRow.Controls.Add(FilterPair(sourceLabel, sourceFilterComboBox));
        filterRow.Controls.Add(FilterPair(levelFilterLabel, levelFilterComboBox));
        filterRow.Controls.Add(exactLevelCheckBox);
        filterRow.Controls.Add(FilterPair(actionIdLabel, actionIdFilterTextBox));
        filterRow.Controls.Add(FilterPair(resultLabel, resultFilterTextBox));
        filterRow.Controls.Add(FilterPair(searchLabel, searchTextBox));
        filterRow.Controls.Add(clearFiltersButton);

        static RowPanel FilterPair(Control label, Control input)
        {
            var pair = new RowPanel
            {
                Spacing = 4,
                Margin = new Padding(0, 0, 4, 0),
                Padding = Padding.Empty,
            };
            pair.Controls.Add(label);
            pair.Controls.Add(input);
            return pair;
        }

        // Row 2: Status / export path banner label.
        statusLabel = UiFactory.Label(
            "No logs loaded yet.",
            foreColor: SystemColors.ControlText,
            accessibleName: "Logs status");

        // Row 3: Grid + Detail pane.
        logGrid = CreateLogGrid();
        logGrid.MinimumSize = new Size(200, 150);
        UiFactory.EnableDoubleBuffering(logGrid);
        logGrid.SelectionChanged += OnLogGridSelectionChanged;

        detailTextBox = new TextBox
        {
            AccessibleName = "Log entry detail",
            Multiline = true,
            ReadOnly = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = SystemColors.Window,
            ForeColor = SystemColors.WindowText,
            Height = 115,
            TabIndex = 11,
            Margin = new Padding(0),
        };

        rootLayout.Controls.Add(headerLayout);
        rootLayout.Controls.Add(filterRow);
        rootLayout.Controls.Add(statusLabel);
        rootLayout.Controls.Add(logGrid);
        rootLayout.Controls.Add(detailTextBox);
        rootLayout.FillChild = logGrid;

        Controls.Add(rootLayout);

        UiFactory.ResumeLayoutRecursive(this, performLayout: false);
    }

    public override string PageId => "logs";

    public override string Title => "Logs";

    public override int SortOrder => 50;

    public ConfigLogLevel SelectedConfigLogLevel =>
        logLevelComboBox.SelectedItem is ConfigLogLevel level ? level : ConfigLogLevel.Info;

    public IReadOnlyList<LoadedLogEntry> AllEntries => allEntries;

    public IReadOnlyList<LoadedLogEntry> FilteredEntries => filteredEntries;

    public LogReadResult? LastReadResult => lastReadResult;

    public LogExportResult? LastExportResult => lastExportResult;

    public string? LastExportPath => lastExportResult?.OutputPath;

    public override void LoadFromConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        ExecuteLoad(() =>
        {
            logLevelComboBox.SelectedItem = document.Settings.Logging.Level;
        });
    }

    public override ConfigDocument ApplyToConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        return document with
        {
            Settings = document.Settings with
            {
                Logging = document.Settings.Logging with
                {
                    Level = SelectedConfigLogLevel,
                },
            },
        };
    }

    public override void OnNavigatedTo()
    {
        base.OnNavigatedTo();
        _ = RefreshAsync();
    }

    public override void OnNavigatedFrom()
    {
        base.OnNavigatedFrom();
        CancelRefresh();
    }

    public LogFilterCriteria BuildFilterCriteria()
    {
        var source = sourceFilterComboBox.SelectedItem as string;
        var level = (levelFilterComboBox.SelectedItem as LevelFilterOption)?.Level;
        var levelMode = exactLevelCheckBox.Checked
            ? LogLevelFilterMode.Exact
            : LogLevelFilterMode.Minimum;

        return new LogFilterCriteria
        {
            Source = source,
            Level = level,
            LevelMode = levelMode,
            ActionId = actionIdFilterTextBox.Text,
            Result = resultFilterTextBox.Text,
            SearchText = searchTextBox.Text,
        };
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (isDisposed || IsDisposed || Disposing)
        {
            return;
        }

        CancelRefresh();
        var cts = cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : new CancellationTokenSource();
        refreshCts = cts;

        refreshButton.Enabled = false;
        statusLabel.Text = "Loading logs...";

        try
        {
            var result = await logReader.ReadAsync(services, cts.Token);
            if (cts.IsCancellationRequested || isDisposed || IsDisposed || Disposing)
            {
                return;
            }

            lastReadResult = result;
            allEntries = result.Entries;
            ApplyActiveFilters();
        }
        catch (OperationCanceledException)
        {
            if (!isDisposed && !IsDisposed && !Disposing && ReferenceEquals(refreshCts, cts))
            {
                statusLabel.Text = "Log refresh cancelled.";
            }
        }
        catch (Exception ex)
        {
            if (!isDisposed && !IsDisposed && !Disposing)
            {
                statusLabel.Text = $"Failed to load logs: {ex.Message}";
            }
        }
        finally
        {
            if (ReferenceEquals(refreshCts, cts))
            {
                refreshCts = null;
            }

            cts.Dispose();

            if (!isDisposed && !IsDisposed && !Disposing)
            {
                refreshButton.Enabled = true;
            }
        }
    }

    public async Task<LogExportResult?> ExportBundleAsync(CancellationToken cancellationToken = default)
    {
        if (isDisposed || IsDisposed || Disposing)
        {
            return null;
        }

        var outputPath = pickExportPath();
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            return null;
        }

        CancelExport();
        var cts = cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : new CancellationTokenSource();
        exportCts = cts;

        exportButton.Enabled = false;
        statusLabel.Text = "Exporting diagnostics bundle...";

        try
        {
            var result = await logExporter.ExportToZipAsync(services, outputPath, cts.Token);
            if (cts.IsCancellationRequested || isDisposed || IsDisposed || Disposing)
            {
                return null;
            }

            lastExportResult = result;
            var warningNote = result.Manifest.Warnings.Count > 0
                ? $" ({result.Manifest.Warnings.Count} warning(s))"
                : string.Empty;
            statusLabel.Text = $"Exported bundle to: {result.OutputPath}{warningNote}";
            return result;
        }
        catch (OperationCanceledException)
        {
            if (!isDisposed && !IsDisposed && !Disposing && ReferenceEquals(exportCts, cts))
            {
                statusLabel.Text = "Bundle export cancelled.";
            }

            return null;
        }
        catch (Exception ex)
        {
            if (!isDisposed && !IsDisposed && !Disposing)
            {
                statusLabel.Text = $"Failed to export bundle: {ex.Message}";
            }

            return null;
        }
        finally
        {
            if (ReferenceEquals(exportCts, cts))
            {
                exportCts = null;
            }

            cts.Dispose();

            if (!isDisposed && !IsDisposed && !Disposing)
            {
                exportButton.Enabled = true;
            }
        }
    }

    public void ApplyActiveFilters()
    {
        if (isDisposed || IsDisposed || Disposing)
        {
            return;
        }

        filteredEntries = LogFilter.Apply(allEntries, BuildFilterCriteria());
        PopulateGrid(filteredEntries);
        UpdateReadStatusText();
        UpdateDetailPane();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !isDisposed)
        {
            isDisposed = true;
            CancelRefresh();
            CancelExport();

            logLevelComboBox.SelectedIndexChanged -= OnConfigLogLevelChanged;
            refreshButton.Click -= OnRefreshButtonClicked;
            exportButton.Click -= OnExportButtonClicked;
            sourceFilterComboBox.SelectedIndexChanged -= OnFilterControlChanged;
            levelFilterComboBox.SelectedIndexChanged -= OnFilterControlChanged;
            exactLevelCheckBox.CheckedChanged -= OnFilterControlChanged;
            actionIdFilterTextBox.TextChanged -= OnFilterControlChanged;
            resultFilterTextBox.TextChanged -= OnFilterControlChanged;
            searchTextBox.TextChanged -= OnFilterControlChanged;
            clearFiltersButton.Click -= OnClearFiltersClicked;
            logGrid.SelectionChanged -= OnLogGridSelectionChanged;
        }

        base.Dispose(disposing);
    }

    private static DataGridView CreateLogGrid()
    {
        var grid = new DataGridView
        {
            AccessibleName = "Log entries",
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            BackgroundColor = SystemColors.Window,
            ForeColor = SystemColors.WindowText,
            GridColor = SystemColors.ControlDark,
            TabIndex = 10,
            Margin = new Padding(0),
        };

        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Timestamp", HeaderText = "Timestamp", FillWeight = 22F, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Source", HeaderText = "Source", FillWeight = 9F, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Level", HeaderText = "Level", FillWeight = 11F, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Event", HeaderText = "Event", FillWeight = 12F, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "ActionId", HeaderText = "Action ID", FillWeight = 16F, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Result", HeaderText = "Result", FillWeight = 10F, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Message", HeaderText = "Message", FillWeight = 32F, SortMode = DataGridViewColumnSortMode.NotSortable });

        return grid;
    }

    private void PopulateGrid(IReadOnlyList<LoadedLogEntry> entries)
    {
        logGrid.SuspendLayout();
        try
        {
            logGrid.Rows.Clear();
            if (entries.Count == 0)
            {
                return;
            }

            var rows = new DataGridViewRow[entries.Count];
            for (var i = 0; i < entries.Count; i++)
            {
                var item = entries[i];
                var entry = item.Entry;
                var row = new DataGridViewRow();
                row.CreateCells(
                    logGrid,
                    entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff zzz"),
                    item.Source,
                    entry.Level.ToString(),
                    entry.Event ?? string.Empty,
                    entry.ActionId ?? string.Empty,
                    entry.Result ?? string.Empty,
                    entry.Message ?? string.Empty);
                row.Tag = item;
                rows[i] = row;
            }

            logGrid.Rows.AddRange(rows);
            if (logGrid.Rows.Count > 0)
            {
                logGrid.Rows[0].Selected = true;
            }
        }
        finally
        {
            logGrid.ResumeLayout(performLayout: true);
        }
    }

    private void UpdateReadStatusText()
    {
        if (lastReadResult is null)
        {
            statusLabel.Text = "No logs loaded yet.";
            return;
        }

        var builder = new StringBuilder();
        builder.Append($"Showing {filteredEntries.Count} of {allEntries.Count} entries from {lastReadResult.FilesReadCount} file(s)");
        if (lastReadResult.MalformedLineCount > 0)
        {
            builder.Append($"; {lastReadResult.MalformedLineCount} malformed line(s) skipped");
        }

        if (lastReadResult.Warnings.Count > 0)
        {
            builder.Append($"; {lastReadResult.Warnings.Count} warning(s)");
        }

        builder.Append('.');
        statusLabel.Text = builder.ToString();
    }

    private void UpdateDetailPane()
    {
        if (logGrid.SelectedRows.Count == 0 || logGrid.SelectedRows[0].Tag is not LoadedLogEntry item)
        {
            detailTextBox.Text = string.Empty;
            return;
        }

        var entry = item.Entry;
        var sb = new StringBuilder();
        sb.AppendLine($"Timestamp: {entry.Timestamp:O}");
        sb.AppendLine($"Source:    {item.Source} ({Path.GetFileName(item.FilePath)}:{item.LineNumber})");
        sb.AppendLine($"Level:     {entry.Level}");
        AppendOptionalField(sb, "Event", entry.Event);
        AppendOptionalField(sb, "ActionId", entry.ActionId);
        AppendOptionalField(sb, "DeviceKey", entry.DeviceKey);
        AppendOptionalField(sb, "Trigger", entry.Trigger);
        AppendOptionalField(sb, "Layer", FormatLayerDisplay(entry.Layer));
        if (entry.DurationMs.HasValue)
        {
            sb.AppendLine($"Duration:  {entry.DurationMs.Value:0.###} ms");
        }

        AppendOptionalField(sb, "Result", entry.Result);
        AppendOptionalField(sb, "Mechanism", entry.Mechanism);
        AppendOptionalField(sb, "Failure", entry.Failure);
        AppendOptionalField(sb, "Message", entry.Message);
        AppendOptionalField(sb, "Detail", entry.Detail);

        detailTextBox.Text = sb.ToString();
    }

    private static void AppendOptionalField(StringBuilder sb, string label, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            sb.AppendLine($"{label + ":",-11} {value}");
        }
    }

    internal static string FormatLayerDisplay(string? layer) => layer switch
    {
        "L1OperatingSystem" => "Software / OS",
        "L2Device" => "Hardware disable",
        "UserSession" => "User session",
        _ => layer ?? string.Empty,
    };

    private void CancelRefresh() => CancelPending(refreshCts);

    private void CancelExport() => CancelPending(exportCts);

    private static void CancelPending(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed by completing task.
        }
    }

    private string? DefaultPickExportPath()
    {
        using var dialog = new SaveFileDialog
        {
            Title = "Export Diagnostics Bundle",
            Filter = "Zip archives (*.zip)|*.zip",
            DefaultExt = "zip",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"devicecontrol-logs-{DateTime.UtcNow:yyyyMMdd-HHmmss}.zip",
        };

        return dialog.ShowDialog(FindForm()) == DialogResult.OK
            ? dialog.FileName
            : null;
    }

    private void OnConfigLogLevelChanged(object? sender, EventArgs e)
    {
        if (IsLoading)
        {
            return;
        }

        SetDirty(true);
    }

    private async void OnRefreshButtonClicked(object? sender, EventArgs e)
    {
        try
        {
            await RefreshAsync();
        }
        catch (Exception)
        {
        }
    }

    private async void OnExportButtonClicked(object? sender, EventArgs e)
    {
        try
        {
            await ExportBundleAsync();
        }
        catch (Exception)
        {
        }
    }

    private void OnFilterControlChanged(object? sender, EventArgs e) => ApplyActiveFilters();

    private void OnClearFiltersClicked(object? sender, EventArgs e)
    {
        sourceFilterComboBox.SelectedIndex = 0;
        levelFilterComboBox.SelectedIndex = 0;
        exactLevelCheckBox.Checked = false;
        actionIdFilterTextBox.Text = string.Empty;
        resultFilterTextBox.Text = string.Empty;
        searchTextBox.Text = string.Empty;
    }

    private void OnLogGridSelectionChanged(object? sender, EventArgs e) => UpdateDetailPane();

    private sealed record LevelFilterOption(string Label, LogLevel? Level)
    {
        public override string ToString() => Label;
    }
}
