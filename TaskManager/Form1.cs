using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Win32;

namespace TaskManager;

public partial class Form1 : Form
{
    private readonly Dictionary<int, ProcessNodeState> processStates = [];
    private readonly List<ProcessHistoryEntry> processHistoryEntries = [];
    private readonly Dictionary<int, ProcessHistoryEntry> activeProcessHistoryEntries = [];
    private readonly Dictionary<long, ProcessHistoryEntry> processHistoryById = [];
    private readonly Dictionary<string, BinarySecurityDetails> binaryDetailsCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, string> processCommandLineCache = [];
    private readonly Dictionary<ConnectionRecordKey, ConnectionRecord> connectionRecords = [];
    private readonly ToolStripMenuItem endProcessTreeToolStripMenuItem = new();
    private readonly HashSet<string> pendingDnsLookups = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> resolvedHostNames = new(StringComparer.OrdinalIgnoreCase);
    private bool connectionGridDirty;
    private readonly List<ProcessRowEntry> processRows = [];
    private readonly List<ProcessHistoryRowEntry> processHistoryRows = [];
    private readonly HashSet<int> collapsedProcessIds = [];
    private readonly HashSet<long> collapsedProcessHistoryIds = [];
    private readonly ProcessRuntimeMetricsProvider processRuntimeMetricsProvider = new();
    private readonly SemaphoreSlim commandLineLoadLimiter = new(2, 2);
    private readonly Dictionary<int, Task<string>> commandLineLoadTasks = [];
    private readonly object commandLineLoadSync = new();
    private readonly System.Windows.Forms.Timer refreshTimer = new() { Interval = 1000 };
    private readonly DateTime appStartedUtc = DateTime.UtcNow;
    private readonly string processNameColumnName = "ProcessNameColumn";
    private readonly string processCommandLineColumnName = "CommandLineColumn";
    private long nextProcessHistoryId = 1;
    private string? processSortColumnName;
    private SortOrder processSortOrder = SortOrder.None;
    private bool isRefreshingProcesses;
    private bool isRefreshingStartup;
    private bool isRefreshingTasks;
    private bool isRefreshingServices;
    private bool isRefreshingConnections;
    private bool isRebuildingProcessGrid;
    private int? lastRenderedDetailsPid;

