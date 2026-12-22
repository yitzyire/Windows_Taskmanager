using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace TaskManager;

/// <summary>Single source of truth for colours and fonts.</summary>
internal static class Theme
{
    // Layers, darkest to lightest: window chrome + navigation, the content layer, cards on it,
    // controls inside cards, and hover.
    public static readonly Color Window = Color.FromArgb(16, 17, 21);
    public static readonly Color Background = Color.FromArgb(24, 26, 31);
    public static readonly Color Surface = Color.FromArgb(31, 34, 40);
    public static readonly Color SurfaceRaised = Color.FromArgb(39, 43, 51);
    public static readonly Color SurfaceHover = Color.FromArgb(36, 40, 48);
    public static readonly Color NavHover = Color.FromArgb(28, 30, 36);
    public static readonly Color NavSelected = Color.FromArgb(34, 37, 45);
    public static readonly Color Border = Color.FromArgb(44, 48, 57);
    public static readonly Color GridLine = Color.FromArgb(32, 35, 43);
    public static readonly Color Text = Color.FromArgb(236, 238, 243);
    public static readonly Color TextSoft = Color.FromArgb(196, 201, 211);
    public static readonly Color TextMuted = Color.FromArgb(140, 147, 161);
    public static readonly Color TextFaint = Color.FromArgb(100, 106, 118);
    public static readonly Color Accent = Color.FromArgb(96, 165, 250);
    public static readonly Color AccentAlt = Color.FromArgb(139, 92, 246);
    public static readonly Color Purple = Color.FromArgb(167, 139, 250);
    public static readonly Color Pink = Color.FromArgb(244, 114, 182);
    public static readonly Color Selection = Color.FromArgb(35, 52, 82);
    public static readonly Color SelectionInactive = Color.FromArgb(38, 44, 56);
    public static readonly Color Good = Color.FromArgb(52, 211, 153);
    public static readonly Color Bad = Color.FromArgb(248, 113, 113);
    public static readonly Color Warn = Color.FromArgb(251, 191, 36);
    public static readonly Color Heat = Color.FromArgb(251, 191, 36);

    public static readonly string UiFontFamily = PickFont("Segoe UI Variable Text", "Segoe UI");
    public static readonly string UiDisplayFontFamily = PickFont("Segoe UI Variable Display", "Segoe UI");
    public static readonly string MonoFontFamily = PickFont("Cascadia Mono", "Consolas");

    public static Font Ui(float size = 9.5F, FontStyle style = FontStyle.Regular) => new(UiFontFamily, size, style);

    public static Font UiSemibold(float size = 9.5F) => new(PickFont("Segoe UI Variable Text Semibold", "Segoe UI Semibold"), size);

    public static Font Mono(float size = 9F) => new(MonoFontFamily, size);

    /// <summary>Mixes <paramref name="tint"/> over <paramref name="baseColor"/> by <paramref name="amount"/> (0..1).</summary>
    public static Color Blend(Color baseColor, Color tint, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        return Color.FromArgb(
            (int)(baseColor.R + ((tint.R - baseColor.R) * amount)),
            (int)(baseColor.G + ((tint.G - baseColor.G) * amount)),
            (int)(baseColor.B + ((tint.B - baseColor.B) * amount)));
    }

    internal static string PickFont(string preferred, string fallback)
    {
        using var installed = new InstalledFontCollection();
        return installed.Families.Any(family => family.Name.Equals(preferred, StringComparison.OrdinalIgnoreCase))
            ? preferred
            : fallback;
    }
}

public partial class Form1
{
    private static readonly string[] NumericProcessColumns = ["PidColumn", "CpuColumn", "MemoryColumn", "GpuColumn", "DiskColumn", "NetworkColumn"];

