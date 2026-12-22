namespace TaskManager;

public partial class Form1
{
    private readonly InspectorPanel processInspector = new("Select a process to see its command line, file details and signature.");
    private readonly InspectorPanel historyInspector = new("Select an entry to see what ran: its command line, file details and signature.");
    private readonly InspectorPanel startupInspector = new("Select a startup item to see its full command and the file it runs.");
    private readonly InspectorPanel tasksInspector = new("Select a task to see its full command and the file it runs.");
    private readonly List<SplitContainer> inspectorSplits = [];
    private long? lastHistoryInspectorId;
    private object? lastStartupInspectorEntry;
    private object? lastTasksInspectorEntry;

    private void SetupInspectors()
    {
        SetupConnectionGrid();
        processInspector.Dock = DockStyle.Fill;
        processesSplitContainer.Panel2.Controls.Add(processInspector);
        inspectorSplits.Add(processesSplitContainer);

        AddInspector(processHistoryTabPage, processHistoryGrid, historyInspector);
        foreach (var inspector in new[] { processInspector, historyInspector, startupInspector, tasksInspector })
        {
            // Inspectors float as rounded cards on the content layer.
            inspector.Resize += (_, _) => RoundCorners(inspector, Drawing.Scale(this, 10));
            inspector.CloseRequested += (_, _) => SetDetailsHidden(true);
        }

        AddInspector(startupTabPage, startupGrid, startupInspector);
        AddInspector(tasksTabPage, tasksGrid, tasksInspector);

        processHistoryGrid.SelectionChanged += (_, _) => UpdateHistoryInspector();
        startupGrid.SelectionChanged += (_, _) => UpdateStartupInspector();
        tasksGrid.SelectionChanged += (_, _) => UpdateTasksInspector();

        // Long commands scroll horizontally instead of being cut off by a fill-width column.
        foreach (var grid in new[] { processGrid, processHistoryGrid })
        {
            grid.ScrollBars = ScrollBars.Both;
            foreach (DataGridViewColumn column in grid.Columns)
            {
                column.AutoSizeMode = DataGridViewAutoSizeColumnMode.None;
            }
        }

        foreach (var grid in new[] { startupGrid, tasksGrid })
        {
            grid.ScrollBars = ScrollBars.Both;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None;
        }

        foreach (var grid in new[] { processGrid, processHistoryGrid, startupGrid, tasksGrid })
        {
            grid.Paint += PaintScrollBarCorner;
        }
    }

    /// <summary>The square where both scrollbars meet is drawn in the light system colour; paint it dark.</summary>
    private static void PaintScrollBarCorner(object? sender, PaintEventArgs e)
    {
        if (sender is not DataGridView grid)
        {
            return;
        }

        var vertical = grid.Controls.OfType<VScrollBar>().FirstOrDefault(bar => bar.Visible);
        var horizontal = grid.Controls.OfType<HScrollBar>().FirstOrDefault(bar => bar.Visible);
        if (vertical is null || horizontal is null)
        {
            return;
        }

        using var brush = new SolidBrush(Theme.Background);
        e.Graphics.FillRectangle(brush, vertical.Left, horizontal.Top, vertical.Width, horizontal.Height);
    }

    private void AddInspector(TabPage page, DataGridView grid, InspectorPanel inspector)
    {
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            FixedPanel = FixedPanel.Panel2,
            SplitterWidth = Drawing.Scale(this, 14),
            BackColor = Theme.Background
        };