    public Form1()
    {
        InitializeComponent();
        ApplyWindowIcon();
        ApplyWindowChrome();
        Load += (_, _) => ConfigureInspectorSplits();
        Resize += (_, _) => ConfigureInspectorSplits();
        mainTabControl.SelectedIndexChanged += mainTabControl_SelectedIndexChanged;
        processGrid.SelectionChanged += processGrid_SelectionChanged;
        processGrid.CellMouseDown += processGrid_CellMouseDown;
        processGrid.CellMouseClick += processGrid_CellMouseClick;
        processGrid.CellFormatting += processGrid_CellFormatting;
        processHistoryGrid.CellFormatting += processHistoryGrid_CellFormatting;
        processGrid.CellValueNeeded += processGrid_CellValueNeeded;
        processGrid.ColumnHeaderMouseClick += processGrid_ColumnHeaderMouseClick;
        processGrid.Scroll += processGrid_Scroll;
        processHistoryGrid.CellMouseClick += processHistoryGrid_CellMouseClick;
        processHistoryGrid.ColumnHeaderMouseClick += processHistoryGrid_ColumnHeaderMouseClick;
        foreach (DataGridViewColumn column in processHistoryGrid.Columns)
        {
            column.SortMode = DataGridViewColumnSortMode.Programmatic;
        }
        processGrid.VirtualMode = true;
        processHistoryGrid.VirtualMode = true;
        processHistoryGrid.CellValueNeeded += processHistoryGrid_CellValueNeeded;
        var processNameColumn = processGrid.Columns[processNameColumnName];
        if (processNameColumn is not null)
        {
            processNameColumn.DefaultCellStyle.ForeColor = Color.FromArgb(148, 163, 184);
        }

        EnableDoubleBuffering(processGrid);
        EnableDoubleBuffering(processHistoryGrid);
        EnableDoubleBuffering(callsGrid);

        endProcessTreeToolStripMenuItem.Text = "End Process Tree";
        endProcessTreeToolStripMenuItem.Click += (_, _) => EndSelectedProcess(entireTree: true);
        processContextMenu.Items.Insert(1, endProcessTreeToolStripMenuItem);
        endTaskToolStripMenuItem.ShortcutKeyDisplayString = "Del";
        processGrid.KeyDown += processGrid_KeyDown;
        if (!IsElevated)
        {
            var restartAsAdminItem = new ToolStripMenuItem("Restart as Administrator", null, (_, _) => RestartAsAdministrator());
            fileToolStripMenuItem.DropDownItems.Insert(0, restartAsAdminItem);
            fileToolStripMenuItem.DropDownItems.Insert(1, new ToolStripSeparator());
        }

        Text = IsElevated ? "TaskManager (Administrator)" : "TaskManager";
        KeyPreview = true;
        KeyDown += Form1_KeyDown;
        // Show the pause as soon as Ctrl goes down or up, not only at the next refresh tick.
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.ControlKey)
            {
                SetRefreshPaused(true);
            }
        };
        KeyUp += (_, e) =>
        {
            if (e.KeyCode == Keys.ControlKey)
            {
                SetRefreshPaused(false);
            }
        };
        Deactivate += (_, _) => SetRefreshPaused(false);
        SetupInspectors();
        ApplyModernTheme();
        SetupModernGrids();
        SetupStartupToggles();
        BuildModernShell();
        refreshTimer.Tick += async (_, _) =>
        {
            // Holding Ctrl freezes the lists so rows stay still while you read or click them.
            if ((ModifierKeys & Keys.Control) == Keys.Control && ContainsFocus)
            {
                SetRefreshPaused(true);
                return;
            }

            SetRefreshPaused(false);
            await RefreshProcessesAsync();
        };
        refreshTimer.Start();
        Shown += async (_, _) =>
        {
            // Start with keyboard focus outside the lists: a grid that gets focus selects its first row.
            ActiveControl = null;
            await BeginInitialLoadAsync();
        };
        UpdateTabButtons();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            components?.Dispose();
            refreshTimer.Dispose();
            commandLineLoadLimiter.Dispose();
            processRuntimeMetricsProvider.Dispose();
        }

        base.Dispose(disposing);
    }

    private void ApplyWindowIcon()
    {
        try
        {
            var taskManagerPath = Path.Combine(Environment.SystemDirectory, "Taskmgr.exe");
            Icon = File.Exists(taskManagerPath)
                ? Icon.ExtractAssociatedIcon(taskManagerPath)
                : SystemIcons.Application;
        }
        catch
        {
            Icon = SystemIcons.Application;
        }
    }

    private void ApplyWindowChrome()
    {
        mainMenuStrip.Renderer = new DarkMenuRenderer();

        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return;
        }

        HandleCreated += (_, _) =>
        {
            try
            {
                const int immersiveDarkModeAttribute = 20;
                const int immersiveDarkModeAttributeLegacy = 19;
                var enabled = 1;

                var result = DwmSetWindowAttribute(Handle, immersiveDarkModeAttribute, ref enabled, sizeof(int));
                if (result != 0)
                {
                    DwmSetWindowAttribute(Handle, immersiveDarkModeAttributeLegacy, ref enabled, sizeof(int));
                }

                ApplyTitleBarColors();
                const int windowCornerPreference = 33;
                var round = 2;
                _ = DwmSetWindowAttribute(Handle, windowCornerPreference, ref round, sizeof(int));
            }
            catch
            {
            }
        };
    }

    private async void refreshProcessesButton_Click(object? sender, EventArgs e) => await RefreshProcessesAsync();

    private void endTaskButton_Click(object? sender, EventArgs e) => EndSelectedProcess();

    private async void refreshStartupButton_Click(object? sender, EventArgs e) => await RefreshStartupItemsAsync();
    private async void refreshTasksButton_Click(object? sender, EventArgs e) => await RefreshScheduledTasksAsync();

    private async void refreshServicesButton_Click(object? sender, EventArgs e) => await RefreshServicesAsync();

    private async void openFileLocationToolStripMenuItem_Click(object? sender, EventArgs e) => await OpenSelectedProcessLocationAsync();

    private void processSearchTextBox_TextChanged(object? sender, EventArgs e) => RenderProcessTree();
    private void processHistorySearchTextBox_TextChanged(object? sender, EventArgs e) => RenderProcessHistoryGrid();

    private void processesTabButton_Click(object? sender, EventArgs e) => mainTabControl.SelectedTab = processesTabPage;
    private void processHistoryTabButton_Click(object? sender, EventArgs e) => mainTabControl.SelectedTab = processHistoryTabPage;

    private void startupTabButton_Click(object? sender, EventArgs e) => mainTabControl.SelectedTab = startupTabPage;
    private void tasksTabButton_Click(object? sender, EventArgs e) => mainTabControl.SelectedTab = tasksTabPage;

    private void servicesTabButton_Click(object? sender, EventArgs e) => mainTabControl.SelectedTab = servicesTabPage;

    private void conTabButton_Click(object? sender, EventArgs e) => mainTabControl.SelectedTab = conTabPage;

    private void mainTabControl_SelectedIndexChanged(object? sender, EventArgs e)
    {
        UpdateTabButtons();
        ConfigureInspectorSplits();
        if (mainTabControl.SelectedTab == processHistoryTabPage)
        {
            RenderProcessHistoryGrid();
        }
        else if (mainTabControl.SelectedTab == conTabPage)
        {
            connectionGridDirty = true;
            UpdateConnectionGrid();
        }
        else if (mainTabControl.SelectedTab == startupTabPage)
        {
            SizeStaticGridColumns(startupGrid, "StartupCommand");
        }
        else if (mainTabControl.SelectedTab == tasksTabPage)
        {
            SizeStaticGridColumns(tasksGrid, "TaskCommand");
        }
    }

    private void clearCallsButton_Click(object? sender, EventArgs e)
    {
        connectionRecords.Clear();
        connectionGridDirty = false;
        callsGrid.Rows.Clear();
        UpdateConnectionStatus();
    }

    private void startServiceButton_Click(object? sender, EventArgs e) => ChangeSelectedService(ServiceAction.Start);

    private void stopServiceButton_Click(object? sender, EventArgs e) => ChangeSelectedService(ServiceAction.Stop);

    private async Task BeginInitialLoadAsync()
    {
        processStatusLabel.Text = "Loading processes...";
        processHistoryStatusLabel.Text = "Watching for process launches and exits...";
        startupStatusLabel.Text = "Loading startup items...";
        tasksStatusLabel.Text = "Loading scheduled tasks...";
        servicesStatusLabel.Text = "Loading services...";
        callsStatusLabel.Text = "Loading connections...";
        var processTask = RefreshProcessesAsync();
        var startupTask = RefreshStartupItemsAsync();
        var tasksTask = RefreshScheduledTasksAsync();
        var servicesTask = RefreshServicesAsync();
        await Task.WhenAll(processTask, startupTask, tasksTask, servicesTask);
    }

    private async Task RefreshProcessesAsync()
    {
        if (isRefreshingProcesses)
        {
            return;
        }

        isRefreshingProcesses = true;
        refreshProcessesButton.Enabled = false;

        try
        {
            var nowUtc = DateTime.UtcNow;
            var currentSnapshot = await Task.Run(() =>
            {
                serviceHostMap.RefreshIfStale();
                return ProcessSnapshotReader.ReadProcesses(processRuntimeMetricsProvider);
            });
            var livePids = currentSnapshot.Keys.ToHashSet();

            foreach (var snapshot in currentSnapshot.Values)
            {
                if (processStates.TryGetValue(snapshot.ProcessId, out var reusedState) && reusedState.IsDifferentProcess(snapshot))
                {
                    // The PID was recycled for a new process: retire the old record entirely.
                    MarkProcessHistoryExited(snapshot.ProcessId, nowUtc);
                    processStates.Remove(snapshot.ProcessId);
                    processCommandLineCache.Remove(snapshot.ProcessId);
                    if (lastRenderedDetailsPid == snapshot.ProcessId)
                    {
                        lastRenderedDetailsPid = null;
                    }
                }

                if (!processStates.TryGetValue(snapshot.ProcessId, out var state))
                {
                    var createdState = new ProcessNodeState(snapshot, nowUtc, nowUtc > appStartedUtc.AddSeconds(2));
                    if (processCommandLineCache.TryGetValue(snapshot.ProcessId, out var cachedCommandLine))
                    {
                        createdState.CommandLine = cachedCommandLine;
                    }

                    processStates[snapshot.ProcessId] = createdState;
                    TrackProcessHistory(createdState, nowUtc);
                    continue;
                }

                state.Update(snapshot, nowUtc);
                if (processCommandLineCache.TryGetValue(snapshot.ProcessId, out var cachedCommandLineForState))
                {
                    state.CommandLine = cachedCommandLineForState;
                }

                UpdateActiveProcessHistory(state, nowUtc);
            }

            foreach (var state in processStates.Values.Where(state => !state.IsExited && !livePids.Contains(state.ProcessId)))
            {
                state.MarkExited(nowUtc);
                MarkProcessHistoryExited(state.ProcessId, nowUtc);
            }

            var stalePids = processStates.Values
                .Where(state => state.IsExited && state.ExitedAtUtc.HasValue && nowUtc - state.ExitedAtUtc.Value > TimeSpan.FromSeconds(10))
                .Select(state => state.ProcessId)
                .ToArray();

            foreach (var pid in stalePids)
            {
                processStates.Remove(pid);
                collapsedProcessIds.Remove(pid);
            }

            foreach (var pid in processCommandLineCache.Keys.Where(pid => !processStates.ContainsKey(pid)).ToArray())
            {
                processCommandLineCache.Remove(pid);
            }

            TrimProcessHistory();
            await RefreshConnectionsAsync(currentSnapshot);
            RenderProcessTree();
            if (mainTabControl.SelectedTab == processHistoryTabPage)
            {
                RenderProcessHistoryGrid();
            }
            else
            {
                processHistoryStatusLabel.Text = $"Process history: {processHistoryEntries.Count} total";
            }
            processStatusLabel.Text = $"{currentSnapshot.Count} running  \u00B7  {processStates.Values.Count(state => state.IsExited)} recently closed";
            UpdatePerformanceStrip(currentSnapshot);
        }
        catch (Exception ex)
        {
            processStatusLabel.Text = $"Process refresh failed: {ex.Message}";
        }
        finally
        {
            isRefreshingProcesses = false;
            refreshProcessesButton.Enabled = true;
        }
    }

    private void RenderProcessTree()
    {
        var selectedPid = GetSelectedProcessId();
        var firstDisplayedRowIndex = GetFirstDisplayedProcessRowIndex();
        var filter = processSearchTextBox.Text.Trim();
        // Exact text wins: loose (letters-in-order) name matching is only a fallback for when nothing
        // contains the typed text, e.g. "ffx" finding firefox.exe.
        var visibleStates = processStates.Values
            .Where(state => MatchesSearch(state, filter, allowFuzzy: false))
            .ToList();
        if (visibleStates.Count == 0 && filter.Length > 0)
        {
            visibleStates = processStates.Values
                .Where(state => MatchesSearch(state, filter, allowFuzzy: true))
                .ToList();
        }

        var treeRows = TreeFlattener.Flatten(
            visibleStates,
            state => state.ProcessId,
            state => state.ParentProcessId,
            collapsedProcessIds,
            CompareProcessStates);

        SuspendControlDrawing(processGrid);
        isRebuildingProcessGrid = true;

        try
        {
            processGrid.SuspendLayout();
            processRows.Clear();
            foreach (var row in treeRows)
            {
                processRows.Add(new ProcessRowEntry(row.Item, row.Depth, row.HasChildren, row.IsExpanded));
            }

            processGrid.RowCount = processRows.Count;
            FitColumnWidth(processGrid, "PathColumn", processRows.Select(row => row.State.ExecutablePath));
            FitColumnToContent(processGrid, processCommandLineColumnName, processRows.Select(row => row.State.CommandLine));
            processGrid.Refresh();
            RestoreSelectedProcessRow(selectedPid);
            RestoreFirstDisplayedProcessRowIndex(firstDisplayedRowIndex);
            UpdateProcessContextMenuState();

            // Nothing is selected until the user picks a row; the grid would otherwise select the first one.
            if (!selectedPid.HasValue)
            {
                ClearGridSelection(processGrid);
            }
        }
        finally
        {
            isRebuildingProcessGrid = false;
            processGrid.ResumeLayout();
            ResumeControlDrawing(processGrid);
        }

        UpdateSelectedProcessDetails();
        QueueVisibleCommandLineLoads();
    }

    private static string FormatProcessName(ProcessNodeState state, int depth)
    {
        var prefix = depth == 0
            ? string.Empty
            : $"{new string(' ', depth * 3)}└ ";
        return prefix + state.Name;
    }

    private static string FormatMemoryColumn(long workingSetBytes)
    {
        return workingSetBytes > 0
            ? $"{workingSetBytes / (1024d * 1024d):N1} MB"
            : "-";
    }

    private int? GetFirstDisplayedProcessRowIndex()
    {
        if (processRows.Count == 0)
        {
            return null;
        }

        try
        {
            return processGrid.FirstDisplayedScrollingRowIndex >= 0
                ? processGrid.FirstDisplayedScrollingRowIndex
                : null;
        }
        catch
        {
            return null;
        }
    }

    private static Color GetProcessNodeColor(ProcessNodeState state)
    {
        if (state.IsExited)
        {
            return Theme.Bad;
        }

        if (state.IsNewlyLaunched(DateTime.UtcNow))
        {
            return Theme.Good;
        }

        if (state.ParentProcessId is null || state.ParentProcessId == state.ProcessId)
        {
            return Theme.Accent;
        }

        return Theme.Text;
    }

    private bool MatchesSearch(ProcessNodeState state, string filter, bool allowFuzzy)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return true;
        }

        // Loose letter-by-letter matching only on the short name: on a long path almost any word
        // finds its letters somewhere in order, which pulled unrelated processes into the results.
        return (allowFuzzy ? IsFuzzyMatch(state.Name, filter) : state.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(state.ExecutablePath) && state.ExecutablePath.Contains(filter, StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrWhiteSpace(state.CommandLine) && state.CommandLine.Contains(filter, StringComparison.OrdinalIgnoreCase))
            || state.ProcessId.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase)
            || serviceHostMap.Get(state.ProcessId).Any(service =>
                service.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || service.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsFuzzyMatch(string text, string pattern)
    {
        if (text.Contains(pattern, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var textIndex = 0;
        var patternIndex = 0;
        while (textIndex < text.Length && patternIndex < pattern.Length)
        {
            if (char.ToUpperInvariant(text[textIndex]) == char.ToUpperInvariant(pattern[patternIndex]))
            {
                patternIndex++;
            }

            textIndex++;
        }

        return patternIndex == pattern.Length;
    }

    private void RestoreSelectedProcessRow(int? selectedPid)
    {
        if (!selectedPid.HasValue)
        {
            return;
        }

        for (var rowIndex = 0; rowIndex < processRows.Count; rowIndex++)
        {
            if (TryGetProcessState(rowIndex, out var state) && state.ProcessId == selectedPid.Value)
            {
                processGrid.CurrentCell = processGrid[0, rowIndex];
                break;
            }
        }
    }

    private void RestoreFirstDisplayedProcessRowIndex(int? rowIndex)
    {
        if (!rowIndex.HasValue || processRows.Count == 0)
        {
            return;
        }

        var safeIndex = Math.Max(0, Math.Min(rowIndex.Value, processRows.Count - 1));
        try
        {
            processGrid.FirstDisplayedScrollingRowIndex = safeIndex;
        }
        catch
        {
        }
    }

    private void processGrid_SelectionChanged(object? sender, EventArgs e)
    {
        if (isRebuildingProcessGrid)
        {
            return;
        }

        UpdateSelectedProcessDetails();
        QueueVisibleCommandLineLoads();
    }

    private void processGrid_Scroll(object? sender, ScrollEventArgs e)
    {
        if (e.ScrollOrientation == ScrollOrientation.VerticalScroll)
        {
            QueueVisibleCommandLineLoads();
        }
    }

    private void processGrid_CellMouseDown(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.RowIndex < 0)
        {
            return;
        }

        if (e.Button == MouseButtons.Right)
        {
            var columnIndex = e.ColumnIndex >= 0 ? e.ColumnIndex : 0;
            processGrid.CurrentCell = processGrid[columnIndex, e.RowIndex];
            UpdateProcessContextMenuState();
            processContextMenu.Show(Cursor.Position);
        }
    }

    private void processGrid_CellMouseClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || e.RowIndex < 0 || e.ColumnIndex < 0)
        {
            return;
        }

        var nameColumn = processGrid.Columns["NameColumn"];
        if (nameColumn is null || e.ColumnIndex != nameColumn.Index)
        {
            return;
        }

        if (!TryGetProcessRow(e.RowIndex, out var rowEntry) || !rowEntry.HasChildren)
        {
            return;
        }

        if (!ModernGrid.IsChevronHit(processGrid, rowEntry.Depth, e.X))
        {
            return;
        }

        ToggleProcessExpansion(rowEntry.State.ProcessId);
    }

    private void ToggleProcessExpansion(int processId)
    {
        if (!collapsedProcessIds.Add(processId))
        {
            collapsedProcessIds.Remove(processId);
        }

        RenderProcessTree();
    }

    private void processGrid_CellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (e.RowIndex < 0 || !TryGetProcessState(e.RowIndex, out var state))
        {
            return;
        }

        var statusColumn = processGrid.Columns["StatusColumn"];
        if (statusColumn is not null && e.ColumnIndex == statusColumn.Index)
        {
            e.CellStyle.ForeColor = state.IsExited
                ? Theme.Bad
                : state.IsNewlyLaunched(DateTime.UtcNow)
                    ? Theme.Good
                    : Theme.TextMuted;
        }

        var columnName = processGrid.Columns[e.ColumnIndex].Name;
        switch (columnName)
        {
            case "CpuColumn":
                ApplyHeat(e, state.CpuPercent / 50d);
                break;
            case "MemoryColumn":
                ApplyHeat(e, state.WorkingSetBytes / (2048d * 1024 * 1024));
                break;
            case "GpuColumn":
                ApplyHeat(e, state.GpuPercent / 50d);
                break;
            case "DiskColumn":
                ApplyHeat(e, state.DiskBytesPerSecond / (50d * 1024 * 1024));
                break;
            case "NetworkColumn":
                ApplyHeat(e, state.NetworkBytesPerSecond / (10d * 1024 * 1024));
                break;
        }

        var nameColumn = processGrid.Columns["NameColumn"];
        if (nameColumn is not null && e.ColumnIndex == nameColumn.Index)
        {
            e.CellStyle.ForeColor = GetProcessNodeColor(state);
        }
    }

    private void processGrid_ColumnHeaderMouseClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.ColumnIndex < 0 || e.ColumnIndex >= processGrid.Columns.Count)
        {
            return;
        }

        var clickedColumn = processGrid.Columns[e.ColumnIndex];
        processSortOrder = processSortColumnName == clickedColumn.Name && processSortOrder == SortOrder.Ascending
            ? SortOrder.Descending
            : SortOrder.Ascending;
        processSortColumnName = clickedColumn.Name;
        UpdateProcessSortGlyphs();
        RenderProcessTree();
    }

    private void processGrid_CellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (!TryGetProcessRow(e.RowIndex, out var rowEntry))
        {
            e.Value = string.Empty;
            return;
        }

        var state = rowEntry.State;
        var columnName = processGrid.Columns[e.ColumnIndex].Name;
        e.Value = columnName switch
        {
            "NameColumn" => FormatProcessNamePlain(rowEntry),
            "ProcessNameColumn" => state.ProcessName,
            "PidColumn" => state.ProcessId.ToString(),
            "CpuColumn" => $"{state.CpuPercent:N1}%",
            "MemoryColumn" => FormatMemoryColumn(state.WorkingSetBytes),
            "GpuColumn" => FormatPercentColumn(state.GpuPercent),
            "DiskColumn" => FormatThroughputColumn(state.DiskBytesPerSecond),
            "NetworkColumn" => processRuntimeMetricsProvider.IsNetworkTracing
                ? FormatThroughputColumn(state.NetworkBytesPerSecond)
                : FormatNetworkColumn(0, state.NetworkConnectionCount),
            "StatusColumn" => state.IsExited ? "Closed" : "Running",
            "PathColumn" => string.IsNullOrWhiteSpace(state.ExecutablePath) ? "-" : state.ExecutablePath,
            "CommandLineColumn" => string.IsNullOrWhiteSpace(state.CommandLine) ? "-" : state.CommandLine,
            _ => string.Empty
        };
    }

    private static string FormatPercentColumn(double value)
    {
        return value > 0
            ? $"{value:N1}%"
            : "0.0%";
    }

    private static string FormatThroughputColumn(double bytesPerSecond)
    {
        if (bytesPerSecond <= 0)
        {
            return "0 B/s";
        }

        if (bytesPerSecond < 1024d)
        {
            return $"{bytesPerSecond:N0} B/s";
        }

        var kibPerSecond = bytesPerSecond / 1024d;
        if (kibPerSecond >= 1024d)
        {
            return $"{kibPerSecond / 1024d:N1} MB/s";
        }

        return $"{kibPerSecond:N0} KB/s";
    }

    private static string FormatNetworkColumn(double bytesPerSecond, int connectionCount)
    {
        if (bytesPerSecond > 0)
        {
            return FormatThroughputColumn(bytesPerSecond);
        }

        return connectionCount > 0
            ? $"{connectionCount} conn"
            : "0 conn";
    }

    internal static bool IsElevated { get; } = DetectElevation();

    private static bool DetectElevation()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private void RestartAsAdministrator()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Environment.ProcessPath!,
                UseShellExecute = true,
                Verb = "runas"
            });
            Close();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // The user cancelled the UAC prompt.
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Unable to restart as administrator.\n\n{ex.Message}", "TaskManager", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void processGrid_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Delete)
        {
            e.Handled = true;
            EndSelectedProcess(entireTree: e.Shift);
        }
    }

    private void Form1_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.F)
        {
            var searchBox = mainTabControl.SelectedTab == processHistoryTabPage
                ? processHistorySearchTextBox
                : processSearchTextBox;
            if (mainTabControl.SelectedTab != processHistoryTabPage)
            {
                mainTabControl.SelectedTab = processesTabPage;
            }

            searchBox.Focus();
            searchBox.SelectAll();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode == Keys.F5)
        {
            _ = RefreshProcessesAsync();
            e.Handled = true;
        }
    }

    private void UpdateProcessContextMenuState()
    {
        var state = GetSelectedProcessState();
        if (state is null)
        {
            endTaskToolStripMenuItem.Enabled = false;
            endProcessTreeToolStripMenuItem.Enabled = false;
            endTaskMenuToolStripMenuItem.Enabled = false;
            openFileLocationToolStripMenuItem.Enabled = false;
            endTaskButton.Enabled = false;
            return;
        }

        endTaskToolStripMenuItem.Enabled = !state.IsExited;
        endProcessTreeToolStripMenuItem.Enabled = !state.IsExited;
        endTaskMenuToolStripMenuItem.Enabled = !state.IsExited;
        openFileLocationToolStripMenuItem.Enabled = !state.IsExited || !string.IsNullOrWhiteSpace(state.ExecutablePath);
        endTaskButton.Enabled = !state.IsExited;
    }

    private int? GetSelectedProcessId()
    {
        return GetSelectedProcessState()?.ProcessId;
    }

    private void EndSelectedProcess() => EndSelectedProcess(entireTree: false);

    private void EndSelectedProcess(bool entireTree)
    {
        var state = GetSelectedProcessState();
        if (state is null || state.IsExited)
        {
            return;
        }

        var target = entireTree
            ? $"{state.Name} (PID {state.ProcessId}) and all of its child processes"
            : $"{state.Name} (PID {state.ProcessId})";
        var confirmation = MessageBox.Show(
            this,
            $"End {target}?\n\nUnsaved data in the process will be lost. Ending system processes can make Windows unstable.",
            entireTree ? "End Process Tree" : "End Task",
            MessageBoxButtons.OKCancel,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);
        if (confirmation != DialogResult.OK)
        {
            return;
        }

        try
        {
            using var process = Process.GetProcessById(state.ProcessId);
            if (!IsSameProcess(process, state))
            {
                processStatusLabel.Text = $"PID {state.ProcessId} now belongs to a different process; nothing was ended.";
                return;
            }

            process.Kill(entireTree);
            processStatusLabel.Text = $"Ended {target}";
            LogCall("Processes", entireTree ? "End Process Tree" : "End Task", $"{state.Name} ({state.ProcessId})");
        }
        catch (ArgumentException)
        {
            processStatusLabel.Text = $"{state.Name} (PID {state.ProcessId}) had already exited.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Unable to end {target}.\n\n{ex.Message}", "End Task Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            LogCall("Processes", "End Task Failed", $"{state.Name} ({state.ProcessId}): {ex.Message}");
        }
        finally
        {
            _ = RefreshProcessesAsync();
        }
    }

    /// <summary>Guards against killing an unrelated process that inherited a recycled PID.</summary>
    private static bool IsSameProcess(Process process, ProcessNodeState state)
    {
        if (state.StartTimeTicks == 0)
        {
            return true;
        }

        try
        {
            var startTicks = process.StartTime.ToUniversalTime().ToFileTimeUtc();
            return Math.Abs(startTicks - state.StartTimeTicks) < TimeSpan.TicksPerSecond;
        }
        catch
        {
            return true;
        }
    }

    private async Task OpenSelectedProcessLocationAsync()
    {
        var state = GetSelectedProcessState();
        if (state is null)
        {
            return;
        }

        var path = state.ExecutablePath;
        if (string.IsNullOrWhiteSpace(path) && !state.IsExited)
        {
            path = await Task.Run(() => NativeProcessMethods.TryGetProcessPath(state.ProcessId));
            state.ExecutablePath = path;
        }

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            MessageBox.Show(this, "Executable path is unavailable for the selected process.", "Open File Location", MessageBoxButtons.OK, MessageBoxIcon.Information);
            LogCall("Binary", "Open Location Failed", $"{state.Name} ({state.ProcessId}): path unavailable");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true
            });
            LogCall("Binary", "Open Location", path);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Unable to open file location.\n\n{ex.Message}", "Open File Location Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
            LogCall("Binary", "Open Location Failed", ex.Message);
        }
    }

    private void QueueVisibleCommandLineLoads()
    {
        if (!IsHandleCreated || processRows.Count == 0)
        {
            return;
        }

        int firstRowIndex;
        int displayedRowCount;
        try
        {
            firstRowIndex = Math.Max(0, processGrid.FirstDisplayedScrollingRowIndex);
            displayedRowCount = Math.Max(1, processGrid.DisplayedRowCount(false));
        }
        catch
        {
            return;
        }

        var lastRowIndex = Math.Min(processRows.Count - 1, firstRowIndex + Math.Max(40, displayedRowCount + 40));
        for (var rowIndex = firstRowIndex; rowIndex <= lastRowIndex; rowIndex++)
        {
            if (!TryGetProcessState(rowIndex, out var state)
                || state.IsExited
                || !string.IsNullOrWhiteSpace(state.CommandLine))
            {
                continue;
            }

            _ = EnsureCommandLineLoadedAsync(state);
        }
    }

    private async Task<string> EnsureCommandLineLoadedAsync(ProcessNodeState state)
    {
        if (!string.IsNullOrWhiteSpace(state.CommandLine))
        {
            return state.CommandLine;
        }

        if (processCommandLineCache.TryGetValue(state.ProcessId, out var cachedCommandLine))
        {
            state.CommandLine = cachedCommandLine;
            return cachedCommandLine;
        }

        Task<string> loadTask;
        lock (commandLineLoadSync)
        {
            if (!commandLineLoadTasks.TryGetValue(state.ProcessId, out loadTask!))
            {
                loadTask = LoadCommandLineCoreAsync(state);
                commandLineLoadTasks[state.ProcessId] = loadTask;
            }
        }

        return await loadTask;
    }

    private async Task<string> LoadCommandLineCoreAsync(ProcessNodeState state)
    {
        await commandLineLoadLimiter.WaitAsync();
        try
        {

            if (processCommandLineCache.TryGetValue(state.ProcessId, out var cachedCommandLine))
            {
                state.CommandLine = cachedCommandLine;
                return cachedCommandLine;
            }

            var commandLine = await Task.Run(() => ProcessMetadataProvider.Current.TryGetCommandLine(state.ProcessId));
            if (string.IsNullOrWhiteSpace(commandLine))
            {
                commandLine = "Unavailable";
            }

            state.CommandLine = commandLine;
            processCommandLineCache[state.ProcessId] = commandLine;
            if (activeProcessHistoryEntries.ContainsKey(state.ProcessId))
            {
                UpdateActiveProcessHistory(state, DateTime.UtcNow);
            }
            else
            {
                // The process already exited; still record what we managed to read.
                var exitedEntry = processHistoryEntries.FindLast(entry => entry.ProcessId == state.ProcessId);
                if (exitedEntry is not null
                    && exitedEntry.CommandLine.StartsWith("Unavailable", StringComparison.Ordinal)
                    && !commandLine.StartsWith("Unavailable", StringComparison.Ordinal))
                {
                    exitedEntry.CommandLine = commandLine;
                }
            }
            InvalidateCommandLineColumn();
            return commandLine;
        }
        finally
        {
            commandLineLoadLimiter.Release();
            lock (commandLineLoadSync)
            {
                commandLineLoadTasks.Remove(state.ProcessId);
            }
        }
    }

    private void InvalidateCommandLineColumn()
    {
        if (!IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(InvalidateCommandLineColumn);
            return;
        }

        var commandLineColumn = processGrid.Columns[processCommandLineColumnName];
        if (commandLineColumn is not null)
        {
            processGrid.InvalidateColumn(commandLineColumn.Index);
        }
    }

    private async Task RefreshStartupItemsAsync()
    {
        if (isRefreshingStartup)
        {
            return;
        }

        isRefreshingStartup = true;
        refreshStartupButton.Enabled = false;

        try
        {
            var entries = await Task.Run(() => StartupReader.ReadStartupEntries()
                .Select(entry => entry with { State = StartupToggle.ReadState(entry) })
                .OrderBy(entry => entry.Scope)
                .ThenBy(entry => entry.Type)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToList());

            startupGrid.Rows.Clear();
            foreach (var entry in entries)
            {
                var rowIndex = startupGrid.Rows.Add(entry.Name, entry.State, entry.Scope, entry.Type, entry.LastRunTime, entry.NextExecutionTime, entry.Location, entry.Command);
                startupGrid.Rows[rowIndex].Tag = entry;
            }

            SizeStaticGridColumns(startupGrid, "StartupCommand");
            ClearGridSelection(startupGrid);
            UpdateStartupInspector();

            startupStatusLabel.Text = $"Startup items: {startupGrid.Rows.Count}";
        }
        catch (Exception ex)
        {
            startupStatusLabel.Text = $"Startup refresh failed: {ex.Message}";
        }
        finally
        {
            isRefreshingStartup = false;
            refreshStartupButton.Enabled = true;
        }
    }

    private async Task RefreshScheduledTasksAsync()
    {
        if (isRefreshingTasks)
        {
            return;
        }

        isRefreshingTasks = true;
        refreshTasksButton.Enabled = false;

        try
        {
            var entries = await Task.Run(() => StartupReader.ReadScheduledTaskStartupEntries()
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToList());

            tasksGrid.Rows.Clear();
            foreach (var entry in entries)
            {
                var rowIndex = tasksGrid.Rows.Add(entry.Name, entry.State, entry.LastRunTime, entry.NextExecutionTime, entry.Command);
                tasksGrid.Rows[rowIndex].Tag = entry;
            }

            SizeStaticGridColumns(tasksGrid, "TaskCommand");
            ClearGridSelection(tasksGrid);
            UpdateTasksInspector();

            tasksStatusLabel.Text = $"Scheduled startup tasks: {tasksGrid.Rows.Count}";
        }
        catch (Exception ex)
        {
            tasksStatusLabel.Text = $"Scheduled task refresh failed: {ex.Message}";
            LogCall("Tasks", "Refresh Failed", ex.Message);
        }
        finally
        {
            isRefreshingTasks = false;
            refreshTasksButton.Enabled = true;
        }
    }

    /// <summary>Upper bound on remembered Network rows; the oldest closed ones are dropped first.</summary>
    private const int MaxConnectionRecords = 3000;

    /// <summary>A row not seen in the connection table or trace for this long is shown as closed.</summary>
    private static readonly TimeSpan ConnectionActiveWindow = TimeSpan.FromSeconds(5);

    /// <summary>Rows found after the first refresh are highlighted for this long, like new processes.</summary>
    private static readonly TimeSpan NewConnectionHighlightDuration = TimeSpan.FromSeconds(30);

    private bool connectionsInitialized;
    private string connectionSortColumn = "ConnectionBinary";
    private bool connectionSortDescending;

    private async Task RefreshConnectionsAsync(IReadOnlyDictionary<int, ProcessSnapshot> currentSnapshot)
    {
        if (isRefreshingConnections)
        {
            return;
        }

        isRefreshingConnections = true;

        try
        {
            var snapshots = await Task.Run(() => NativeProcessMethods.ReadActiveTcpConnections());
            var seenAt = DateTime.Now;

            var tracing = processRuntimeMetricsProvider.IsNetworkTracing;
            var endpointUsage = processRuntimeMetricsProvider.EndpointUsage;
            var tcpByEndpoint = new Dictionary<ConnectionRecordKey, List<ActiveTcpConnection>>();
            foreach (var snapshot in snapshots)
            {
                if (snapshot.ProcessId <= 0)
                {
                    // TIME_WAIT sockets are owned by PID 0 and can't be attributed to a process.
                    continue;
                }

                var tcpKey = new ConnectionRecordKey(snapshot.ProcessId, NetworkUsageMonitor.NormalizeAddress(snapshot.RemoteAddress));
                if (!tcpByEndpoint.TryGetValue(tcpKey, out var list))
                {
                    tcpByEndpoint[tcpKey] = list = [];
                }

                list.Add(snapshot);
            }

            // Rows are process + remote address, like Resource Monitor. Traced traffic adds flows the
            // TCP table never shows: UDP/QUIC (most video streaming), multicast and short-lived sockets.
            var nowUtc = DateTime.UtcNow;
            var keysSeen = new HashSet<ConnectionRecordKey>(tcpByEndpoint.Keys);
            foreach (var (endpointKey, usage) in endpointUsage)
            {
                if (nowUtc - usage.LastActivityUtc < TimeSpan.FromSeconds(10))
                {
                    keysSeen.Add(new ConnectionRecordKey(endpointKey.ProcessId, endpointKey.RemoteAddress));
                }
            }

            foreach (var key in keysSeen)
            {
                currentSnapshot.TryGetValue(key.ProcessId, out var processSnapshot);
                var binaryPath = !string.IsNullOrWhiteSpace(processSnapshot?.ExecutablePath)
                    ? processSnapshot!.ExecutablePath!
                    : processSnapshot?.Name ?? $"pid-{key.ProcessId}";
                var binaryName = Path.GetFileName(binaryPath);
                endpointUsage.TryGetValue(new EndpointKey(key.ProcessId, key.RemoteAddress), out var usage);
                tcpByEndpoint.TryGetValue(key, out var tcpConnections);

                var ports = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var connection in tcpConnections ?? [])
                {
                    ports.Add($"TCP {connection.RemotePort}");
                }

                foreach (var port in (usage?.Ports ?? string.Empty).Split(", ", StringSplitOptions.RemoveEmptyEntries))
                {
                    ports.Add(port);
                }

                var state = tcpConnections is not null
                    ? string.Join(", ", tcpConnections.Select(connection => connection.State).Distinct())
                    : ports.Any(port => port.StartsWith("UDP", StringComparison.Ordinal)) ? "UDP traffic" : "Traffic (socket already closed)";

                connectionRecords.TryGetValue(key, out var existing);
                if (existing is null)
                {
                    QueueDnsLookup(key.RemoteAddress);
                }

                // Totals accumulate deltas of the monitor's counters. The monitor forgets endpoints that go
                // quiet; when one comes back its counter starts again from zero (new generation), so the
                // row keeps its running total instead of freezing or going backwards.
                var (uploadDelta, downloadDelta) = ComputeNewBytes(usage, existing);

                connectionRecords[key] = new ConnectionRecord(
                    key,
                    binaryName,
                    binaryPath,
                    existing?.DnsName ?? (resolvedHostNames.TryGetValue(key.RemoteAddress, out var resolved) ? resolved : key.RemoteAddress),
                    string.Join(", ", ports),
                    state,
                    tracing,
                    usage?.UploadBytesPerSecond ?? 0,
                    usage?.DownloadBytesPerSecond ?? 0,
                    (existing?.UploadedBytes ?? 0) + uploadDelta,
                    (existing?.DownloadedBytes ?? 0) + downloadDelta,
                    existing?.FirstSeenLocal ?? seenAt,
                    seenAt,
                    existing?.IsNew ?? connectionsInitialized,
                    usage?.Generation ?? existing?.CounterGeneration ?? 0,
                    usage?.UploadedBytes ?? existing?.CounterUploadMark ?? 0,
                    usage?.DownloadedBytes ?? existing?.CounterDownloadMark ?? 0);
            }

            foreach (var (key, record) in connectionRecords.ToArray())
            {
                if (!keysSeen.Contains(key) && record.TotalRate > 0)
                {
                    connectionRecords[key] = record with { UploadRate = 0, DownloadRate = 0 };
                }
            }

            // Closed connections stay listed (in red) for the session; only the oldest closed ones are
            // dropped once the list gets very long.
            var overflow = connectionRecords.Count - MaxConnectionRecords;
            if (overflow > 0)
            {
                foreach (var staleKey in connectionRecords.Values
                    .Where(record => seenAt - record.LastSeenLocal > ConnectionActiveWindow)
                    .OrderBy(record => record.LastSeenLocal)
                    .Take(overflow)
                    .Select(record => record.Key)
                    .ToArray())
                {
                    connectionRecords.Remove(staleKey);
                }
            }

            connectionsInitialized = true;

            connectionGridDirty = true;
            if (mainTabControl.SelectedTab == conTabPage)
            {
                UpdateConnectionGrid();
            }
            else
            {
                UpdateConnectionStatus();
            }
        }
        catch (Exception ex)
        {
            callsStatusLabel.Text = $"Network refresh failed: {ex.Message}";
        }
        finally
        {
            isRefreshingConnections = false;
        }
    }

    private async Task RefreshServicesAsync()
    {
        if (isRefreshingServices)
        {
            return;
        }

        isRefreshingServices = true;
        refreshServicesButton.Enabled = false;

        try
        {
            var entries = await Task.Run(() => ServiceReader.ReadServices()
                .OrderBy(entry => entry.StartType, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList());
            servicesGrid.Rows.Clear();

            foreach (var entry in entries)
            {
                var rowIndex = servicesGrid.Rows.Add(entry.DisplayName, entry.ServiceName, entry.Status, entry.StartType);
                servicesGrid.Rows[rowIndex].Tag = entry;
            }

            ClearGridSelection(servicesGrid);
            servicesStatusLabel.Text = $"Services: {servicesGrid.Rows.Count}";
        }
        catch (Exception ex)
        {
            servicesStatusLabel.Text = $"Services refresh failed: {ex.Message}";
        }
        finally
        {
            isRefreshingServices = false;
            refreshServicesButton.Enabled = true;
        }
    }

    private async void ChangeSelectedService(ServiceAction action)
    {
        if (servicesGrid.CurrentRow?.Tag is not ServiceEntry entry)
        {
            return;
        }

        startServiceButton.Enabled = false;
        stopServiceButton.Enabled = false;
        servicesStatusLabel.Text = $"{(action == ServiceAction.Start ? "Starting" : "Stopping")} {entry.DisplayName}...";

        try
        {
            await Task.Run(() =>
            {
                using var controller = new System.ServiceProcess.ServiceController(entry.ServiceName);
                if (action == ServiceAction.Start && controller.Status == System.ServiceProcess.ServiceControllerStatus.Stopped)
                {
                    controller.Start();
                    controller.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
                }
                else if (action == ServiceAction.Stop && controller.Status == System.ServiceProcess.ServiceControllerStatus.Running)
                {
                    controller.Stop();
                    controller.WaitForStatus(System.ServiceProcess.ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
                }
            });

            LogCall("Services", action.ToString(), entry.ServiceName);
        }
        catch (Exception ex)
        {
            var hint = ex is InvalidOperationException { InnerException: System.ComponentModel.Win32Exception { NativeErrorCode: 5 } }
                ? "\n\nAccess denied: run TaskManager as administrator to control services."
                : string.Empty;
            MessageBox.Show(this, $"Unable to {action.ToString().ToLowerInvariant()} service {entry.DisplayName}.\n\n{ex.Message}{hint}", "Service Action Failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            await RefreshServicesAsync();
        }
    }

    private void servicesGrid_SelectionChanged(object? sender, EventArgs e)
    {
        if (servicesGrid.CurrentRow?.Tag is not ServiceEntry entry)
        {
            startServiceButton.Enabled = false;
            stopServiceButton.Enabled = false;
            return;
        }

        startServiceButton.Enabled = entry.Status.Equals("Stopped", StringComparison.OrdinalIgnoreCase);
        stopServiceButton.Enabled = entry.Status.Equals("Running", StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateConnectionGrid()
    {
        if (!connectionGridDirty)
        {
            return;
        }

        connectionGridDirty = false;
        int firstDisplayedRowIndex;
        try
        {
            firstDisplayedRowIndex = Math.Max(0, callsGrid.FirstDisplayedScrollingRowIndex);
        }
        catch
        {
            firstDisplayedRowIndex = 0;
        }

        var selectedKey = callsGrid.CurrentRow?.Tag as ConnectionRecordKey?;
        var nowLocal = DateTime.Now;
        SuspendControlDrawing(callsGrid);
        try
        {
            callsGrid.Rows.Clear();
            foreach (var record in SortConnectionRecords(connectionRecords.Values))
            {
                var isActive = nowLocal - record.LastSeenLocal < ConnectionActiveWindow;
                var isNew = isActive && record.IsNew && nowLocal - record.FirstSeenLocal < NewConnectionHighlightDuration;
                string Rate(double bytesPerSecond) => record.Traced ? FormatThroughputColumn(isActive ? bytesPerSecond : 0) : "\u2014";
                var rowIndex = callsGrid.Rows.Add(
                    record.BinaryName,
                    record.ProcessId,
                    record.DnsName,
                    record.RemoteAddress,
                    Rate(record.UploadRate),
                    Rate(record.DownloadRate),
                    record.Traced ? FormatTransferTotal(record.TransferredBytes) : "\u2014");
                var row = callsGrid.Rows[rowIndex];
                row.Tag = record.Key;
                var details = $"{record.BinaryPath} (PID {record.ProcessId}){Environment.NewLine}"
                    + $"Ports: {(record.Ports.Length == 0 ? "-" : record.Ports)}{Environment.NewLine}"
                    + $"State: {(isActive ? record.State : "Closed")}{Environment.NewLine}"
                    + $"First seen: {record.FirstSeenLocal:T}  Last seen: {record.LastSeenLocal:T}";
                row.Cells["ConnectionBinary"].ToolTipText = details;
                row.Cells["ConnectionIp"].ToolTipText = details;
                row.Cells["ConnectionTotal"].ToolTipText = record.Traced
                    ? $"Total since first seen{Environment.NewLine}Sent: {FormatTransferTotal(record.UploadedBytes)}{Environment.NewLine}Received: {FormatTransferTotal(record.DownloadedBytes)}"
                    : "Needs administrator rights: use Run as administrator in the side bar";
                if (!isActive)
                {
                    row.DefaultCellStyle.ForeColor = Theme.Bad;
                }
                else if (isNew)
                {
                    row.DefaultCellStyle.ForeColor = Theme.Good;
                }

                if (selectedKey is not null && record.Key == selectedKey.Value)
                {
                    callsGrid.CurrentCell = row.Cells[0];
                }
            }

            if (selectedKey is null)
            {
                ClearGridSelection(callsGrid);
            }

            if (callsGrid.Rows.Count > 0)
            {
                callsGrid.FirstDisplayedScrollingRowIndex = Math.Min(firstDisplayedRowIndex, callsGrid.Rows.Count - 1);
            }
        }
        catch
        {
        }
        finally
        {
            ResumeControlDrawing(callsGrid);
        }

        UpdateConnectionStatus();
    }

    internal static string FormatEndpoint(string address, int port)
    {
        return address.Contains(':') ? $"[{address}]:{port}" : $"{address}:{port}";
    }

    /// <summary>
    /// Rows stay in a fixed order (process, then address) so the list doesn't jump around every
    /// refresh. Clicking a column header sorts by that column; clicking it again reverses it.
    /// </summary>
    private IEnumerable<ConnectionRecord> SortConnectionRecords(IEnumerable<ConnectionRecord> records)
    {
        Func<ConnectionRecord, IComparable> key = connectionSortColumn switch
        {
            "ConnectionPid" => record => record.ProcessId,
            "ConnectionDns" => record => record.DnsName.ToLowerInvariant(),
            "ConnectionIp" => record => record.RemoteAddress,
            "ConnectionUpload" => record => record.UploadRate,
            "ConnectionDownload" => record => record.DownloadRate,
            "ConnectionTotal" => record => record.TransferredBytes,
            _ => record => record.BinaryName.ToLowerInvariant()
        };

        var ordered = connectionSortDescending ? records.OrderByDescending(key) : records.OrderBy(key);
        return ordered
            .ThenBy(record => record.BinaryName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(record => record.ProcessId)
            .ThenBy(record => record.RemoteAddress, StringComparer.Ordinal);
    }

    /// <summary>
    /// Bytes added since this row last read the monitor's counter. A new generation means the monitor
    /// recreated the counter (it had gone quiet), so everything in it is new.
    /// </summary>
    internal static (ulong Upload, ulong Download) ComputeNewBytes(EndpointUsage? usage, ConnectionRecord? existing)
    {
        if (usage is null)
        {
            return (0, 0);
        }

        if (existing is null || existing.CounterGeneration != usage.Generation)
        {
            return (usage.UploadedBytes, usage.DownloadedBytes);
        }

        return (
            usage.UploadedBytes - Math.Min(usage.UploadedBytes, existing.CounterUploadMark),
            usage.DownloadedBytes - Math.Min(usage.DownloadedBytes, existing.CounterDownloadMark));
    }

    private void SetupConnectionGrid()
    {
        foreach (DataGridViewColumn column in callsGrid.Columns)
        {
            column.SortMode = DataGridViewColumnSortMode.Programmatic;
        }

        UpdateConnectionSortGlyph();
        callsGrid.ColumnHeaderMouseClick += (_, e) =>
        {
            var name = callsGrid.Columns[e.ColumnIndex].Name;
            if (name == connectionSortColumn)
            {
                connectionSortDescending = !connectionSortDescending;
            }
            else
            {
                connectionSortColumn = name;
                // Numbers are most useful biggest-first; names alphabetically.
                connectionSortDescending = name is "ConnectionUpload" or "ConnectionDownload" or "ConnectionTotal";
            }

            UpdateConnectionSortGlyph();
            connectionGridDirty = true;
            UpdateConnectionGrid();
        };
    }

    private void UpdateConnectionSortGlyph()
    {
        foreach (DataGridViewColumn column in callsGrid.Columns)
        {
            column.HeaderCell.SortGlyphDirection = column.Name == connectionSortColumn
                ? connectionSortDescending ? SortOrder.Descending : SortOrder.Ascending
                : SortOrder.None;
        }
    }

    private void UpdateConnectionStatus()
    {
        var provider = processRuntimeMetricsProvider;
        var throughputNote = provider.IsNetworkTracing
            ? $"processes \u2193{FormatThroughputColumn(provider.AttributedNetworkRates.Download)} \u2191{FormatThroughputColumn(provider.AttributedNetworkRates.Upload)}"
              + $"  \u00B7  all adapters \u2193{FormatThroughputColumn(provider.AdapterNetworkRates.Download)} \u2191{FormatThroughputColumn(provider.AdapterNetworkRates.Upload)}"
              + (provider.NetworkEventsLost > 0 ? $"  \u00B7  {provider.NetworkEventsLost:N0} trace events dropped" : string.Empty)
            : IsElevated
                ? "network trace failed to start; showing connection counts"
                : "upload/download needs administrator rights: use Run as administrator in the side bar";
        var openCount = connectionRecords.Values.Count(record => DateTime.Now - record.LastSeenLocal < ConnectionActiveWindow);
        callsStatusLabel.Text = $"Network: {openCount} open, {connectionRecords.Count - openCount} closed | {throughputNote}";
    }

    /// <summary>Upper bound on remembered history entries; the oldest closed ones are dropped first.</summary>
    private const int MaxProcessHistoryEntries = 5000;

    private void TrackProcessHistory(ProcessNodeState state, DateTime seenUtc)
    {
        if (activeProcessHistoryEntries.ContainsKey(state.ProcessId))
        {
            UpdateActiveProcessHistory(state, seenUtc);
            return;
        }

        var entry = new ProcessHistoryEntry(
            nextProcessHistoryId++,
            state.ProcessId,
            state.ParentProcessId,
            null,
            state.Name,
            state.ProcessName,
            state.ExecutablePath ?? "Unavailable",
            string.IsNullOrWhiteSpace(state.CommandLine) ? "Unavailable" : state.CommandLine,
            seenUtc.ToLocalTime(),
            null,
            state.WasSeenAfterLaunch,
            "Running");
        processHistoryEntries.Add(entry);
        processHistoryById[entry.Id] = entry;
        activeProcessHistoryEntries[state.ProcessId] = entry;
        LinkProcessHistoryParent(entry, state.ParentProcessId);
        ExpandProcessHistoryAncestors(entry.ParentHistoryId);

        // Short-lived processes are the interesting ones in a history; grab their command line now.
        if (state.WasSeenAfterLaunch && string.IsNullOrWhiteSpace(state.CommandLine))
        {
            _ = EnsureCommandLineLoadedAsync(state);
        }
    }

    private void UpdateActiveProcessHistory(ProcessNodeState state, DateTime seenUtc)
    {
        if (!activeProcessHistoryEntries.TryGetValue(state.ProcessId, out var entry))
        {
            TrackProcessHistory(state, seenUtc);
            return;
        }

        entry.Name = state.Name;
        entry.ProcessName = state.ProcessName;
        entry.ParentProcessId = state.ParentProcessId;
        LinkProcessHistoryParent(entry, state.ParentProcessId);
        entry.BinaryPath = string.IsNullOrWhiteSpace(state.ExecutablePath) ? entry.BinaryPath : state.ExecutablePath!;
        if (!string.IsNullOrWhiteSpace(state.CommandLine))
        {
            entry.CommandLine = state.CommandLine;
        }
    }

    /// <summary>Links an entry to its parent's history record unless that would create a cycle.</summary>
    private void LinkProcessHistoryParent(ProcessHistoryEntry entry, int? parentProcessId)
    {
        if (!parentProcessId.HasValue
            || !activeProcessHistoryEntries.TryGetValue(parentProcessId.Value, out var parentEntry)
            || parentEntry.Id == entry.Id
            || entry.ParentHistoryId == parentEntry.Id)
        {
            return;
        }

        if (!IsProcessHistoryAncestor(entry.Id, parentEntry))
        {
            entry.ParentHistoryId = parentEntry.Id;
        }
    }

    private bool IsProcessHistoryAncestor(long candidateAncestorId, ProcessHistoryEntry start)
    {
        var visited = new HashSet<long>();
        ProcessHistoryEntry? current = start;
        while (current is not null && visited.Add(current.Id))
        {
            if (current.Id == candidateAncestorId)
            {
                return true;
            }

            current = current.ParentHistoryId is long parentId && processHistoryById.TryGetValue(parentId, out var parent)
                ? parent
                : null;
        }

        return false;
    }

    private void MarkProcessHistoryExited(int processId, DateTime exitedUtc)
    {
        if (!activeProcessHistoryEntries.TryGetValue(processId, out var entry))
        {
            return;
        }

        entry.ClosedAtLocal = exitedUtc.ToLocalTime();
        entry.Status = "Closed";
        activeProcessHistoryEntries.Remove(processId);
    }

    private void TrimProcessHistory()
    {
        var excess = processHistoryEntries.Count - MaxProcessHistoryEntries;
        if (excess <= 0)
        {
            return;
        }

        // Entries are appended in launch order, so the first closed ones are the oldest.
        var removed = new HashSet<long>();
        foreach (var entry in processHistoryEntries)
        {
            if (removed.Count >= excess)
            {
                break;
            }

            if (entry.ClosedAtLocal.HasValue)
            {
                removed.Add(entry.Id);
            }
        }

        if (removed.Count == 0)
        {
            return;
        }

        processHistoryEntries.RemoveAll(entry => removed.Contains(entry.Id));
        foreach (var id in removed)
        {
            processHistoryById.Remove(id);
            collapsedProcessHistoryIds.Remove(id);
        }
    }

    private void RenderProcessHistoryGrid()
    {
        var selectedHistoryId = GetSelectedProcessHistoryId();
        var firstDisplayedRowIndex = GetFirstDisplayedProcessHistoryRowIndex();
        long? firstDisplayedHistoryId = TryGetProcessHistoryRow(firstDisplayedRowIndex, out var anchorRow) ? anchorRow.Entry.Id : null;
        var filter = processHistorySearchTextBox.Text.Trim();
        var filteredEntries = processHistoryEntries
            .Where(entry => MatchesProcessHistory(entry, filter))
            .ToList();

        var treeRows = TreeFlattener.Flatten(
            filteredEntries,
            entry => entry.Id,
            entry => entry.ParentHistoryId,
            collapsedProcessHistoryIds,
            (left, right) =>
            {
                if (historySortColumnName is not null)
                {
                    var sorted = CompareHistoryEntries(left, right, historySortColumnName);
                    if (sorted != 0)
                    {
                        return historySortOrder == SortOrder.Descending ? -sorted : sorted;
                    }
                }

                // Default: the order processes were first seen. New ones are appended at the bottom (or
                // under their parent), so rows never jump around while you read them.
                return left.Id.CompareTo(right.Id);
            });

        processHistoryRows.Clear();
        foreach (var row in treeRows)
        {
            processHistoryRows.Add(new ProcessHistoryRowEntry(row.Item, row.Depth, row.HasChildren, row.IsExpanded));
        }

        processHistoryGrid.RowCount = processHistoryRows.Count;
        processHistoryGrid.Invalidate();
        RestoreProcessHistorySelection(selectedHistoryId);
        if (selectedHistoryId is null)
        {
            ClearGridSelection(processHistoryGrid);
        }

        // Keep the same entry at the top of the view, even when rows were added or removed above it.
        var anchorIndex = firstDisplayedHistoryId is { } anchorId ? processHistoryRows.FindIndex(row => row.Entry.Id == anchorId) : -1;
        RestoreProcessHistoryScrollPosition(anchorIndex >= 0 ? anchorIndex : firstDisplayedRowIndex);

        FitColumnWidth(processHistoryGrid, "HistoryPath", processHistoryRows.Select(row => row.Entry.BinaryPath));
        FitColumnToContent(processHistoryGrid, "HistoryCommandLine", processHistoryRows.Select(row => row.Entry.CommandLine));
        processHistoryStatusLabel.Text = $"Process history: {filteredEntries.Count} shown, {processHistoryEntries.Count} total";
        UpdateHistoryInspector();
    }

    /// <summary>Column the user sorted Process history by; null keeps the default (order first seen, newest at the bottom).</summary>
    private string? historySortColumnName;
    private SortOrder historySortOrder = SortOrder.None;

    /// <summary>Header clicks cycle ascending, descending, then back to the default order.</summary>
    private void processHistoryGrid_ColumnHeaderMouseClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || e.ColumnIndex < 0 || e.ColumnIndex >= processHistoryGrid.Columns.Count)
        {
            return;
        }

        var clicked = processHistoryGrid.Columns[e.ColumnIndex].Name;
        if (historySortColumnName != clicked)
        {
            historySortColumnName = clicked;
            historySortOrder = SortOrder.Ascending;
        }
        else if (historySortOrder == SortOrder.Ascending)
        {
            historySortOrder = SortOrder.Descending;
        }
        else
        {
            historySortColumnName = null;
            historySortOrder = SortOrder.None;
        }

        foreach (DataGridViewColumn column in processHistoryGrid.Columns)
        {
            column.HeaderCell.SortGlyphDirection = column.Name == historySortColumnName ? historySortOrder : SortOrder.None;
        }

        RenderProcessHistoryGrid();
    }

    internal static int CompareHistoryEntries(ProcessHistoryEntry left, ProcessHistoryEntry right, string columnName)
    {
        return columnName switch
        {
            "HistoryName" => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase),
            "HistoryProcessName" => string.Compare(left.ProcessName, right.ProcessName, StringComparison.OrdinalIgnoreCase),
            "HistoryPid" => left.ProcessId.CompareTo(right.ProcessId),
            "HistoryStarted" => left.StartedAtLocal.CompareTo(right.StartedAtLocal),
            // Still-running processes have no close time; they sort after every closed one.
            "HistoryClosed" => (left.ClosedAtLocal ?? DateTime.MaxValue).CompareTo(right.ClosedAtLocal ?? DateTime.MaxValue),
            "HistoryStatus" => string.Compare(left.Status, right.Status, StringComparison.OrdinalIgnoreCase),
            "HistoryPath" => string.Compare(left.BinaryPath, right.BinaryPath, StringComparison.OrdinalIgnoreCase),
            "HistoryCommandLine" => string.Compare(left.CommandLine, right.CommandLine, StringComparison.OrdinalIgnoreCase),
            _ => 0
        };
    }

    private void processHistoryGrid_CellValueNeeded(object? sender, DataGridViewCellValueEventArgs e)
    {
        if (!TryGetProcessHistoryRow(e.RowIndex, out var rowEntry))
        {
            e.Value = string.Empty;
            return;
        }

        var entry = rowEntry.Entry;
        e.Value = processHistoryGrid.Columns[e.ColumnIndex].Name switch
        {
            "HistoryName" => FormatHistoryName(rowEntry),
            "HistoryProcessName" => entry.ProcessName,
            "HistoryPid" => entry.ProcessId.ToString(),
            "HistoryStarted" => entry.StartedAtLocal.ToString("yyyy-MM-dd HH:mm:ss"),
            "HistoryClosed" => entry.ClosedAtLocal?.ToString("yyyy-MM-dd HH:mm:ss") ?? "-",
            "HistoryStatus" => entry.Status,
            "HistoryPath" => entry.BinaryPath,
            "HistoryCommandLine" => entry.CommandLine,
            _ => string.Empty
        };
    }

    private static string FormatHistoryName(ProcessHistoryRowEntry rowEntry)
    {
        var glyph = rowEntry.HasChildren
            ? rowEntry.IsExpanded ? "\u25BE  " : "\u25B8  "
            : "    ";
        var prefix = rowEntry.Depth == 0
            ? glyph
            : string.Concat(Enumerable.Repeat("   ", rowEntry.Depth)) + glyph;
        return prefix + rowEntry.Entry.Name;
    }

    private static bool MatchesProcessHistory(ProcessHistoryEntry entry, string filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return true;
        }

        return entry.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || entry.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || entry.ProcessId.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase)
            || entry.Status.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || entry.BinaryPath.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || entry.CommandLine.Contains(filter, StringComparison.OrdinalIgnoreCase);
    }

    private void ExpandProcessHistoryAncestors(long? parentHistoryId)
    {
        var visited = new HashSet<long>();
        var currentParentHistoryId = parentHistoryId;
        while (currentParentHistoryId is long id
            && visited.Add(id)
            && processHistoryById.TryGetValue(id, out var parentEntry))
        {
            collapsedProcessHistoryIds.Remove(parentEntry.Id);
            currentParentHistoryId = parentEntry.ParentHistoryId;
        }
    }

    private void LogCall(string area, string action, string details)
    {
        Debug.WriteLine($"{DateTime.Now:HH:mm:ss} [{area}] {action}: {details}");
    }

    private long? GetSelectedProcessHistoryId()
    {
        return processHistoryGrid.CurrentCell is not null && TryGetProcessHistoryRow(processHistoryGrid.CurrentCell.RowIndex, out var rowEntry)
            ? rowEntry.Entry.Id
            : null;
    }

    private int GetFirstDisplayedProcessHistoryRowIndex()
    {
        try
        {
            return processHistoryGrid.FirstDisplayedScrollingRowIndex >= 0
                ? processHistoryGrid.FirstDisplayedScrollingRowIndex
                : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>Leaves a grid with no current row, so the details panel stays empty until the user picks one.</summary>
    private static void ClearGridSelection(DataGridView grid)
    {
        try
        {
            grid.CurrentCell = null;
        }
        catch (InvalidOperationException)
        {
        }

        grid.ClearSelection();
    }

    private void RestoreProcessHistorySelection(long? selectedHistoryId)
    {
        if (selectedHistoryId is null || processHistoryRows.Count == 0)
        {
            return;
        }

        var rowIndex = processHistoryRows.FindIndex(row => row.Entry.Id == selectedHistoryId.Value);
        if (rowIndex >= 0)
        {
            processHistoryGrid.CurrentCell = processHistoryGrid[0, rowIndex];
        }
    }

    private void RestoreProcessHistoryScrollPosition(int firstDisplayedRowIndex)
    {
        if (processHistoryRows.Count == 0)
        {
            return;
        }

        var safeIndex = Math.Max(0, Math.Min(firstDisplayedRowIndex, processHistoryRows.Count - 1));
        try
        {
            processHistoryGrid.FirstDisplayedScrollingRowIndex = safeIndex;
        }
        catch
        {
        }
    }

    private void processHistoryGrid_CellFormatting(object? sender, DataGridViewCellFormattingEventArgs e)
    {
        if (!TryGetProcessHistoryRow(e.RowIndex, out var rowEntry))
        {
            return;
        }

        var entry = rowEntry.Entry;
        var statusColor = entry.Status.Equals("Closed", StringComparison.OrdinalIgnoreCase)
            ? Theme.Bad
            : entry.WasSeenAfterLaunch
                ? Theme.Good
                : entry.ParentHistoryId is null
                    ? Theme.Accent
                : Theme.Text;

        var columnName = processHistoryGrid.Columns[e.ColumnIndex].Name;
        if (columnName is "HistoryStatus" or "HistoryName")
        {
            e.CellStyle.ForeColor = statusColor;
        }
    }

    private void processHistoryGrid_CellMouseClick(object? sender, DataGridViewCellMouseEventArgs e)
    {
        if (e.RowIndex < 0)
        {
            return;
        }

        var nameColumn = processHistoryGrid.Columns["HistoryName"];
        if (nameColumn is null || e.ColumnIndex != nameColumn.Index)
        {
            return;
        }

        if (!TryGetProcessHistoryRow(e.RowIndex, out var rowEntry) || !rowEntry.HasChildren
            || !ModernGrid.IsChevronHit(processHistoryGrid, rowEntry.Depth, e.X))
        {
            return;
        }

        ToggleProcessHistoryExpansion(rowEntry.Entry.Id);
    }

    private bool TryGetProcessHistoryRow(int rowIndex, out ProcessHistoryRowEntry rowEntry)
    {
        if (rowIndex >= 0 && rowIndex < processHistoryRows.Count)
        {
            rowEntry = processHistoryRows[rowIndex];
            return true;
        }

        rowEntry = default;
        return false;
    }

    private void ToggleProcessHistoryExpansion(long historyId)
    {
        if (!collapsedProcessHistoryIds.Add(historyId))
        {
            collapsedProcessHistoryIds.Remove(historyId);
        }

        RenderProcessHistoryGrid();
    }

    private void UpdateTabButtons()
    {
        StyleTabButton(processesTabButton, mainTabControl.SelectedTab == processesTabPage);
        StyleTabButton(processHistoryTabButton, mainTabControl.SelectedTab == processHistoryTabPage);
        StyleTabButton(startupTabButton, mainTabControl.SelectedTab == startupTabPage);
        StyleTabButton(tasksTabButton, mainTabControl.SelectedTab == tasksTabPage);
        StyleTabButton(servicesTabButton, mainTabControl.SelectedTab == servicesTabPage);
        StyleTabButton(conTabButton, mainTabControl.SelectedTab == conTabPage);
        UpdateShellSelection();
    }

    private void QueueDnsLookup(string remoteAddress)
    {
        if (string.IsNullOrWhiteSpace(remoteAddress)
            || resolvedHostNames.ContainsKey(remoteAddress)
            || !System.Net.IPAddress.TryParse(remoteAddress, out var ipAddress)
            || System.Net.IPAddress.IsLoopback(ipAddress)
            || ipAddress.Equals(System.Net.IPAddress.Any)
            || ipAddress.Equals(System.Net.IPAddress.IPv6Any)
            || !pendingDnsLookups.Add(remoteAddress))
        {
            return;
        }

        _ = ResolveHostNameAsync(remoteAddress);
    }

    private async Task ResolveHostNameAsync(string remoteAddress)
    {
        string resolvedHost;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var entry = await System.Net.Dns.GetHostEntryAsync(remoteAddress, timeout.Token);
            resolvedHost = string.IsNullOrWhiteSpace(entry.HostName) ? remoteAddress : entry.HostName;
        }
        catch
        {
            resolvedHost = remoteAddress;
        }

        // The await resumes on the UI thread, so the shared collections are only touched there.
        pendingDnsLookups.Remove(remoteAddress);
        resolvedHostNames[remoteAddress] = resolvedHost;
        foreach (var key in connectionRecords.Keys.Where(key => key.RemoteAddress == remoteAddress).ToArray())
        {
            connectionRecords[key] = connectionRecords[key] with { DnsName = resolvedHost };
        }

        connectionGridDirty = true;
    }

    private static void SuspendControlDrawing(Control control)
    {
        SendMessage(control.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
    }

    private static void ResumeControlDrawing(Control control)
    {
        SendMessage(control.Handle, WM_SETREDRAW, new IntPtr(1), IntPtr.Zero);
        control.Invalidate(true);
        control.Update();
    }

    private ProcessNodeState? GetSelectedProcessState()
    {
        return processGrid.CurrentCell is not null && TryGetProcessState(processGrid.CurrentCell.RowIndex, out var state)
            ? state
            : null;
    }

    private bool TryGetProcessState(int rowIndex, out ProcessNodeState state)
    {
        if (TryGetProcessRow(rowIndex, out var rowEntry))
        {
            state = rowEntry.State;
            return true;
        }

        state = null!;
        return false;
    }

    private bool TryGetProcessRow(int rowIndex, out ProcessRowEntry rowEntry)
    {
        if (rowIndex >= 0 && rowIndex < processRows.Count)
        {
            rowEntry = processRows[rowIndex];
            return true;
        }

        rowEntry = default;
        return false;
    }

    private int CompareProcessStates(ProcessNodeState? left, ProcessNodeState? right)
    {
        if (ReferenceEquals(left, right))
        {
            return 0;
        }

        if (left is null)
        {
            return -1;
        }

        if (right is null)
        {
            return 1;
        }

        var result = processSortColumnName switch
        {
            "NameColumn" => CompareText(left.Name, right.Name),
            "ProcessNameColumn" => CompareText(left.ProcessName, right.ProcessName),
            "PidColumn" => left.ProcessId.CompareTo(right.ProcessId),
            "CpuColumn" => Math.Round(left.CpuPercent).CompareTo(Math.Round(right.CpuPercent)),
            "MemoryColumn" => left.WorkingSetBytes.CompareTo(right.WorkingSetBytes),
            "GpuColumn" => Math.Round(left.GpuPercent).CompareTo(Math.Round(right.GpuPercent)),
            "DiskColumn" => RateBucket(left.DiskBytesPerSecond).CompareTo(RateBucket(right.DiskBytesPerSecond)),
            "NetworkColumn" => CompareNetwork(left, right),
            "StatusColumn" => CompareStatus(left, right),
            "CommandLineColumn" => CompareText(left.CommandLine, right.CommandLine),
            "PathColumn" => CompareText(left.ExecutablePath, right.ExecutablePath),
            _ => 0
        };

        if (result == 0)
        {
            result = left.IsExited.CompareTo(right.IsExited);
        }

        if (result == 0)
        {
            result = CompareText(left.Name, right.Name);
        }

        if (result == 0)
        {
            result = left.ProcessId.CompareTo(right.ProcessId);
        }

        return processSortOrder == SortOrder.Descending
            ? -result
            : result;
    }

    private static int CompareText(string? left, string? right)
    {
        return string.Compare(left ?? string.Empty, right ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Live rates move a little every second. Sorting on exact values reshuffled rows constantly, so
    /// rates are compared in steps of about 40%; rows within a step keep a steady name/PID order.
    /// </summary>
    internal static int RateBucket(double bytesPerSecond)
    {
        return bytesPerSecond <= 0 ? 0 : 1 + (int)Math.Floor(Math.Log2(bytesPerSecond + 1) * 2);
    }

    private static int CompareNetwork(ProcessNodeState left, ProcessNodeState right)
    {
        var throughputComparison = RateBucket(left.NetworkBytesPerSecond).CompareTo(RateBucket(right.NetworkBytesPerSecond));
        return throughputComparison != 0
            ? throughputComparison
            : left.NetworkConnectionCount.CompareTo(right.NetworkConnectionCount);
    }

    private static int CompareStatus(ProcessNodeState left, ProcessNodeState right)
    {
        if (left.IsExited != right.IsExited)
        {
            return left.IsExited.CompareTo(right.IsExited);
        }

        if (left.WasSeenAfterLaunch != right.WasSeenAfterLaunch)
        {
            return right.WasSeenAfterLaunch.CompareTo(left.WasSeenAfterLaunch);
        }

        var leftIsRoot = left.ParentProcessId is null || left.ParentProcessId == left.ProcessId;
        var rightIsRoot = right.ParentProcessId is null || right.ParentProcessId == right.ProcessId;
        return rightIsRoot.CompareTo(leftIsRoot);
    }

    private void UpdateProcessSortGlyphs()
    {
        foreach (DataGridViewColumn column in processGrid.Columns)
        {
            column.HeaderCell.SortGlyphDirection = processSortColumnName == column.Name
                ? processSortOrder
                : SortOrder.None;
        }
    }

    private static void EnableDoubleBuffering(DataGridView grid)
    {
        typeof(DataGridView)
            .GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.SetValue(grid, true);
    }

    private static string FormatProcessNamePlain(ProcessRowEntry rowEntry)
    {
        var indent = rowEntry.Depth == 0
            ? string.Empty
            : new string(' ', rowEntry.Depth * 3);
        var branch = rowEntry.HasChildren
            ? (rowEntry.IsExpanded ? "\u25BE  " : "\u25B8  ")
            : "    ";
        return indent + branch + rowEntry.State.Name;
    }

    private const int WM_SETREDRAW = 0x000B;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
}

internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkColorTable())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Text : Theme.TextFaint;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Theme.TextMuted;
        base.OnRenderArrow(e);
    }
}

internal sealed class BorderlessTabControl : TabControl
{
    private const int TcmAdjustRect = 0x1328;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == TcmAdjustRect && !DesignMode)
        {
            m.Result = 1;
            return;
        }

        base.WndProc(ref m);
    }
}