    private void ApplyModernTheme()
    {
        BackColor = Theme.Background;
        Font = Theme.Ui();

        mainMenuStrip.BackColor = Theme.Background;
        mainMenuStrip.ForeColor = Theme.Text;
        mainMenuStrip.Font = Theme.Ui(9F);
        mainMenuStrip.Padding = new Padding(10, 4, 0, 2);
        processContextMenu.BackColor = Theme.SurfaceRaised;
        processContextMenu.ForeColor = Theme.Text;
        processContextMenu.Font = Theme.Ui(9F);
        processContextMenu.Renderer = new DarkMenuRenderer();

        StyleTabStrip();

        mainTabControl.BackColor = Theme.Background;
        foreach (TabPage page in mainTabControl.TabPages)
        {
            page.BackColor = Theme.Background;
            page.Padding = new Padding(16, 6, 16, 12);
        }

        foreach (var panel in new[] { processToolbarPanel, processHistoryToolbarPanel, startupToolbarPanel, tasksToolbarPanel, servicesToolbarPanel, callsToolbarPanel })
        {
            panel.BackColor = Theme.Background;
            panel.Height = 52;
            foreach (Control child in panel.Controls)
            {
                if (child is Label label && label.TextAlign == ContentAlignment.MiddleRight)
                {
                    // Anchored to a not-yet-sized panel these labels drift off-screen; dock them instead.
                    label.Anchor = AnchorStyles.None;
                    label.Dock = DockStyle.Right;
                    label.Width = 720;
                    label.Padding = new Padding(0, 0, 4, 0);
                    label.AutoEllipsis = true;
                    label.ForeColor = Theme.TextMuted;
                    label.Font = Theme.Ui(9F);
                }
            }
        }

        StyleSearchBox(processSearchTextBox, processSearchLabel, "Search name, path or PID   (Ctrl+F)");
        StyleSearchBox(processHistorySearchTextBox, processHistorySearchLabel, "Search name, path, PID or command line");

        StyleButton(refreshStartupButton, Theme.SurfaceRaised);
        StyleButton(refreshTasksButton, Theme.SurfaceRaised);
        StyleButton(refreshServicesButton, Theme.SurfaceRaised);
        StyleButton(clearCallsButton, Theme.SurfaceRaised);
        StyleButton(startServiceButton, Theme.Blend(Theme.SurfaceRaised, Theme.Good, 0.35));
        StyleButton(stopServiceButton, Theme.Blend(Theme.SurfaceRaised, Theme.Bad, 0.35));

        foreach (var grid in new[] { processGrid, processHistoryGrid, startupGrid, tasksGrid, servicesGrid, callsGrid })
        {
            StyleGrid(grid);
        }

        foreach (var columnName in NumericProcessColumns)
        {
            var column = processGrid.Columns[columnName];
            if (column is not null)
            {
                column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            }
        }

        foreach (var columnName in new[] { "ConnectionPid", "ConnectionUpload", "ConnectionDownload", "ConnectionTotal" })
        {
            var column = callsGrid.Columns[columnName];
            if (column is not null)
            {
                column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
                column.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
            }
        }

        foreach (var (grid, columnName) in new[] { (processGrid, "CommandLineColumn"), (processGrid, "PathColumn"), (processHistoryGrid, "HistoryCommandLine"), (processHistoryGrid, "HistoryPath"), (startupGrid, "StartupCommand"), (tasksGrid, "TaskCommand") })
        {
            var column = grid.Columns[columnName];
            if (column is not null)
            {
                column.DefaultCellStyle.Font = Theme.Mono(8.75F);
                column.DefaultCellStyle.ForeColor = Theme.TextMuted;
            }
        }

        ApplyDarkScrollbars(this);
        processesSplitContainer.BackColor = Theme.Background;
        processesSplitContainer.SplitterWidth = Drawing.Scale(this, 14);
    }

