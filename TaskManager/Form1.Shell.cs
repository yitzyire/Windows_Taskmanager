using System.Drawing.Drawing2D;

namespace TaskManager;

/// <summary>
/// Windows 11-style shell: a navigation pane on the left and the content on a rounded "layer" with a
/// page header and live performance cards. The original tab control stays underneath, with its tab
/// strip hidden, so every page and handler keeps working unchanged.
/// </summary>
public partial class Form1
{
    private readonly SystemPerformanceSampler systemSampler = new();
    private readonly ServiceHostMap serviceHostMap = new();
    private bool refreshPaused;

    private void SetRefreshPaused(bool paused)
    {
        if (refreshPaused == paused)
        {
            return;
        }

        refreshPaused = paused;
        UpdatePageHeader();
    }

    /// <summary>"Dnscache (DNS Client), nsi (Network Store Interface Service)", or "-" for none.</summary>
    private string DescribeHostedServices(int processId)
    {
        var services = serviceHostMap.Get(processId);
        return services.Count == 0
            ? "-"
            : string.Join(Environment.NewLine, services.Select(service => $"{service.Name}  ({service.DisplayName})"));
    }
    private NavRail navRail = null!;
    private Panel contentLayer = null!;
    private PerformanceStrip performanceStrip = null!;
    private Label pageTitleLabel = null!;
    private Label pageSubtitleLabel = null!;
    private ContextMenuStrip moreMenu = null!;
    private Button detailsToggleButton = null!;
    private bool detailsHidden;
    private readonly Dictionary<TabPage, (string Key, string Title, Label Status)> pages = [];

    private int S(int value) => Drawing.Scale(this, value);

    private void BuildModernShell()
    {
        SuspendLayout();

        pages[processesTabPage] = ("processes", "Processes", processStatusLabel);
        pages[processHistoryTabPage] = ("history", "Process history", processHistoryStatusLabel);
        pages[startupTabPage] = ("startup", "Startup apps", startupStatusLabel);
        pages[tasksTabPage] = ("tasks", "Scheduled tasks", tasksStatusLabel);
        pages[servicesTabPage] = ("services", "Services", servicesStatusLabel);
        pages[conTabPage] = ("network", "Network activity", callsStatusLabel);

        // The menu bar and tab strip are replaced by the navigation pane. Menu commands move to "More".
        mainMenuStrip.Visible = false;
        tabHeaderPanel.Visible = false;
        moreMenu = new ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            BackColor = Theme.SurfaceRaised,
            ForeColor = Theme.Text,
            Font = Theme.Ui(9.5F),
            ShowImageMargin = false,
            Padding = new Padding(4)
        };
        moreMenu.Items.AddRange(fileToolStripMenuItem.DropDownItems.Cast<ToolStripItem>().ToArray());

        navRail = new NavRail { Dock = DockStyle.Left, Subtitle = IsElevated ? "Administrator" : "Standard user" };
        navRail.Width = navRail.ExpandedOrCompactWidth;
        navRail.AddItem(new NavRail.NavItem("processes", Glyphs.Apps, "Processes"));
        navRail.AddItem(new NavRail.NavItem("history", Glyphs.History, "Process history"));
        navRail.AddItem(new NavRail.NavItem("startup", Glyphs.Power, "Startup apps"));
        navRail.AddItem(new NavRail.NavItem("tasks", Glyphs.Calendar, "Scheduled tasks"));
        navRail.AddItem(new NavRail.NavItem("services", Glyphs.Manage, "Services"));
        navRail.AddItem(new NavRail.NavItem("network", Glyphs.Network, "Network"));
        if (!IsElevated)
        {
            navRail.AddItem(new NavRail.NavItem("admin", Glyphs.Shield, "Run as administrator", IsFooter: true));
        }

        navRail.AddItem(new NavRail.NavItem("refresh", Glyphs.Refresh, "Refresh   (F5)", IsFooter: true));
        navRail.AddItem(new NavRail.NavItem("more", Glyphs.More, "More", IsFooter: true));
        navRail.ItemClicked += OnNavItemClicked;