internal sealed class DarkColorTable : ProfessionalColorTable
{
    public override Color MenuStripGradientBegin => Theme.Background;
    public override Color MenuStripGradientEnd => Theme.Background;
    public override Color ToolStripDropDownBackground => Theme.SurfaceRaised;
    public override Color ToolStripBorder => Theme.Border;
    public override Color MenuBorder => Theme.Border;
    public override Color ImageMarginGradientBegin => Theme.SurfaceRaised;
    public override Color ImageMarginGradientMiddle => Theme.SurfaceRaised;
    public override Color ImageMarginGradientEnd => Theme.SurfaceRaised;
    public override Color MenuItemSelected => Theme.SurfaceHover;
    public override Color MenuItemSelectedGradientBegin => Theme.SurfaceHover;
    public override Color MenuItemSelectedGradientEnd => Theme.SurfaceHover;
    public override Color MenuItemBorder => Theme.SurfaceHover;
    public override Color MenuItemPressedGradientBegin => Theme.SurfaceRaised;
    public override Color MenuItemPressedGradientMiddle => Theme.SurfaceRaised;
    public override Color MenuItemPressedGradientEnd => Theme.SurfaceRaised;
    public override Color SeparatorDark => Theme.Border;
    public override Color SeparatorLight => Theme.Border;
}