    private void StyleTabStrip()
    {
        tabHeaderPanel.BackColor = Theme.Background;
        tabHeaderPanel.Height = 46;
        tabHeaderPanel.Padding = new Padding(12, 0, 0, 0);
        tabHeaderPanel.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, tabHeaderPanel.Height - 1, tabHeaderPanel.Width, tabHeaderPanel.Height - 1);
        };

        var x = 12;
        foreach (var button in new[] { processesTabButton, processHistoryTabButton, startupTabButton, tasksTabButton, servicesTabButton, conTabButton })
        {
            button.Font = Theme.UiSemibold(9.5F);
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = Theme.Background;
            button.FlatAppearance.MouseDownBackColor = Theme.Background;
            button.BackColor = Theme.Background;
            button.Cursor = Cursors.Hand;
            var width = TextRenderer.MeasureText(button.Text, button.Font).Width + 28;
            button.SetBounds(x, 0, width, tabHeaderPanel.Height - 1);
            x += width + 2;
            button.Paint += (_, e) =>
            {
                if (button.Tag is true)
                {
                    using var brush = new SolidBrush(Theme.Accent);
                    e.Graphics.FillRectangle(brush, 12, button.Height - 3, button.Width - 24, 3);
                }
            };
            button.MouseEnter += (_, _) => { if (button.Tag is not true) button.ForeColor = Theme.Text; };
            button.MouseLeave += (_, _) => { if (button.Tag is not true) button.ForeColor = Theme.TextMuted; };
        }
    }

    private static void StyleTabButton(Button button, bool isSelected)
    {
        button.Tag = isSelected;
        button.BackColor = Theme.Background;
        button.ForeColor = isSelected ? Theme.Text : Theme.TextMuted;
        button.Invalidate();
    }

    private static void StyleSearchBox(TextBox textBox, Label label, string placeholder)
    {
        var parent = textBox.Parent!;
        label.Visible = false;

        var host = new Panel
        {
            BackColor = Theme.SurfaceRaised,
            Location = new Point(0, 10),
            Size = new Size(400, 32),
            Padding = new Padding(12, 7, 12, 4),
            Cursor = Cursors.IBeam
        };
        host.Resize += (_, _) => RoundCorners(host, 9);
        RoundCorners(host, 9);
        host.Click += (_, _) => textBox.Focus();

        parent.Controls.Remove(textBox);
        textBox.BackColor = Theme.SurfaceRaised;
        textBox.ForeColor = Theme.Text;
        textBox.BorderStyle = BorderStyle.None;
        textBox.Font = Theme.Ui(9.75F);
        textBox.PlaceholderText = placeholder;
        textBox.Dock = DockStyle.Fill;
        host.Controls.Add(textBox);
        parent.Controls.Add(host);
    }

    private static void StyleButton(Button button, Color background)
    {
        button.BackColor = background;
        button.ForeColor = Theme.Text;
        button.Font = Theme.UiSemibold(9F);
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Theme.Blend(background, Color.White, 0.08);
        button.FlatAppearance.MouseDownBackColor = Theme.Blend(background, Color.White, 0.14);
        button.Cursor = Cursors.Hand;
        button.Top = 10;
        button.Height = 32;
        button.Padding = new Padding(10, 0, 10, 0);
        button.Width = Math.Max(button.Width, TextRenderer.MeasureText(button.Text, button.Font).Width + 36);
        button.Resize += (_, _) => RoundCorners(button, button.Height / 2);
        RoundCorners(button, button.Height / 2);
    }

    private static void StyleGrid(DataGridView grid)
    {
        grid.BackgroundColor = Theme.Background;
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Theme.GridLine;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.ColumnHeadersHeight = 36;
        grid.RowHeadersVisible = false;
        grid.RowTemplate.Height = 30;
        grid.Font = Theme.Ui(9.25F);

        var header = grid.ColumnHeadersDefaultCellStyle;
        header.BackColor = Theme.Background;
        header.ForeColor = Theme.TextMuted;
        header.SelectionBackColor = Theme.Background;
        header.SelectionForeColor = Theme.TextMuted;
        header.Font = Theme.UiSemibold(8.75F);
        header.Padding = new Padding(8, 0, 8, 0);
        header.WrapMode = DataGridViewTriState.False;

        var cell = grid.DefaultCellStyle;
        cell.BackColor = Theme.Background;
        cell.ForeColor = Theme.Text;
        cell.SelectionBackColor = Theme.Selection;
        cell.SelectionForeColor = Theme.Text;
        cell.Padding = new Padding(8, 0, 8, 0);
        cell.WrapMode = DataGridViewTriState.False;

        grid.AlternatingRowsDefaultCellStyle.BackColor = Theme.Background;
        grid.AlternatingRowsDefaultCellStyle.SelectionBackColor = Theme.Selection;
        cell.Padding = new Padding(10, 0, 10, 0);
        header.Padding = new Padding(10, 0, 10, 0);

    }

    /// <summary>Task Manager-style heat: busier cells get a warmer background.</summary>
    private static void ApplyHeat(DataGridViewCellFormattingEventArgs e, double intensity)
    {
        if (intensity <= 0.02)
        {
            return;
        }

        e.CellStyle.BackColor = Theme.Blend(e.CellStyle.BackColor, Theme.Heat, 0.08 + (0.32 * Math.Clamp(intensity, 0, 1)));
        e.CellStyle.ForeColor = Theme.Text;
    }

    private static void RoundCorners(Control control, int radius)
    {
        if (control.Width <= 0 || control.Height <= 0)
        {
            return;
        }

        using var path = new GraphicsPath();
        var diameter = radius * 2;
        var bounds = new Rectangle(0, 0, control.Width, control.Height);
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        control.Region?.Dispose();
        control.Region = new Region(path);
    }

    /// <summary>
    /// Gives every scrollable control the Windows dark scrollbar theme. Stock scrollbars are bright
    /// white and clash with the rest of the UI. Controls created later are handled as they appear.
    /// </summary>
    private void ApplyDarkScrollbars(Control root)
    {
        ApplyDarkScrollbarTheme(root);
        foreach (Control child in root.Controls)
        {
            ApplyDarkScrollbars(child);
        }

        root.ControlAdded -= OnControlAddedForDarkScrollbars;
        root.ControlAdded += OnControlAddedForDarkScrollbars;
    }

    private void OnControlAddedForDarkScrollbars(object? sender, ControlEventArgs e)
    {
        if (e.Control is not null)
        {
            ApplyDarkScrollbars(e.Control);
        }
    }

    private static void ApplyDarkScrollbarTheme(Control control)
    {
        if (control is not (DataGridView or ScrollBar or TextBoxBase or ScrollableControl))
        {
            return;
        }

        if (control.IsHandleCreated)
        {
            _ = SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
        }

        control.HandleCreated -= OnHandleCreatedForDarkScrollbars;
        control.HandleCreated += OnHandleCreatedForDarkScrollbars;
    }

    private static void OnHandleCreatedForDarkScrollbars(object? sender, EventArgs e)
    {
        if (sender is Control control)
        {
            _ = SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
        }
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);

    private void ApplyTitleBarColors()
    {
        const int dwmwaCaptionColor = 35;
        const int dwmwaTextColor = 36;
        try
        {
            var caption = ColorTranslator.ToWin32(Theme.Window);
            var text = ColorTranslator.ToWin32(Theme.Text);
            _ = DwmSetWindowAttribute(Handle, dwmwaCaptionColor, ref caption, sizeof(int));
            _ = DwmSetWindowAttribute(Handle, dwmwaTextColor, ref text, sizeof(int));
        }
        catch
        {
        }
    }
}
