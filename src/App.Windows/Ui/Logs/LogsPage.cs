using System.Text;
using DeviceControl.Core.Logging;
using DeviceControl.Core.Models;

namespace DeviceControl.App.Windows.Ui.Logs;

/// <summary>
/// Settings page for viewing local application/service logs, configuring log verbosity,
/// filtering entries, and exporting a local diagnostics zip bundle.
/// </summary>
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

    /// <summary>
    /// Initializes the Logs page backed by <paramref name="services"/>.
    /// </summary>
    /// <param name="services">Host services providing config path and log directories.</param>
    /// <param name="pickExportPath">
    /// Optional delegate returning a target <c>.zip</c> path for exports; defaults to a
    /// <see cref="SaveFileDialog"/> prompt.
    /// </param>
    public LogsPage(ISettingsHostServices services, Func<string?>? pickExportPath = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        this.services = services;
        this.pickExportPath = pickExportPath ?? DefaultPickExportPath;

        SuspendLayout();

        BackColor = SystemColors.Control;
        ForeColor = SystemColors.ControlText;

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        // Row 0: Logging level setting + Refresh / Export Bundle actions.
        var headerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(0),
        };
        headerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        headerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        headerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var loggingSettingFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };

        var logLevelLabel = new Label
        {
            Text = "Log &Level:",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 6, 6, 4),
        };

        logLevelComboBox = new ComboBox
        {
            AccessibleName = "Config log level",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 130,
            TabIndex = 0,
            Margin = new Padding(0, 2, 12, 2),
        };
        foreach (var level in Enum.GetValues<ConfigLogLevel>())
        {
            logLevelComboBox.Items.Add(level);
        }

        logLevelComboBox.SelectedItem = ConfigLogLevel.Info;
        logLevelComboBox.SelectedIndexChanged += OnConfigLogLevelChanged;

        loggingSettingFlow.Controls.Add(logLevelLabel);
        loggingSettingFlow.Controls.Add(logLevelComboBox);

        var actionFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };

        refreshButton = new Button
        {
            Text = "&Refresh",
            AccessibleName = "Refresh logs",
            AutoSize = true,
            MinimumSize = new Size(88, 28),
            TabIndex = 1,
            Margin = new Padding(0, 0, 8, 0),
        };
        refreshButton.Click += OnRefreshButtonClicked;

        exportButton = new Button
        {
            Text = "&Export Bundle...",
            AccessibleName = "Export bundle",
            AutoSize = true,
            MinimumSize = new Size(120, 28),
            TabIndex = 2,
            Margin = new Padding(0),
        };
        exportButton.Click += OnExportButtonClicked;

        actionFlow.Controls.Add(refreshButton);
        actionFlow.Controls.Add(exportButton);

        headerLayout.Controls.Add(loggingSettingFlow, 0, 0);
        headerLayout.Controls.Add(actionFlow, 1, 0);

        // Row 1: Filter controls.
        var filterFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 6),
            Padding = new Padding(0),
        };

        var sourceLabel = new Label
        {
            Text = "Source:",
            AutoSize = true,
            Margin = new Padding(0, 6, 4, 4),
        };
        sourceFilterComboBox = new ComboBox
        {
            AccessibleName = "Source filter",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 92,
            TabIndex = 3,
            Margin = new Padding(0, 2, 10, 2),
        };
        sourceFilterComboBox.Items.AddRange(new object[]
        {
            LogFilterCriteria.AllSource,
            LogFilterCriteria.AppSource,
            LogFilterCriteria.ServiceSource,
        });
        sourceFilterComboBox.SelectedIndex = 0;
        sourceFilterComboBox.SelectedIndexChanged += OnFilterControlChanged;

        var levelFilterLabel = new Label
        {
            Text = "Severity:",
            AutoSize = true,
            Margin = new Padding(0, 6, 4, 4),
        };
        levelFilterComboBox = new ComboBox
        {
            AccessibleName = "Severity filter",
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = 112,
            TabIndex = 4,
            Margin = new Padding(0, 2, 6, 2),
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

        exactLevelCheckBox = new CheckBox
        {
            Text = "Exact",
            AccessibleName = "Exact level match",
            AutoSize = true,
            TabIndex = 5,
            Margin = new Padding(0, 5, 10, 2),
        };
        exactLevelCheckBox.CheckedChanged += OnFilterControlChanged;

        var actionIdLabel = new Label
        {
            Text = "Action:",
            AutoSize = true,
            Margin = new Padding(0, 6, 4, 4),
        };
        actionIdFilterTextBox = new TextBox
        {
            AccessibleName = "Action ID filter",
            PlaceholderText = "Action ID",
            Width = 110,
            TabIndex = 6,
            Margin = new Padding(0, 2, 10, 2),
        };
        actionIdFilterTextBox.TextChanged += OnFilterControlChanged;

        var resultLabel = new Label
        {
            Text = "Result:",
            AutoSize = true,
            Margin = new Padding(0, 6, 4, 4),
        };
        resultFilterTextBox = new TextBox
        {
            AccessibleName = "Result filter",
            PlaceholderText = "Ok / Failed",
            Width = 90,
            TabIndex = 7,
            Margin = new Padding(0, 2, 10, 2),
        };
        resultFilterTextBox.TextChanged += OnFilterControlChanged;

        var searchLabel = new Label
        {
            Text = "Search:",
            AutoSize = true,
            Margin = new Padding(0, 6, 4, 4),
        };
        searchTextBox = new TextBox
        {
            AccessibleName = "Search logs",
            PlaceholderText = "Event, message, detail...",
            Width = 160,
            TabIndex = 8,
            Margin = new Padding(0, 2, 8, 2),
        };
        searchTextBox.TextChanged += OnFilterControlChanged;

        clearFiltersButton = new Button
        {
            Text = "Clear",
            AccessibleName = "Clear filters",
            AutoSize = true,
            MinimumSize = new Size(64, 24),
            TabIndex = 9,
            Margin = new Padding(0, 1, 0, 2),
        };
        clearFiltersButton.Click += OnClearFiltersClicked;

        filterFlow.Controls.Add(sourceLabel);
        filterFlow.Controls.Add(sourceFilterComboBox);
        filterFlow.Controls.Add(levelFilterLabel);
        filterFlow.Controls.Add(levelFilterComboBox);
        filterFlow.Controls.Add(exactLevelCheckBox);
        filterFlow.Controls.Add(actionIdLabel);
        filterFlow.Controls.Add(actionIdFilterTextBox);
        filterFlow.Controls.Add(resultLabel);
        filterFlow.Controls.Add(resultFilterTextBox);
        filterFlow.Controls.Add(searchLabel);
        filterFlow.Controls.Add(searchTextBox);
        filterFlow.Controls.Add(clearFiltersButton);

        // Row 2: Status / export path banner label.
        statusLabel = new Label
        {
            AccessibleName = "Logs status",
            AutoSize = true,
            Dock = DockStyle.Fill,
            ForeColor = SystemColors.ControlText,
            Margin = new Padding(0, 0, 0, 6),
            Text = "No logs loaded yet.",
        };

        // Row 3: Grid + Detail pane.
        var viewerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        viewerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        viewerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 68F));
        viewerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 32F));

        logGrid = CreateLogGrid();
        logGrid.SelectionChanged += OnLogGridSelectionChanged;

        detailTextBox = new TextBox
        {
            AccessibleName = "Log entry detail",
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = SystemColors.Window,
            ForeColor = SystemColors.WindowText,
            TabIndex = 11,
            Margin = new Padding(0, 6, 0, 0),
        };

        viewerLayout.Controls.Add(logGrid, 0, 0);
        viewerLayout.Controls.Add(detailTextBox, 0, 1);

        rootLayout.Controls.Add(headerLayout, 0, 0);
        rootLayout.Controls.Add(filterFlow, 0, 1);
        rootLayout.Controls.Add(statusLabel, 0, 2);
        rootLayout.Controls.Add(viewerLayout, 0, 3);

        Controls.Add(rootLayout);

        ResumeLayout(performLayout: true);
    }

    /// <inheritdoc />
    public override string PageId => "logs";

    /// <inheritdoc />
    public override string Title => "Logs";

    /// <inheritdoc />
    public override int SortOrder => 50;

    /// <summary>Selected configuration log level from the settings dropdown.</summary>
    public ConfigLogLevel SelectedConfigLogLevel =>
        logLevelComboBox.SelectedItem is ConfigLogLevel level ? level : ConfigLogLevel.Info;

    /// <summary>All loaded entries from the most recent refresh.</summary>
    public IReadOnlyList<LoadedLogEntry> AllEntries => allEntries;

    /// <summary>Currently visible entries after applying active filter criteria.</summary>
    public IReadOnlyList<LoadedLogEntry> FilteredEntries => filteredEntries;

    /// <summary>Metadata from the most recent log read operation, if any.</summary>
    public LogReadResult? LastReadResult => lastReadResult;

    /// <summary>Metadata from the most recent bundle export operation, if any.</summary>
    public LogExportResult? LastExportResult => lastExportResult;

    /// <summary>Local output path of the most recent bundle export, if any.</summary>
    public string? LastExportPath => lastExportResult?.OutputPath;

    /// <inheritdoc />
    public override void LoadFromConfig(ConfigDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        ExecuteLoad(() =>
        {
            logLevelComboBox.SelectedItem = document.Settings.Logging.Level;
        });
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
    public override void OnNavigatedTo()
    {
        base.OnNavigatedTo();
        _ = RefreshAsync();
    }

    /// <inheritdoc />
    public override void OnNavigatedFrom()
    {
        base.OnNavigatedFrom();
        CancelRefresh();
    }

    /// <summary>
    /// Builds the current <see cref="LogFilterCriteria"/> from the filter UI controls.
    /// </summary>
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

    /// <summary>
    /// Reloads logs asynchronously from disk without blocking the UI thread.
    /// </summary>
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

    /// <summary>
    /// Prompts for a local <c>.zip</c> path and exports a sanitized diagnostics bundle asynchronously.
    /// </summary>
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

    /// <summary>Applies the current filter controls to <see cref="AllEntries"/> and refreshes the grid.</summary>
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

    /// <inheritdoc />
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
        AppendOptionalField(sb, "Layer", entry.Layer);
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

    private async void OnRefreshButtonClicked(object? sender, EventArgs e) => await RefreshAsync();

    private async void OnExportButtonClicked(object? sender, EventArgs e) => await ExportBundleAsync();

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