internal readonly record struct ProcessRowEntry(ProcessNodeState State, int Depth, bool HasChildren, bool IsExpanded);

internal readonly record struct ProcessHistoryRowEntry(ProcessHistoryEntry Entry, int Depth, bool HasChildren, bool IsExpanded);

internal sealed class ProcessHistoryEntry
{
    public ProcessHistoryEntry(long id, int processId, int? parentProcessId, long? parentHistoryId, string name, string processName, string binaryPath, string commandLine, DateTime startedAtLocal, DateTime? closedAtLocal, bool wasSeenAfterLaunch, string status)
    {
        Id = id;
        ProcessId = processId;
        ParentProcessId = parentProcessId;
        ParentHistoryId = parentHistoryId;
        Name = name;
        ProcessName = processName;
        BinaryPath = binaryPath;
        CommandLine = commandLine;
        StartedAtLocal = startedAtLocal;
        ClosedAtLocal = closedAtLocal;
        WasSeenAfterLaunch = wasSeenAfterLaunch;
        Status = status;
    }

    public long Id { get; }

    public int ProcessId { get; }

    public int? ParentProcessId { get; set; }

    public long? ParentHistoryId { get; set; }

    public string Name { get; set; }

    public string ProcessName { get; set; }

    public string BinaryPath { get; set; }