        contentLayer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Background,
            Padding = new Padding(S(24), S(18), S(20), S(14))
        };
        contentLayer.Resize += (_, _) => ShapeContentLayer();
        contentLayer.Paint += PaintContentLayerEdge;

        var header = new Panel { Dock = DockStyle.Top, Height = S(62), BackColor = Theme.Background };
        pageTitleLabel = new Label
        {
            AutoSize = true,
            Font = new Font(Theme.UiDisplayFontFamily, 19F, FontStyle.Bold),
            ForeColor = Theme.Text,
            Location = new Point(0, 0),
            UseMnemonic = false
        };
        pageSubtitleLabel = new Label
        {
            AutoSize = false,
            AutoEllipsis = true,
            Font = Theme.Ui(9.25F),
            ForeColor = Theme.TextMuted,
            Location = new Point(S(2), S(38)),
            Height = S(20),
            Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Right,
            UseMnemonic = false
        };
        detailsToggleButton = new Button
        {
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Height = S(32),
            Text = "Hide details",
            TabStop = false
        };
        StyleButton(detailsToggleButton, Theme.Surface);
        detailsToggleButton.Top = S(8);
        detailsToggleButton.Width = S(124);
        detailsToggleButton.Click += (_, _) => SetDetailsHidden(!detailsHidden);
        header.Controls.Add(pageTitleLabel);
        header.Controls.Add(pageSubtitleLabel);
        header.Controls.Add(detailsToggleButton);
        header.Resize += (_, _) =>
        {
            detailsToggleButton.Left = header.Width - detailsToggleButton.Width;
            pageSubtitleLabel.Width = Math.Max(0, header.Width - detailsToggleButton.Width - S(16));
        };

        performanceStrip = new PerformanceStrip { Dock = DockStyle.Top, Height = S(92) };
        performanceStrip.AddCard("cpu", "CPU", Theme.Accent, fixedMax: 100);
        performanceStrip.AddCard("memory", "Memory", Theme.Purple, fixedMax: 100);
        performanceStrip.AddCard("disk", "Disk", Theme.Good);
        performanceStrip.AddCard("network", "Network", Theme.Warn);
        performanceStrip.AddCard("gpu", "GPU", Theme.Pink, fixedMax: 100);
        performanceStrip.CardClicked += OnPerformanceCardClicked;

        var spacer = new Panel { Dock = DockStyle.Top, Height = S(14), BackColor = Theme.Background };

        Controls.Remove(mainTabControl);
        mainTabControl.Dock = DockStyle.Fill;
        contentLayer.Controls.Add(mainTabControl);
        contentLayer.Controls.Add(spacer);
        contentLayer.Controls.Add(performanceStrip);
        contentLayer.Controls.Add(header);

        Controls.Add(contentLayer);
        Controls.Add(navRail);
        BackColor = Theme.Window;

        foreach (TabPage page in mainTabControl.TabPages)
        {
            page.Padding = new Padding(0);
            page.BackColor = Theme.Background;
        }

        foreach (var (page, info) in pages)
        {
            info.Status.Visible = false;
            info.Status.TextChanged += (_, _) =>
            {
                if (mainTabControl.SelectedTab == page)
                {
                    UpdatePageHeader();
                }
            };
        }

        Resize += (_, _) => navRail.Compact = ClientSize.Width < S(1180);
        foreach (var grid in new[] { processGrid, processHistoryGrid, startupGrid, tasksGrid, servicesGrid, callsGrid })
        {
            // A list selects its first row when its window is first created (the first time its page
            // opens). Undo that one automatic pick so nothing is selected until the user chooses.
            grid.HandleCreated += (_, _) => grid.BeginInvoke(() =>
            {
                ClearGridSelection(grid);
                UpdateDetailsVisibility();
            });
        }

        foreach (var grid in new[] { processGrid, processHistoryGrid, startupGrid, tasksGrid })
        {
            grid.SelectionChanged += (_, _) => UpdateDetailsVisibility();
            // Hide details lasts until the next row the user picks: clicking a row opens it again.
            grid.CellMouseDown += (_, e) =>
            {
                if (e.Button == MouseButtons.Left && e.RowIndex >= 0 && detailsHidden)
                {
                    SetDetailsHidden(false);
                }
            };
        }

        UpdateDetailsVisibility();
        ResumeLayout(true);
        UpdateShellSelection();
    }

    /// <summary>Hides or shows the details panel on every page, giving the list the full width.</summary>
    private void SetDetailsHidden(bool hidden)
    {
        detailsHidden = hidden;
        detailsToggleButton.Text = hidden ? "Show details" : "Hide details";
        UpdateDetailsVisibility();
    }

    /// <summary>
    /// The details panel only takes space when there is something to show: it opens when a row is
    /// selected and stays closed while nothing is, or while the user has hidden it.
    /// </summary>
    private void UpdateDetailsVisibility()
    {
        var opened = false;
        foreach (var split in inspectorSplits)
        {
            var grid = FindGrid(split.Panel1);
            var collapse = detailsHidden || grid?.CurrentRow is null;
            if (split.Panel2Collapsed != collapse)
            {
                split.Panel2Collapsed = collapse;
                opened |= !collapse;
            }
        }

        if (opened)
        {
            ConfigureInspectorSplits();
        }

        // The header button only appears when there is a row whose details could be shown.
        if (detailsToggleButton is not null)
        {
            var currentSplit = inspectorSplits.FirstOrDefault(split => mainTabControl.SelectedTab?.Contains(split) == true);
            var show = currentSplit is not null && FindGrid(currentSplit.Panel1)?.CurrentRow is not null;
            if (!show && detailsToggleButton.Focused)
            {
                // Hiding a focused control hands focus to the list, which would then select its first row.
                ActiveControl = null;
            }

            detailsToggleButton.Visible = show;
        }

        static DataGridView? FindGrid(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                if ((child as DataGridView ?? FindGrid(child)) is { } found)
                {
                    return found;
                }
            }

            return null;
        }
    }

    private void UpdateShellSelection()
    {
        if (navRail is null)
        {
            return;
        }

        if (mainTabControl.SelectedTab is TabPage page && pages.TryGetValue(page, out var info))
        {
            navRail.SelectedKey = info.Key;
        }

        UpdatePageHeader();
    }

    private void UpdatePageHeader()
    {
        if (pageTitleLabel is null || mainTabControl.SelectedTab is not TabPage page || !pages.TryGetValue(page, out var info))
        {
            return;
        }

        pageTitleLabel.Text = info.Title;
        pageSubtitleLabel.Text = refreshPaused
            ? $"\u23F8  Paused while Ctrl is held  \u00B7  {info.Status.Text}"
            : info.Status.Text;
        UpdateDetailsVisibility();
    }

    private void OnNavItemClicked(NavRail.NavItem item)
    {
        switch (item.Key)
        {
            case "admin":
                RestartAsAdministrator();
                return;
            case "refresh":
                _ = RefreshProcessesAsync();
                return;
            case "more":
                var bounds = navRail.GetItemBounds(item);
                moreMenu.Show(navRail, new Point(bounds.Right + S(4), bounds.Bottom - moreMenu.PreferredSize.Height));
                return;
        }

        var target = pages.FirstOrDefault(pair => pair.Value.Key == item.Key).Key;
        if (target is not null)
        {
            mainTabControl.SelectedTab = target;
        }
    }

    /// <summary>Clicking a card jumps to the processes using that resource the most.</summary>
    private void OnPerformanceCardClicked(string key)
    {
        if (key == "network" && processRuntimeMetricsProvider.IsNetworkTracing)
        {
            mainTabControl.SelectedTab = conTabPage;
            return;
        }

        var column = key switch
        {
            "cpu" => "CpuColumn",
            "memory" => "MemoryColumn",
            "disk" => "DiskColumn",
            "network" => "NetworkColumn",
            "gpu" => "GpuColumn",
            _ => null
        };
        if (column is null)
        {
            return;
        }

        mainTabControl.SelectedTab = processesTabPage;
        processSortColumnName = column;
        processSortOrder = SortOrder.Descending;
        UpdateProcessSortGlyphs();
        RenderProcessTree();
    }

    private void UpdatePerformanceStrip(IReadOnlyDictionary<int, ProcessSnapshot> snapshot)
    {
        if (performanceStrip is null)
        {
            return;
        }

        var cpu = systemSampler.ReadCpuPercent();
        var cpuCard = performanceStrip["cpu"];
        cpuCard.Value = $"{cpu:N0}%";
        cpuCard.Detail = $"{Environment.ProcessorCount} logical processors";
        cpuCard.Push(cpu);

        var (usedGb, totalGb, memoryPercent) = systemSampler.ReadMemory();
        var memoryCard = performanceStrip["memory"];
        memoryCard.Value = $"{memoryPercent:N0}%";
        memoryCard.Detail = $"{usedGb:N1} of {totalGb:N1} GB in use";
        memoryCard.Push(memoryPercent);

        var disk = snapshot.Values.Sum(process => process.DiskBytesPerSecond);
        var diskCard = performanceStrip["disk"];
        diskCard.Value = FormatThroughputColumn(disk);
        diskCard.Detail = "Read + write, all processes";
        diskCard.Push(disk);

        var (upload, download) = processRuntimeMetricsProvider.AdapterNetworkRates;
        var networkCard = performanceStrip["network"];
        networkCard.Value = FormatThroughputColumn(upload + download);
        networkCard.Detail = $"\u2193 {FormatThroughputColumn(download)}   \u2191 {FormatThroughputColumn(upload)}";
        networkCard.Push(upload + download);

        var gpu = Math.Min(100, snapshot.Values.Sum(process => process.GpuPercent));
        var gpuCard = performanceStrip["gpu"];
        gpuCard.Value = $"{gpu:N0}%";
        gpuCard.Detail = "All engines";
        gpuCard.Push(gpu);

        performanceStrip.Invalidate();
    }

    /// <summary>The content layer has a rounded top-left corner where it meets the navigation pane.</summary>
    private void ShapeContentLayer()
    {
        if (contentLayer.Width <= 0 || contentLayer.Height <= 0)
        {
            return;
        }

        var radius = S(10);
        using var path = new GraphicsPath();
        path.AddArc(0, 0, radius * 2, radius * 2, 180, 90);
        path.AddLine(radius, 0, contentLayer.Width, 0);
        path.AddLine(contentLayer.Width, 0, contentLayer.Width, contentLayer.Height);
        path.AddLine(contentLayer.Width, contentLayer.Height, 0, contentLayer.Height);
        path.CloseFigure();
        contentLayer.Region?.Dispose();
        contentLayer.Region = new Region(path);
        contentLayer.Invalidate();
    }

    private void PaintContentLayerEdge(object? sender, PaintEventArgs e)
    {
        var radius = S(10);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Theme.Border);
        g.DrawArc(pen, 0, 0, radius * 2, radius * 2, 180, 90);
        g.DrawLine(pen, radius, 0, contentLayer.Width, 0);
        g.DrawLine(pen, 0, radius, 0, contentLayer.Height);
    }

    private void SetupModernGrids()
    {
        foreach (var grid in new[] { processGrid, processHistoryGrid, startupGrid, tasksGrid, servicesGrid, callsGrid })
        {
            ModernGrid.Attach(grid);
        }

        ModernGrid.SetNameColumn(processGrid, "NameColumn", (int rowIndex, out NameCell cell) =>
        {
            if (!TryGetProcessRow(rowIndex, out var row))
            {
                cell = default;
                return false;
            }

            var services = ServiceHostMap.Describe(serviceHostMap.Get(row.State.ProcessId));
            var text = services.Length == 0 ? row.State.Name : $"{row.State.Name}  \u00B7  {services}";
            cell = new NameCell(text, row.Depth, row.HasChildren, row.IsExpanded, row.State.ExecutablePath, ShowTree: true);
            return true;
        });

        ModernGrid.SetNameColumn(processHistoryGrid, "HistoryName", (int rowIndex, out NameCell cell) =>
        {
            if (!TryGetProcessHistoryRow(rowIndex, out var row))
            {
                cell = default;
                return false;
            }

            var path = row.Entry.BinaryPath is "Unavailable" or "" ? null : row.Entry.BinaryPath;
            cell = new NameCell(row.Entry.Name, row.Depth, row.HasChildren, row.IsExpanded, path, ShowTree: true);
            return true;
        });

        ModernGrid.SetNameColumn(callsGrid, "ConnectionBinary", (int rowIndex, out NameCell cell) =>
        {
            if (rowIndex < 0 || rowIndex >= callsGrid.Rows.Count
                || callsGrid.Rows[rowIndex].Tag is not ConnectionRecordKey key
                || !connectionRecords.TryGetValue(key, out var record))
            {
                cell = default;
                return false;
            }

            cell = new NameCell(record.BinaryName, IconPath: record.BinaryPath);
            return true;
        });

        static Color StatusColor(string status) => status switch
        {
            "Running" or "Enabled" => Theme.Good,
            "Closed" or "Exited" => Theme.Bad,
            "Stopped" or "Disabled" => Theme.TextMuted,
            _ when status.Contains("Pending", StringComparison.OrdinalIgnoreCase) => Theme.Warn,
            _ => Theme.Accent
        };
        ModernGrid.SetBadgeColumn(processGrid, "StatusColumn", StatusColor);
        ModernGrid.SetBadgeColumn(processHistoryGrid, "HistoryStatus", StatusColor);
        ModernGrid.SetBadgeColumn(servicesGrid, "ServiceStatus", StatusColor);
        ModernGrid.SetBadgeColumn(startupGrid, "StartupStatus", StatusColor);
        ModernGrid.SetBadgeColumn(tasksGrid, "TaskStatus", StatusColor);

        foreach (var (grid, column) in new[] { (startupGrid, "StartupName"), (tasksGrid, "TaskName") })
        {
            ModernGrid.SetNameColumn(grid, column, (int rowIndex, out NameCell cell) =>
            {
                if (rowIndex < 0 || rowIndex >= grid.Rows.Count || grid.Rows[rowIndex].Tag is not StartupEntry entry)
                {
                    cell = default;
                    return false;
                }

                cell = new NameCell(grid == tasksGrid ? entry.Name.TrimStart('\\') : entry.Name, IconCommand: entry.Command);
                return true;
            });
        }
    }
}