        page.Controls.Remove(grid);
        grid.Dock = DockStyle.Fill;
        split.Panel1.Controls.Add(grid);
        inspector.Dock = DockStyle.Fill;
        split.Panel2.Controls.Add(inspector);
        page.Controls.Add(split);
        split.BringToFront();
        inspectorSplits.Add(split);
    }

    private void ConfigureInspectorSplits()
    {
        foreach (var split in inspectorSplits)
        {
            ConfigureInspectorSplit(split);
        }
    }

    /// <summary>Keeps the inspector around 440px wide while leaving the grid most of the window.</summary>
    private static void ConfigureInspectorSplit(SplitContainer split)
    {
        var available = split.Width - split.SplitterWidth;
        if (available < 400)
        {
            return;
        }

        var inspectorWidth = Math.Clamp(available / 3, 320, 460);
        try
        {
            split.Panel1MinSize = 200;
            split.Panel2MinSize = 280;
            var distance = available - inspectorWidth;
            if (split.SplitterDistance != distance && distance > split.Panel1MinSize && distance < available - split.Panel2MinSize + 1)
            {
                split.SplitterDistance = distance;
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void UpdateSelectedProcessDetails()
    {
        UpdateDetailsVisibility();
        var state = GetSelectedProcessState();
        UpdateProcessContextMenuState();
        if (state is null)
        {
            processInspector.ShowEmpty();
            lastRenderedDetailsPid = null;
            return;
        }

        processInspector.SetHeader(
            state.Name,
            state.IsExited
                ? $"PID {state.ProcessId}  \u00B7  closed at {state.ExitedAtUtc?.ToLocalTime():T}"
                : $"PID {state.ProcessId}  \u00B7  running");
        processInspector.SetOverview(
            ("Process", state.ProcessName),
            ("Services", DescribeHostedServices(state.ProcessId)),
            ("PID", state.ProcessId.ToString()),
            ("Parent", DescribeParent(state.ParentProcessId)),
            ("Started", FormatStartTime(state.StartTimeTicks)),
            ("CPU", $"{state.CpuPercent:N1}%"),
            ("Memory", FormatMemoryColumn(state.WorkingSetBytes)),
            ("Disk", FormatThroughputColumn(state.DiskBytesPerSecond)),
            ("Network", processRuntimeMetricsProvider.IsNetworkTracing
                ? FormatThroughputColumn(state.NetworkBytesPerSecond)
                : $"{state.NetworkConnectionCount} connection(s)"),
            ("Transferred", processRuntimeMetricsProvider.IsNetworkTracing
                ? $"{FormatTransferTotal(state.NetworkUploadedBytes + state.NetworkDownloadedBytes)}  (sent {FormatTransferTotal(state.NetworkUploadedBytes)}, received {FormatTransferTotal(state.NetworkDownloadedBytes)})"
                : "Needs administrator rights"));
        processInspector.SetCommandLine(string.IsNullOrWhiteSpace(state.CommandLine)
            ? state.IsExited ? "Unavailable (process exited before it was read)" : "Loading..."
            : state.CommandLine);

        if (lastRenderedDetailsPid == state.ProcessId)
        {
            return;
        }

        lastRenderedDetailsPid = state.ProcessId;
        _ = LoadSelectedProcessDetailsAsync(state);
    }

    private async Task LoadSelectedProcessDetailsAsync(ProcessNodeState state)
    {
        var path = state.ExecutablePath;
        if (!state.IsExited && string.IsNullOrWhiteSpace(path))
        {
            path = await Task.Run(() => NativeProcessMethods.TryGetProcessPath(state.ProcessId));
            state.ExecutablePath = path ?? state.ExecutablePath;
        }

        if (GetSelectedProcessState()?.ProcessId != state.ProcessId)
        {
            return;
        }

        var fileTask = ShowFileAsync(processInspector, path, BinarySecurityInspector.DescribeMissingImage(state, path));

        var commandLine = await EnsureCommandLineLoadedAsync(state);
        state.CommandLine = commandLine;
        processCommandLineCache[state.ProcessId] = commandLine;
        if (GetSelectedProcessState()?.ProcessId == state.ProcessId)
        {
            processInspector.SetCommandLine(commandLine);
        }

        InvalidateCommandLineColumn();
        await fileTask;
        LogCall("Binary", "Inspect", $"{state.Name} ({state.ProcessId})");
    }

    private void UpdateHistoryInspector()
    {
        UpdateDetailsVisibility();
        if (processHistoryGrid.CurrentCell is null || !TryGetProcessHistoryRow(processHistoryGrid.CurrentCell.RowIndex, out var row))
        {
            historyInspector.ShowEmpty();
            lastHistoryInspectorId = null;
            return;
        }

        var entry = row.Entry;
        var lifetime = (entry.ClosedAtLocal ?? DateTime.Now) - entry.StartedAtLocal;
        historyInspector.SetHeader(
            entry.Name,
            entry.ClosedAtLocal.HasValue
                ? $"PID {entry.ProcessId}  \u00B7  closed after {FormatDuration(lifetime)}"
                : $"PID {entry.ProcessId}  \u00B7  running for {FormatDuration(lifetime)}");

        var parentText = entry.ParentHistoryId is long parentId && processHistoryById.TryGetValue(parentId, out var parent)
            ? $"{parent.Name} ({parent.ProcessId})"
            : entry.ParentProcessId?.ToString() ?? "-";
        historyInspector.SetOverview(
            ("Process", entry.ProcessName),
            ("PID", entry.ProcessId.ToString()),
            ("Parent", parentText),
            ("Status", entry.Status),
            ("Started", entry.StartedAtLocal.ToString("yyyy-MM-dd HH:mm:ss")),
            ("Closed", entry.ClosedAtLocal?.ToString("yyyy-MM-dd HH:mm:ss") ?? "-"),
            ("Seen", entry.WasSeenAfterLaunch ? "Launched while TaskManager was running" : "Already running when TaskManager started"));
        historyInspector.SetCommandLine(entry.CommandLine);

        if (lastHistoryInspectorId == entry.Id)
        {
            return;
        }

        lastHistoryInspectorId = entry.Id;
        var path = entry.BinaryPath is "Unavailable" or "" ? null : entry.BinaryPath;
        _ = ShowFileAsync(historyInspector, path, "path was not captured (access denied, or the process exited too quickly)");
    }

    private void UpdateStartupInspector()
    {
        UpdateDetailsVisibility();
        if (startupGrid.CurrentRow?.Tag is not StartupEntry entry)
        {
            startupInspector.ShowEmpty();
            lastStartupInspectorEntry = null;
            return;
        }

        startupInspector.SetHeader(entry.Name, entry.Type);
        startupInspector.SetOverview(
            ("Scope", entry.Scope),
            ("Type", entry.Type),
            ("Runs", entry.NextExecutionTime),
            ("Last run", entry.LastRunTime),
            ("Location", entry.Location));
        startupInspector.SetCommandLine(entry.Command);

        if (ReferenceEquals(lastStartupInspectorEntry, entry))
        {
            return;
        }

        lastStartupInspectorEntry = entry;
        _ = ShowResolvedFileAsync(startupInspector, entry.Command);
    }

    private void UpdateTasksInspector()
    {
        UpdateDetailsVisibility();
        if (tasksGrid.CurrentRow?.Tag is not StartupEntry entry)
        {
            tasksInspector.ShowEmpty();
            lastTasksInspectorEntry = null;
            return;
        }

        tasksInspector.SetHeader(entry.Name.TrimStart('\\'), "Scheduled task");
        tasksInspector.SetOverview(
            ("Task", entry.Name),
            ("Trigger", "At logon / startup"),
            ("Last run", entry.LastRunTime),
            ("Next run", entry.NextExecutionTime));
        tasksInspector.SetCommandLine(entry.Command);

        if (ReferenceEquals(lastTasksInspectorEntry, entry))
        {
            return;
        }

        lastTasksInspectorEntry = entry;
        _ = ShowResolvedFileAsync(tasksInspector, entry.Command);
    }

    private async Task ShowFileAsync(InspectorPanel inspector, string? path, string missingReason)
    {
        var token = inspector.BeginFile(path);
        var details = await GetBinaryDetailsAsync(path, missingReason);
        inspector.SetFile(token, details);
    }

    private async Task ShowResolvedFileAsync(InspectorPanel inspector, string command)
    {
        var token = inspector.BeginFile("Resolving...");
        var path = await Task.Run(() => CommandLineParser.ResolveExecutable(command));
        var missingReason = command.Trim().Equals("COM handler", StringComparison.OrdinalIgnoreCase)
            ? "COM handler task: it activates a registered COM object instead of running a command"
            : "could not find the file this command runs";
        var details = await GetBinaryDetailsAsync(path, missingReason);
        inspector.SetFile(token, details);
    }

    private async Task<BinarySecurityDetails> GetBinaryDetailsAsync(string? path, string missingReason)
    {
        if (!string.IsNullOrWhiteSpace(path)
            && binaryDetailsCache.TryGetValue(path, out var cached)
            && cached.LastWriteTimeUtc == SafeLastWriteTimeUtc(path))
        {
            return cached;
        }

        BinarySecurityDetails details;
        try
        {
            details = await Task.Run(() => BinarySecurityInspector.ReadDetails(path, missingReason));
        }
        catch (Exception ex)
        {
            details = BinarySecurityInspector.ReadDetails(null, $"inspection failed: {ex.Message}");
        }

        if (!string.IsNullOrWhiteSpace(details.Path) && details.LastWriteTimeUtc.HasValue)
        {
            binaryDetailsCache[details.Path] = details;
        }

        return details;
    }

    private static DateTime? SafeLastWriteTimeUtc(string path)
    {
        try
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
        }
        catch
        {
            return null;
        }
    }

    private string DescribeParent(int? parentProcessId)
    {
        if (parentProcessId is not int parentPid)
        {
            return "-";
        }

        return processStates.TryGetValue(parentPid, out var parent)
            ? $"{parent.Name} ({parentPid}){(parent.IsExited ? " - exited" : string.Empty)}"
            : $"{parentPid} (no longer running)";
    }

    private static string FormatStartTime(long startTimeTicks)
    {
        if (startTimeTicks <= 0)
        {
            return "Unavailable";
        }

        var started = DateTime.FromFileTime(startTimeTicks);
        return $"{started:yyyy-MM-dd HH:mm:ss}  ({FormatDuration(DateTime.Now - started)} ago)";
    }

    /// <summary>Running byte total, e.g. "0 B", "512 KB", "1.4 GB".</summary>
    internal static string FormatTransferTotal(ulong bytes)
    {
        return bytes switch
        {
            0 => "0 B",
            >= 1024UL * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024):N2} GB",
            >= 1024UL * 1024 => $"{bytes / (1024d * 1024):N1} MB",
            >= 1024UL => $"{bytes / 1024d:N0} KB",
            _ => $"{bytes} B"
        };
    }

    internal static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        return duration.TotalDays >= 1
            ? $"{(int)duration.TotalDays}d {duration.Hours}h"
            : duration.TotalHours >= 1
                ? $"{(int)duration.TotalHours}h {duration.Minutes}m"
                : duration.TotalMinutes >= 1
                    ? $"{(int)duration.TotalMinutes}m {duration.Seconds}s"
                    : $"{Math.Max(0, (int)duration.TotalSeconds)}s";
    }

    /// <summary>
    /// Sizes a text column to its longest value so the grid can scroll horizontally to the end of
    /// it, while still filling any spare width when every value is short.
    /// </summary>
    private static void FitColumnToContent(DataGridView grid, string columnName, IEnumerable<string?> values)
    {
        var column = grid.Columns[columnName];
        if (column is null)
        {
            return;
        }

        var longest = string.Empty;
        foreach (var value in values)
        {
            if (value is not null && value.Length > longest.Length)
            {
                longest = value;
            }
        }

        var font = column.DefaultCellStyle.Font ?? grid.DefaultCellStyle.Font ?? grid.Font;
        var needed = longest.Length == 0
            ? column.MinimumWidth
            : TextRenderer.MeasureText(longest, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + 32;

        var otherColumnsWidth = 0;
        foreach (DataGridViewColumn other in grid.Columns)
        {
            if (other.Visible && other != column)
            {
                otherColumnsWidth += other.Width;
            }
        }

        var spare = grid.ClientSize.Width - otherColumnsWidth - SystemInformation.VerticalScrollBarWidth;
        var target = Math.Clamp(Math.Max(needed, spare), Math.Max(column.MinimumWidth, 120), 65000);
        if (Math.Abs(column.Width - target) > 24)
        {
            column.Width = target;
        }
    }

    /// <summary>Sizes a column so its longest value is shown in full (paths), within sensible bounds.</summary>
    private static void FitColumnWidth(DataGridView grid, string columnName, IEnumerable<string?> values)
    {
        var column = grid.Columns[columnName];
        if (column is null)
        {
            return;
        }

        var longest = values.Where(value => value is not null).OrderByDescending(value => value!.Length).FirstOrDefault() ?? string.Empty;
        var font = column.DefaultCellStyle.Font ?? grid.DefaultCellStyle.Font ?? grid.Font;
        var needed = TextRenderer.MeasureText(longest, font, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + Drawing.Scale(grid, 32);
        var target = Math.Clamp(needed, Drawing.Scale(grid, 160), Drawing.Scale(grid, 1100));
        if (Math.Abs(column.Width - target) > 24)
        {
            column.Width = target;
        }
    }

    private void SizeStaticGridColumns(DataGridView grid, string commandColumnName)
    {
        grid.AutoResizeColumns(DataGridViewAutoSizeColumnsMode.AllCells);
        foreach (DataGridViewColumn column in grid.Columns)
        {
            if (column.Name == commandColumnName)
            {
                continue;
            }

            // The first column is the name: it gets twice the room of the others so long
            // names such as \Microsoft\Windows\... task paths are readable.
            column.Width = column.Index == 0
                ? Math.Clamp(column.Width + Drawing.Scale(grid, 40), Drawing.Scale(grid, 420), Drawing.Scale(grid, 760))
                : Math.Clamp(column.Width, 90, 380);
        }

        FitColumnToContent(grid, commandColumnName, grid.Rows.Cast<DataGridViewRow>().Select(row => row.Cells[commandColumnName].Value as string));
    }
}