    public string CommandLine { get; set; }

    public DateTime StartedAtLocal { get; }

    public DateTime? ClosedAtLocal { get; set; }

    public bool WasSeenAfterLaunch { get; }

    public string Status { get; set; }
}

internal readonly record struct ConnectionRecordKey(int ProcessId, string RemoteAddress);

internal sealed record ConnectionRecord(
    ConnectionRecordKey Key,
    string BinaryName,
    string BinaryPath,
    string DnsName,
    string Ports,
    string State,
    bool Traced,
    double UploadRate,
    double DownloadRate,
    ulong UploadedBytes,
    ulong DownloadedBytes,
    DateTime FirstSeenLocal,
    DateTime LastSeenLocal,
    bool IsNew,
    long CounterGeneration = 0,
    ulong CounterUploadMark = 0,
    ulong CounterDownloadMark = 0)
{
    public int ProcessId => Key.ProcessId;

    public string RemoteAddress => Key.RemoteAddress;

    public double TotalRate => UploadRate + DownloadRate;

    public ulong TransferredBytes => UploadedBytes + DownloadedBytes;
}

internal sealed class ProcessNodeState
{
    public ProcessNodeState(ProcessSnapshot snapshot, DateTime seenUtc, bool wasSeenAfterLaunch)
    {
        ProcessId = snapshot.ProcessId;
        Name = snapshot.Name;
        ProcessName = snapshot.ProcessName;
        ParentProcessId = snapshot.ParentProcessId;
        ExecutablePath = snapshot.ExecutablePath;
        WorkingSetBytes = snapshot.WorkingSetBytes;
        CommandLine = snapshot.CommandLine;
        LastTotalProcessorTime = snapshot.TotalProcessorTime;
        LastCpuSampleUtc = seenUtc;
        FirstSeenUtc = seenUtc;
        WasSeenAfterLaunch = wasSeenAfterLaunch;
        StartTimeTicks = snapshot.StartTimeTicks;
    }

    /// <summary>How long a freshly launched process keeps its "new" highlight in the live view.</summary>
    public static readonly TimeSpan NewProcessHighlightDuration = TimeSpan.FromSeconds(30);

    public long StartTimeTicks { get; }

    /// <summary>True when this PID now belongs to a different process than the one this state tracks.</summary>
    public bool IsDifferentProcess(ProcessSnapshot snapshot)
    {
        return StartTimeTicks != 0 && snapshot.StartTimeTicks != 0 && StartTimeTicks != snapshot.StartTimeTicks;
    }

    public bool IsNewlyLaunched(DateTime nowUtc)
    {
        return WasSeenAfterLaunch && !IsExited && nowUtc - FirstSeenUtc < NewProcessHighlightDuration;
    }

    public int ProcessId { get; }

    public string Name { get; private set; }

    public string ProcessName { get; private set; }

    public int? ParentProcessId { get; private set; }

    public string? ExecutablePath { get; set; }

    public string CommandLine { get; set; }

    public long WorkingSetBytes { get; private set; }

    public double GpuPercent { get; private set; }

    public double DiskBytesPerSecond { get; private set; }

    public double NetworkBytesPerSecond { get; private set; }

    public ulong NetworkUploadedBytes { get; private set; }

    public ulong NetworkDownloadedBytes { get; private set; }

    public int NetworkConnectionCount { get; private set; }

    public DateTime FirstSeenUtc { get; }

    public bool WasSeenAfterLaunch { get; }

    public double CpuPercent { get; private set; }

    public bool IsExited { get; private set; }

    public DateTime? ExitedAtUtc { get; private set; }

    private TimeSpan LastTotalProcessorTime { get; set; }

    private DateTime LastCpuSampleUtc { get; set; }

    public void Update(ProcessSnapshot snapshot, DateTime seenUtc)
    {
        Name = snapshot.Name;
        ProcessName = snapshot.ProcessName;
        ParentProcessId = snapshot.ParentProcessId;
        ExecutablePath = snapshot.ExecutablePath ?? ExecutablePath;
        if (!string.IsNullOrWhiteSpace(snapshot.CommandLine))
        {
            CommandLine = snapshot.CommandLine;
        }
        WorkingSetBytes = snapshot.WorkingSetBytes;
        GpuPercent = snapshot.GpuPercent;
        DiskBytesPerSecond = snapshot.DiskBytesPerSecond;
        NetworkBytesPerSecond = snapshot.NetworkBytesPerSecond;
        NetworkUploadedBytes = Math.Max(NetworkUploadedBytes, snapshot.NetworkUploadedBytes);
        NetworkDownloadedBytes = Math.Max(NetworkDownloadedBytes, snapshot.NetworkDownloadedBytes);
        NetworkConnectionCount = snapshot.NetworkConnectionCount;
        CpuPercent = ComputeCpuPercent(snapshot.TotalProcessorTime, seenUtc);
        IsExited = false;
        ExitedAtUtc = null;
    }

    public void MarkExited(DateTime exitedAtUtc)
    {
        IsExited = true;
        ExitedAtUtc = exitedAtUtc;
        WorkingSetBytes = 0;
        CpuPercent = 0;
        GpuPercent = 0;
        DiskBytesPerSecond = 0;
        NetworkBytesPerSecond = 0;
        NetworkConnectionCount = 0;
    }

    private double ComputeCpuPercent(TimeSpan totalProcessorTime, DateTime seenUtc)
    {
        var elapsed = seenUtc - LastCpuSampleUtc;
        var cpuUsed = totalProcessorTime - LastTotalProcessorTime;

        LastTotalProcessorTime = totalProcessorTime;
        LastCpuSampleUtc = seenUtc;

        if (elapsed <= TimeSpan.Zero || cpuUsed < TimeSpan.Zero)
        {
            return CpuPercent;
        }

        var cpu = cpuUsed.TotalMilliseconds / (elapsed.TotalMilliseconds * Environment.ProcessorCount) * 100d;
        return Math.Max(0, Math.Min(cpu, 999.9d));
    }
}

internal sealed record BinarySecurityDetails(
    string? Path,
    string FileName,
    string FileDescription,
    string CompanyName,
    string ProductName,
    string FileVersion,
    string Sha256,
    string SignatureStatus,
    string SignerSubject,
    string SignerIssuer,
    string Thumbprint,
    string LastWriteUtc,
    string FileSize,
    DateTime? LastWriteTimeUtc = null);

internal static class BinarySecurityInspector
{
    public static BinarySecurityDetails ReadDetails(string? path, string missingReason)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return new BinarySecurityDetails(
                path,
                "-",
                "-",
                "-",
                "-",
                "-",
                "-",
                $"Not checked: {missingReason}",
                "-",
                "-",
                "-",
                "-",
                "-");
        }

        var fileInfo = FileVersionInfo.GetVersionInfo(path);
        var file = new FileInfo(path);
        var sha256 = ComputeSha256(path);
        SignatureVerification signature;
        try
        {
            signature = AuthenticodeVerifier.Verify(path);
        }
        catch (Exception ex)
        {
            signature = new SignatureVerification(false, SignatureKind.None, $"Verification failed: {ex.Message}", "-", "-", "-");
        }

        return new BinarySecurityDetails(
            path,
            file.Name,
            fileInfo.FileDescription ?? "-",
            fileInfo.CompanyName ?? "-",
            fileInfo.ProductName ?? "-",
            fileInfo.FileVersion ?? "-",
            sha256,
            signature.Status,
            signature.Subject,
            signature.Issuer,
            signature.Thumbprint,
            file.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"),
            FormatFileSize(file.Length),
            file.LastWriteTimeUtc);
    }

    internal static string FormatFileSize(long bytes)
    {
        return bytes switch
        {
            >= 1024L * 1024 * 1024 => $"{bytes / (1024d * 1024 * 1024):N2} GB",
            >= 1024L * 1024 => $"{bytes / (1024d * 1024):N1} MB",
            >= 1024L => $"{bytes / 1024d:N1} KB",
            _ => $"{bytes:N0} bytes"
        };
    }

    private static readonly HashSet<string> KernelPseudoProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Idle", "System", "Registry", "Memory Compression", "Secure System", "vmmem", "vmmemWSL"
    };

    internal static string DescribeMissingImage(ProcessNodeState state, string? path)
    {
        if (state.ProcessId is 0 or 4 || KernelPseudoProcesses.Contains(state.ProcessName))
        {
            return "kernel/minimal process with no image file";
        }

        if (state.IsExited)
        {
            return "process exited before it could be inspected";
        }

        if (!string.IsNullOrWhiteSpace(path))
        {
            return "image file no longer exists on disk";
        }

        return Form1.IsElevated
            ? "Windows denied access (protected process)"
            : "access denied; run as administrator to inspect";
    }

    private static string ComputeSha256(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception ex)
        {
            return $"Unavailable ({ex.Message})";
        }
    }
}

internal sealed record ProcessSnapshot(
    int ProcessId,
    int? ParentProcessId,
    string Name,
    string ProcessName,
    string? ExecutablePath,
    string CommandLine,
    long WorkingSetBytes,
    double GpuPercent,
    double DiskBytesPerSecond,
    double NetworkUploadBytesPerSecond,
    double NetworkDownloadBytesPerSecond,
    double NetworkBytesPerSecond,
    int NetworkConnectionCount,
    TimeSpan TotalProcessorTime,
    long StartTimeTicks,
    ulong NetworkUploadedBytes = 0,
    ulong NetworkDownloadedBytes = 0);

internal static class ProcessSnapshotReader
{
    private static readonly Dictionary<int, (long StartTimeTicks, string? Path)> identityCache = [];

    public static Dictionary<int, ProcessSnapshot> ReadProcesses(ProcessRuntimeMetricsProvider metricsProvider)
    {
        var parents = NativeProcessMethods.ReadParentProcessMap();
        var runtimeMetrics = metricsProvider.ReadCurrentMetrics();
        var snapshots = new Dictionary<int, ProcessSnapshot>();
        var processes = Process.GetProcesses();
        var identities = new Dictionary<int, (long StartTimeTicks, string? Path)>(processes.Length);

        foreach (var process in processes)
        {
            identities[process.Id] = ReadIdentity(process.Id);
        }

        foreach (var stalePid in identityCache.Keys.Where(pid => !identities.ContainsKey(pid)).ToArray())
        {
            identityCache.Remove(stalePid);
        }

        foreach (var process in processes)
        {
            using (process)
            {
                var name = SafeRead(() => process.ProcessName + ".exe", $"pid-{process.Id}");
                var processName = SafeRead(() => process.ProcessName, $"pid-{process.Id}");
                var workingSet = SafeRead(() => process.WorkingSet64, 0L);
                var totalProcessorTime = SafeRead(() => process.TotalProcessorTime, TimeSpan.Zero);
                var metrics = runtimeMetrics.GetValueOrDefault(process.Id);
                var identity = identities[process.Id];
                int? reportedParentPid = parents.TryGetValue(process.Id, out var value) && value > 0 ? value : null;
                var parentPid = ValidateParent(process.Id, identity.StartTimeTicks, reportedParentPid, identities);
                snapshots[process.Id] = new ProcessSnapshot(
                    process.Id,
                    parentPid,
                    name,
                    processName,
                    identity.Path,
                    string.Empty,
                    workingSet,
                    metrics.GpuPercent,
                    metrics.DiskBytesPerSecond,
                    metrics.NetworkUploadBytesPerSecond,
                    metrics.NetworkDownloadBytesPerSecond,
                    metrics.NetworkBytesPerSecond,
                    metrics.ConnectionCount,
                    totalProcessorTime,
                    identity.StartTimeTicks,
                    metrics.NetworkUploadedBytes,
                    metrics.NetworkDownloadedBytes);
            }
        }

        return snapshots;
    }

    /// <summary>
    /// Windows records the parent PID at creation and never updates it. Once the parent exits its PID
    /// can be handed to an unrelated (often descendant) process. A parent is only genuine if it was
    /// created before the child, which is the same rule Process Explorer uses.
    /// </summary>
    internal static int? ValidateParent(int processId, long childStartTicks, int? reportedParentPid, IReadOnlyDictionary<int, (long StartTimeTicks, string? Path)> identities)
    {
        if (reportedParentPid is not int parentPid || parentPid == processId)
        {
            return null;
        }

        if (!identities.TryGetValue(parentPid, out var parentIdentity))
        {
            // Parent no longer exists; keep the reported PID so the UI can still show it.
            return parentPid;
        }

        if (childStartTicks > 0 && parentIdentity.StartTimeTicks > 0 && parentIdentity.StartTimeTicks > childStartTicks)
        {
            return null;
        }

        return parentPid;
    }

    private static (long StartTimeTicks, string? Path) ReadIdentity(int processId)
    {
        if (!NativeProcessMethods.TryQueryProcessIdentity(processId, out var startTicks, out var path))
        {
            return identityCache.TryGetValue(processId, out var cachedFallback) ? cachedFallback : (0, null);
        }

        if (identityCache.TryGetValue(processId, out var cached) && cached.StartTimeTicks == startTicks && cached.Path is not null)
        {
            return cached;
        }

        var identity = (startTicks, path);
        identityCache[processId] = identity;
        return identity;
    }

    private static T SafeRead<T>(Func<T> reader, T fallback)
    {
        try
        {
            return reader();
        }
        catch
        {
            return fallback;
        }
    }
}

internal readonly record struct ProcessRuntimeMetrics(
    double DiskBytesPerSecond,
    double NetworkUploadBytesPerSecond,
    double NetworkDownloadBytesPerSecond,
    double NetworkBytesPerSecond,
    int ConnectionCount,
    double GpuPercent,
    ulong NetworkUploadedBytes = 0,
    ulong NetworkDownloadedBytes = 0);

internal sealed class ProcessRuntimeMetricsProvider : IDisposable
{
    private readonly object sync = new();
    private readonly Dictionary<int, (ulong Bytes, DateTime SampleUtc)> lastDiskSamples = [];
    private readonly Dictionary<string, CounterSample> lastGpuSamples = new(StringComparer.OrdinalIgnoreCase);
    private readonly NetworkUsageMonitor networkUsageMonitor = new();
    private readonly bool gpuCountersAvailable;
    private PerformanceCounterCategory? gpuCategory;

    public ProcessRuntimeMetricsProvider()
    {
        try
        {
            gpuCountersAvailable = PerformanceCounterCategory.Exists("GPU Engine");
        }
        catch
        {
            gpuCountersAvailable = false;
        }
    }

    public IReadOnlyDictionary<int, ProcessRuntimeMetrics> ReadCurrentMetrics()
    {
        lock (sync)
        {
            var connectionCounts = NativeProcessMethods.ReadNetworkConnectionCounts();
            var gpuPercents = gpuCountersAvailable ? ReadGpuUsage() : new Dictionary<int, double>();
            var networkRates = networkUsageMonitor.ReadCurrentRates();
            var metrics = new Dictionary<int, ProcessRuntimeMetrics>();
            var sampledAtUtc = DateTime.UtcNow;
            SampleAdapters(sampledAtUtc);

            foreach (var process in Process.GetProcesses())
            {
                using (process)
                {
                    var pid = process.Id;
                    var diskRate = NativeProcessMethods.TryGetProcessDiskBytes(pid, out var totalDiskBytes)
                        ? ComputeDiskBytesPerSecond(pid, totalDiskBytes, sampledAtUtc)
                        : 0d;

                    connectionCounts.TryGetValue(pid, out var connectionCount);
                    gpuPercents.TryGetValue(pid, out var gpuPercent);
                    networkRates.TryGetValue(pid, out var networkRate);

                    metrics[pid] = new ProcessRuntimeMetrics(
                        diskRate,
                        networkRate.UploadBytesPerSecond,
                        networkRate.DownloadBytesPerSecond,
                        networkRate.TotalBytesPerSecond,
                        connectionCount,
                        gpuPercent,
                        networkRate.UploadedBytes,
                        networkRate.DownloadedBytes);
                }
            }

            networkUsageMonitor.CleanupState(metrics.Keys);
            CleanupState(metrics.Keys);
            return metrics;
        }
    }

    public bool IsNetworkTracing => networkUsageMonitor.IsTracing;

    public int NetworkEventsLost => networkUsageMonitor.EventsLost;

    public IReadOnlyDictionary<EndpointKey, EndpointUsage> EndpointUsage => networkUsageMonitor.LastEndpointUsage;

    public (double Upload, double Download) AttributedNetworkRates => networkUsageMonitor.LastAttributedRates;

    /// <summary>What the network adapters themselves moved, as a reference for the per-process figures.</summary>
    public (double Upload, double Download) AdapterNetworkRates { get; private set; }

    private (long Sent, long Received, DateTime SampleUtc)? lastAdapterSample;

    private void SampleAdapters(DateTime sampledAtUtc)
    {
        long sent = 0;
        long received = 0;
        try
        {
            foreach (var adapter in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up
                    || adapter.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                var statistics = adapter.GetIPStatistics();
                sent += statistics.BytesSent;
                received += statistics.BytesReceived;
            }
        }
        catch
        {
            return;
        }

        if (lastAdapterSample is { } previous)
        {
            var seconds = (sampledAtUtc - previous.SampleUtc).TotalSeconds;
            if (seconds > 0 && sent >= previous.Sent && received >= previous.Received)
            {
                AdapterNetworkRates = ((sent - previous.Sent) / seconds, (received - previous.Received) / seconds);
            }
        }

        lastAdapterSample = (sent, received, sampledAtUtc);
    }

    public void Dispose()
    {
        networkUsageMonitor.Dispose();
    }

    private double ComputeDiskBytesPerSecond(int pid, ulong totalDiskBytes, DateTime sampledAtUtc)
    {
        if (!lastDiskSamples.TryGetValue(pid, out var previous))
        {
            lastDiskSamples[pid] = (totalDiskBytes, sampledAtUtc);
            return 0d;
        }

        lastDiskSamples[pid] = (totalDiskBytes, sampledAtUtc);
        var elapsedSeconds = (sampledAtUtc - previous.SampleUtc).TotalSeconds;
        if (elapsedSeconds <= 0 || totalDiskBytes < previous.Bytes)
        {
            return 0d;
        }

        return (totalDiskBytes - previous.Bytes) / elapsedSeconds;
    }

    private Dictionary<int, double> ReadGpuUsage()
    {
        var usageByPid = new Dictionary<int, double>();
        InstanceDataCollection utilization;

        try
        {
            // One query for every engine instance. Creating a PerformanceCounter per instance re-reads
            // the whole performance registry each time; with hundreds of GPU engines that alone cost
            // roughly a quarter of a CPU core.
            gpuCategory ??= new PerformanceCounterCategory("GPU Engine");
            utilization = gpuCategory.ReadCategory()["Utilization Percentage"];
        }
        catch
        {
            return usageByPid;
        }

        if (utilization is null)
        {
            return usageByPid;
        }

        var activeInstances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (InstanceData instance in utilization.Values)
        {
            var pid = TryParseGpuPid(instance.InstanceName);
            if (!pid.HasValue)
            {
                continue;
            }

            activeInstances.Add(instance.InstanceName);
            var currentSample = instance.Sample;
            if (lastGpuSamples.TryGetValue(instance.InstanceName, out var previousSample))
            {
                double value;
                try
                {
                    value = CounterSample.Calculate(previousSample, currentSample);
                }
                catch
                {
                    value = 0;
                }

                if (!double.IsNaN(value) && !double.IsInfinity(value) && value > 0)
                {
                    usageByPid[pid.Value] = usageByPid.GetValueOrDefault(pid.Value) + value;
                }
            }

            lastGpuSamples[instance.InstanceName] = currentSample;
        }

        foreach (var staleInstance in lastGpuSamples.Keys.Where(key => !activeInstances.Contains(key)).ToArray())
        {
            lastGpuSamples.Remove(staleInstance);
        }

        return usageByPid;
    }

    private static int? TryParseGpuPid(string instanceName)
    {
        const string marker = "pid_";
        var start = instanceName.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return null;
        }

        start += marker.Length;
        var end = start;
        while (end < instanceName.Length && char.IsDigit(instanceName[end]))
        {
            end++;
        }

        return end > start && int.TryParse(instanceName[start..end], out var pid)
            ? pid
            : null;
    }

    private void CleanupState(IEnumerable<int> livePids)
    {
        var livePidSet = livePids.ToHashSet();
        foreach (var stalePid in lastDiskSamples.Keys.Where(pid => !livePidSet.Contains(pid)).ToArray())
        {
            lastDiskSamples.Remove(stalePid);
        }
    }
}

internal readonly record struct ProcessNetworkRate(
    double UploadBytesPerSecond,
    double DownloadBytesPerSecond,
    double TotalBytesPerSecond,
    ulong UploadedBytes = 0,
    ulong DownloadedBytes = 0);

internal sealed record StartupEntry(string Name, string Scope, string Type, string Location, string Command, string LastRunTime, string NextExecutionTime, string State = StartupToggle.Enabled);

internal static class StartupReader
{
    public static IEnumerable<StartupEntry> ReadStartupEntries()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in ReadStandardRegistryLocations())
        {
            if (seen.Add($"{entry.Type}|{entry.Location}|{entry.Name}|{entry.Command}"))
            {
                yield return entry;
            }
        }

        foreach (var entry in ReadStartupFolder(Environment.SpecialFolder.Startup, "Current user"))
        {
            yield return entry;
        }

        foreach (var entry in ReadStartupFolder(Environment.SpecialFolder.CommonStartup, "All users"))
        {
            yield return entry;
        }
    }

    public static IEnumerable<StartupEntry> ReadScheduledTaskStartupEntries()
    {
        return ReadScheduledStartupTasks();
    }

    private static IEnumerable<StartupEntry> ReadStandardRegistryLocations()
    {
        var locations = new (RegistryHive Hive, RegistryView View, string SubKeyPath, string Scope, string Type)[]
        {
            (RegistryHive.CurrentUser, RegistryView.Default, @"Software\Microsoft\Windows\CurrentVersion\Run", "Current user", "Registry Run"),
            (RegistryHive.CurrentUser, RegistryView.Default, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", "Current user", "Registry RunOnce"),
            (RegistryHive.CurrentUser, RegistryView.Default, @"Software\Microsoft\Windows\CurrentVersion\RunServices", "Current user", "Registry RunServices"),
            (RegistryHive.CurrentUser, RegistryView.Default, @"Software\Microsoft\Windows\CurrentVersion\RunServicesOnce", "Current user", "Registry RunServicesOnce"),
            (RegistryHive.CurrentUser, RegistryView.Default, @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run", "Current user", "Registry Policy Run"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Run", "All users x64", "Registry Run"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", "All users x64", "Registry RunOnce"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\RunServices", "All users x64", "Registry RunServices"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\RunServicesOnce", "All users x64", "Registry RunServicesOnce"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run", "All users x64", "Registry Policy Run"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, @"Software\Microsoft\Windows\CurrentVersion\Run", "All users x86", "Registry Run"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", "All users x86", "Registry RunOnce"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, @"Software\Microsoft\Windows\CurrentVersion\RunServices", "All users x86", "Registry RunServices"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, @"Software\Microsoft\Windows\CurrentVersion\RunServicesOnce", "All users x86", "Registry RunServicesOnce"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer\Run", "All users x86", "Registry Policy Run"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", "System", "Winlogon Shell"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", "System", "Winlogon Userinit"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, @"System\CurrentControlSet\Control\Terminal Server\Wds\rdpwd", "System", "Terminal Server StartupPrograms")
        };

        foreach (var location in locations)
        {
            foreach (var entry in ReadRegistryEntries(location.Hive, location.View, location.SubKeyPath, location.Scope, location.Type))
            {
                yield return entry;
            }
        }
    }

    private static IEnumerable<StartupEntry> ReadRegistryEntries(RegistryHive hive, RegistryView view, string subKeyPath, string scope, string type)
    {
        using var key = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(subKeyPath);
        if (key is null)
        {
            yield break;
        }

        foreach (var valueName in key.GetValueNames())
        {
            if (type == "Winlogon Shell" && !valueName.Equals("Shell", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (type == "Winlogon Userinit" && !valueName.Equals("Userinit", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (type == "Terminal Server StartupPrograms" && !valueName.Equals("StartupPrograms", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var nextExecution = type switch
            {
                "Registry Run" or "Registry RunServices" or "Registry Policy Run" => "At sign-in",
                "Registry RunOnce" or "Registry RunServicesOnce" => "Next sign-in",
                "Winlogon Shell" or "Winlogon Userinit" => "At sign-in",
                "Terminal Server StartupPrograms" => "At session start",
                _ => "Unavailable"
            };

            yield return new StartupEntry(
                valueName,
                scope,
                type,
                $@"{hive} [{view}]\{subKeyPath}",
                key.GetValue(valueName)?.ToString() ?? string.Empty,
                "Unavailable",
                nextExecution);
        }
    }

    private static IEnumerable<StartupEntry> ReadStartupFolder(Environment.SpecialFolder folder, string scope)
    {
        var path = Environment.GetFolderPath(folder);
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            yield break;
        }

        foreach (var file in Directory.EnumerateFiles(path).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            // desktop.ini only stores the folder's display settings; Windows never runs it.
            if (Path.GetFileName(file).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            yield return new StartupEntry(Path.GetFileNameWithoutExtension(file), scope, "Startup folder", path, file, "Unavailable", "At sign-in");
        }
    }

    private static IEnumerable<StartupEntry> ReadScheduledStartupTasks()
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = "schtasks.exe",
            Arguments = "/query /fo csv /v",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };

        using var process = Process.Start(startInfo);
        if (process is null)
        {
            yield break;
        }

        var output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(15000))
        {
            try
            {
                process.Kill();
            }
            catch
            {
            }

            yield break;
        }

        if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
        {
            yield break;
        }

        var rows = ParseCsv(output);
        if (rows.Count < 2)
        {
            yield break;
        }

        var headers = rows[0];
        var headerMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var headerIndex = 0; headerIndex < headers.Count; headerIndex++)
        {
            headerMap.TryAdd(headers[headerIndex], headerIndex);
        }

        var seenTasks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 1; index < rows.Count; index++)
        {
            var row = rows[index];
            // schtasks repeats the header row for every task folder.
            if (row.Count > 0 && row.SequenceEqual(headers))
            {
                continue;
            }

            var scheduleType = GetCsvValue(row, headerMap, "Schedule Type");
            if (!(scheduleType.Contains("logon", StringComparison.OrdinalIgnoreCase)
                || scheduleType.Contains("startup", StringComparison.OrdinalIgnoreCase)
                || scheduleType.Contains("boot", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var taskName = GetCsvValue(row, headerMap, "TaskName");
            // A task with several triggers is listed once per trigger.
            if (!seenTasks.Add(taskName))
            {
                continue;
            }

            var command = GetCsvValue(row, headerMap, "Task To Run");
            if (string.IsNullOrWhiteSpace(command))
            {
                command = GetCsvValue(row, headerMap, "Actions");
            }

            yield return new StartupEntry(
                taskName,
                "Task Scheduler",
                "Scheduled Task",
                @"Task Scheduler Library",
                command,
                NormalizeTaskTime(GetCsvValue(row, headerMap, "Last Run Time")),
                NormalizeTaskTime(GetCsvValue(row, headerMap, "Next Run Time")),
                GetCsvValue(row, headerMap, "Scheduled Task State") is { Length: > 0 } state ? state : StartupToggle.Enabled);
        }
    }

    private static string NormalizeTaskTime(string value)
    {
        return string.IsNullOrWhiteSpace(value) || value.Equals("N/A", StringComparison.OrdinalIgnoreCase)
            ? "Unavailable"
            : value;
    }

    private static string GetCsvValue(IReadOnlyList<string> row, IReadOnlyDictionary<string, int> headerMap, string header)
    {
        return headerMap.TryGetValue(header, out var index) && index < row.Count
            ? row[index]
            : string.Empty;
    }

    internal static List<List<string>> ParseCsv(string csv)
    {
        List<List<string>> rows = [];
        List<string> currentRow = [];
        System.Text.StringBuilder currentValue = new();
        var inQuotes = false;

        for (var index = 0; index < csv.Length; index++)
        {
            var ch = csv[index];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (index + 1 < csv.Length && csv[index + 1] == '"')
                    {
                        currentValue.Append('"');
                        index++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    currentValue.Append(ch);
                }

                continue;
            }

            if (ch == '"')
            {
                inQuotes = true;
            }
            else if (ch == ',')
            {
                currentRow.Add(currentValue.ToString());
                currentValue.Clear();
            }
            else if (ch == '\r')
            {
            }
            else if (ch == '\n')
            {
                currentRow.Add(currentValue.ToString());
                currentValue.Clear();
                if (currentRow.Count > 1 || (currentRow.Count == 1 && !string.IsNullOrWhiteSpace(currentRow[0])))
                {
                    rows.Add(currentRow);
                }

                currentRow = [];
            }
            else
            {
                currentValue.Append(ch);
            }
        }

        if (currentValue.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(currentValue.ToString());
            rows.Add(currentRow);
        }

        return rows;
    }
}

internal sealed record ServiceEntry(string ServiceName, string DisplayName, string Status, string StartType);

internal static class ServiceReader
{
    public static IEnumerable<ServiceEntry> ReadServices()
    {
        foreach (var service in System.ServiceProcess.ServiceController.GetServices().OrderBy(service => service.DisplayName, StringComparer.OrdinalIgnoreCase))
        {
            using (service)
            {
                yield return new ServiceEntry(
                    service.ServiceName,
                    service.DisplayName,
                    service.Status.ToString(),
                    NativeProcessMethods.TryReadServiceStartType(service.ServiceName));
            }
        }
    }
}

internal enum ServiceAction
{
    Start,
    Stop
}
