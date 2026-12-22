using System.Collections.Concurrent;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TaskManager;

/// <summary>Segoe Fluent Icons (Windows 11) / Segoe MDL2 Assets (Windows 10) glyphs.</summary>
internal static class Glyphs
{
    public const string Apps = "\uE71D";
    public const string History = "\uE81C";
    public const string Power = "\uE7E8";
    public const string Calendar = "\uE787";
    public const string Manage = "\uE912";
    public const string Network = "\uE968";
    public const string Shield = "\uEA18";
    public const string Refresh = "\uE72C";
    public const string More = "\uE712";
    public const string Pulse = "\uE9D9";
    public const string ChevronRight = "\uE76C";
    public const string ChevronDown = "\uE70D";
    public const string ChevronUp = "\uE70E";
    public const string App = "\uECAA";
    public const string Close = "\uE8BB";
    public const string Details = "\uE8A0";

    public static readonly string FontFamily = Theme.PickFont("Segoe Fluent Icons", "Segoe MDL2 Assets");

    public static Font Font(float size) => new(FontFamily, size, GraphicsUnit.Point);
}

internal static class Drawing
{
    public static int Scale(Control control, int value) => (int)Math.Round(value * control.DeviceDpi / 96f);

    public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
        {
            path.AddRectangle(bounds);
            return path;
        }

        var diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRounded(Graphics graphics, Rectangle bounds, int radius, Color color)
    {
        using var path = RoundedRect(bounds, radius);
        using var brush = new SolidBrush(color);
        var previous = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.FillPath(brush, path);
        graphics.SmoothingMode = previous;
    }

    public static void DrawRounded(Graphics graphics, Rectangle bounds, int radius, Color color)
    {
        using var path = RoundedRect(bounds, radius);
        using var pen = new Pen(color);
        var previous = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.DrawPath(pen, path);
        graphics.SmoothingMode = previous;
    }

    public static void DrawGlyph(Graphics graphics, string glyph, Font font, Rectangle bounds, Color color)
    {
        TextRenderer.DrawText(graphics, glyph, font, bounds, color,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }

    public static void DrawText(Graphics graphics, string text, Font font, Rectangle bounds, Color color, TextFormatFlags extra = TextFormatFlags.Left)
    {
        TextRenderer.DrawText(graphics, text, font, bounds, color,
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | extra);
    }
}

/// <summary>Windows 11-style navigation pane: app mark, page list, and footer actions.</summary>
internal sealed class NavRail : Control
{
    internal sealed record NavItem(string Key, string Glyph, string Text, bool IsFooter = false);

    private readonly List<NavItem> items = [];
    private readonly ToolTip toolTip = new();
    private readonly Font glyphFont = Glyphs.Font(12F);
    private readonly Font labelFont = Theme.Ui(9.75F);
    private readonly Font titleFont = Theme.UiSemibold(11F);
    private readonly Font subtitleFont = Theme.Ui(8.5F);
    private readonly Font markFont = Glyphs.Font(11F);
    private NavItem? hoverItem;
    private string? selectedKey;
    private bool compact;
    private string subtitle = string.Empty;

    public NavRail()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Window;
    }

    public event Action<NavItem>? ItemClicked;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Title { get; set; } = "TaskManager";

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string Subtitle
    {
        get => subtitle;
        set
        {
            subtitle = value;
            Invalidate();
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string? SelectedKey
    {
        get => selectedKey;
        set
        {
            if (selectedKey != value)
            {
                selectedKey = value;
                Invalidate();
            }
        }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Compact
    {
        get => compact;
        set
        {
            if (compact != value)
            {
                compact = value;
                Width = ExpandedOrCompactWidth;
                Invalidate();
            }
        }
    }

    public int ExpandedOrCompactWidth => S(compact ? 64 : 232);

    public void AddItem(NavItem item)
    {
        items.Add(item);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        // App mark: rounded accent tile with a pulse glyph.
        var mark = new Rectangle(S(18), S(20), S(30), S(30));
        using (var gradient = new LinearGradientBrush(mark, Theme.Accent, Theme.AccentAlt, LinearGradientMode.ForwardDiagonal))
        using (var path = Drawing.RoundedRect(mark, S(9)))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillPath(gradient, path);
            g.SmoothingMode = SmoothingMode.Default;
        }

        Drawing.DrawGlyph(g, Glyphs.Pulse, markFont, mark, Color.White);
        if (!compact)
        {
            Drawing.DrawText(g, Title, titleFont, new Rectangle(S(60), S(17), Width - S(68), S(20)), Theme.Text);
            Drawing.DrawText(g, Subtitle, subtitleFont, new Rectangle(S(60), S(36), Width - S(68), S(16)), Theme.TextMuted);
        }

        foreach (var item in items)
        {
            PaintItem(g, item, GetItemBounds(item));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = HitTest(e.Location);
        if (hit != hoverItem)
        {
            hoverItem = hit;
            Cursor = hit is null ? Cursors.Default : Cursors.Hand;
            toolTip.SetToolTip(this, compact && hit is not null ? hit.Text : string.Empty);
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hoverItem = null;
        Cursor = Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        if (e.Button == MouseButtons.Left && HitTest(e.Location) is NavItem item)
        {
            ItemClicked?.Invoke(item);
        }
    }

    /// <summary>Exposes each item as a button to screen readers and UI Automation.</summary>
    protected override AccessibleObject CreateAccessibilityInstance() => new RailAccessible(this);

    private sealed class RailAccessible(NavRail rail) : ControlAccessibleObject(rail)
    {
        public override AccessibleRole Role => AccessibleRole.List;
        public override string? Name => "Navigation";
        public override int GetChildCount() => rail.items.Count;
        public override AccessibleObject? GetChild(int index) =>
            index >= 0 && index < rail.items.Count ? new ItemAccessible(rail, this, rail.items[index]) : null;
    }

    private sealed class ItemAccessible(NavRail rail, AccessibleObject parent, NavItem item) : AccessibleObject
    {
        public override string? Name => item.Text.Replace("   (F5)", string.Empty);
        public override AccessibleRole Role => AccessibleRole.PushButton;
        public override AccessibleObject? Parent => parent;
        public override string? DefaultAction => "Press";
        public override Rectangle Bounds => rail.RectangleToScreen(rail.GetItemBounds(item));
        public override AccessibleStates State =>
            AccessibleStates.Focusable | (rail.SelectedKey == item.Key ? AccessibleStates.Selected : AccessibleStates.None);
        public override void DoDefaultAction() => rail.ItemClicked?.Invoke(item);
    }

    public Rectangle GetItemBounds(NavItem item)
    {
        var height = S(40);
        var gap = S(4);
        var x = S(10);
        var width = Width - S(20);
        if (!item.IsFooter)
        {
            var index = items.Where(candidate => !candidate.IsFooter).ToList().IndexOf(item);
            return new Rectangle(x, S(76) + (index * (height + gap)), width, height);
        }

        var footer = items.Where(candidate => candidate.IsFooter).ToList();
        var fromBottom = footer.Count - footer.IndexOf(item);
        return new Rectangle(x, Height - S(14) - (fromBottom * (height + gap)) + gap, width, height);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            toolTip.Dispose();
            glyphFont.Dispose();
            labelFont.Dispose();
            titleFont.Dispose();
            subtitleFont.Dispose();
            markFont.Dispose();
        }

        base.Dispose(disposing);
    }

    private void PaintItem(Graphics g, NavItem item, Rectangle bounds)
    {
        var isSelected = item.Key == selectedKey;
        var isHover = item == hoverItem;
        if (isSelected)
        {
            Drawing.FillRounded(g, bounds, S(7), Theme.NavSelected);
            Drawing.FillRounded(g, new Rectangle(bounds.X, bounds.Y + ((bounds.Height - S(18)) / 2), S(3), S(18)), S(2), Theme.Accent);
        }
        else if (isHover)
        {
            Drawing.FillRounded(g, bounds, S(7), Theme.NavHover);
        }

        var glyphBounds = new Rectangle(bounds.X + (compact ? (bounds.Width - S(20)) / 2 : S(14)), bounds.Y, S(20), bounds.Height);
        Drawing.DrawGlyph(g, item.Glyph, glyphFont, glyphBounds, isSelected ? Theme.Accent : isHover ? Theme.Text : Theme.TextMuted);
        if (!compact)
        {
            var textBounds = new Rectangle(bounds.X + S(46), bounds.Y, bounds.Width - S(52), bounds.Height);
            Drawing.DrawText(g, item.Text, labelFont, textBounds, isSelected || isHover ? Theme.Text : Theme.TextSoft);
        }
    }

    private NavItem? HitTest(Point point) => items.FirstOrDefault(item => GetItemBounds(item).Contains(point));

    private int S(int value) => Drawing.Scale(this, value);
}

/// <summary>Row of live "at a glance" cards (value, detail and a sparkline), like Windows Task Manager's performance page.</summary>
internal sealed class PerformanceStrip : Control
{
    internal sealed class Card(string key, string title, Color color, double fixedMax)
    {
        private const int HistoryLength = 60;
        private readonly Queue<double> history = new();

        public string Key { get; } = key;
        public string Title { get; } = title;
        public Color Color { get; } = color;
        public double FixedMax { get; } = fixedMax;
        public string Value { get; set; } = "\u2014";
        public string Detail { get; set; } = string.Empty;
        public IReadOnlyCollection<double> History => history;

        public void Push(double value)
        {
            history.Enqueue(Math.Max(0, value));
            while (history.Count > HistoryLength)
            {
                history.Dequeue();
            }
        }
    }

    private readonly List<Card> cards = [];
    private readonly Font titleFont = Theme.UiSemibold(8.75F);
    private readonly Font valueFont = new(Theme.UiDisplayFontFamily, 15F, FontStyle.Bold);
    private readonly Font detailFont = Theme.Ui(8.5F);
    private int hoverIndex = -1;

    public PerformanceStrip()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Background;
    }

    public event Action<string>? CardClicked;

    public Card AddCard(string key, string title, Color color, double fixedMax = 0)
    {
        var card = new Card(key, title, color, fixedMax);
        cards.Add(card);
        return card;
    }

    public Card this[string key] => cards.First(card => card.Key == key);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        for (var index = 0; index < cards.Count; index++)
        {
            PaintCard(g, cards[index], GetCardBounds(index), index == hoverIndex);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = HitTest(e.Location);
        if (hit != hoverIndex)
        {
            hoverIndex = hit;
            Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hoverIndex = -1;
        Invalidate();
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        var hit = HitTest(e.Location);
        if (e.Button == MouseButtons.Left && hit >= 0)
        {
            CardClicked?.Invoke(cards[hit].Key);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            titleFont.Dispose();
            valueFont.Dispose();
            detailFont.Dispose();
        }

        base.Dispose(disposing);
    }

    private Rectangle GetCardBounds(int index)
    {
        var gap = Drawing.Scale(this, 12);
        var width = (Width - (gap * (cards.Count - 1))) / Math.Max(1, cards.Count);
        return new Rectangle(index * (width + gap), 0, width, Height - 1);
    }

    private int HitTest(Point point)
    {
        for (var index = 0; index < cards.Count; index++)
        {
            if (GetCardBounds(index).Contains(point))
            {
                return index;
            }
        }

        return -1;
    }

    private void PaintCard(Graphics g, Card card, Rectangle bounds, bool isHover)
    {
        int S(int value) => Drawing.Scale(this, value);

        Drawing.FillRounded(g, bounds, S(10), isHover ? Theme.SurfaceRaised : Theme.Surface);
        Drawing.DrawRounded(g, bounds, S(10), isHover ? Theme.Blend(Theme.Border, card.Color, 0.45) : Theme.Border);

        var textLeft = bounds.X + S(14);
        var textWidth = (int)(bounds.Width * 0.5);
        Drawing.FillRounded(g, new Rectangle(textLeft, bounds.Y + S(15), S(3), S(11)), S(1), card.Color);
        Drawing.DrawText(g, card.Title.ToUpperInvariant(), titleFont, new Rectangle(textLeft + S(9), bounds.Y + S(10), textWidth, S(20)), Theme.TextMuted);
        Drawing.DrawText(g, card.Value, valueFont, new Rectangle(textLeft, bounds.Y + S(30), textWidth + S(30), S(30)), Theme.Text);
        Drawing.DrawText(g, card.Detail, detailFont, new Rectangle(textLeft, bounds.Y + S(62), bounds.Width - S(28), S(18)), Theme.TextMuted);

        // Sparkline in the right half.
        var chart = new Rectangle(bounds.X + (int)(bounds.Width * 0.5), bounds.Y + S(14), (int)(bounds.Width * 0.5) - S(14), bounds.Height - S(40));
        var points = card.History.ToArray();
        if (points.Length < 2 || chart.Width < S(20) || chart.Height < S(10))
        {
            return;
        }

        var max = card.FixedMax > 0 ? card.FixedMax : Math.Max(points.Max() * 1.15, 1);
        var step = chart.Width / (float)(59);
        var start = chart.Right - (step * (points.Length - 1));
        var line = new PointF[points.Length];
        for (var index = 0; index < points.Length; index++)
        {
            var y = chart.Bottom - (float)(Math.Clamp(points[index] / max, 0, 1) * chart.Height);
            line[index] = new PointF(start + (index * step), y);
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var area = new GraphicsPath())
        {
            area.AddLine(line[0].X, chart.Bottom, line[0].X, line[0].Y);
            area.AddLines(line);
            area.AddLine(line[^1].X, line[^1].Y, line[^1].X, chart.Bottom);
            area.CloseFigure();
            using var fill = new LinearGradientBrush(chart, Color.FromArgb(90, card.Color), Color.FromArgb(0, card.Color), LinearGradientMode.Vertical);
            g.FillPath(fill, area);
        }

        using (var pen = new Pen(card.Color, Math.Max(1.5f, S(2) * 0.8f)) { LineJoin = LineJoin.Round })
        {
            g.DrawLines(pen, line);
        }

        g.SmoothingMode = SmoothingMode.Default;
    }
}

/// <summary>What the custom name cell paints: tree chevron, file icon and label.</summary>
internal readonly record struct NameCell(string Text, int Depth = 0, bool HasChildren = false, bool IsExpanded = false, string? IconPath = null, bool ShowTree = false, string? IconCommand = null);

/// <summary>
/// Modern list styling for DataGridView: tall rows without grid lines, a hover highlight, a rounded
/// accent selection, custom headers with chevron sort marks, usage values as rounded "heat" chips,
/// and an optional name column with tree chevrons and file icons.
/// </summary>
internal static class ModernGrid
{
    internal delegate bool NameCellProvider(int rowIndex, out NameCell cell);

    private sealed class GridState
    {
        public int HoverRow = -1;
        public string? NameColumn;
        public NameCellProvider? Provider;
        public readonly Dictionary<string, Func<string, Color>> BadgeColumns = new(StringComparer.Ordinal);
        public Font? GlyphFont;
        public Font? SortGlyphFont;
    }

    private static readonly ConditionalWeakTable<DataGridView, GridState> States = new();

    public static void Attach(DataGridView grid)
    {
        if (States.TryGetValue(grid, out _))
        {
            return;
        }

        States.Add(grid, new GridState { GlyphFont = Glyphs.Font(7.5F), SortGlyphFont = Glyphs.Font(6.5F) });
        typeof(DataGridView).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.SetValue(grid, true);

        grid.CellBorderStyle = DataGridViewCellBorderStyle.None;
        grid.RowTemplate.Height = Drawing.Scale(grid, 34);
        grid.ColumnHeadersHeight = Drawing.Scale(grid, 40);
        grid.RowPrePaint += OnRowPrePaint;
        grid.CellPainting += OnCellPainting;
        grid.CellMouseEnter += (_, e) => SetHoverRow(grid, e.RowIndex);
        grid.MouseLeave += (_, _) => SetHoverRow(grid, -1);
    }

    public static void SetNameColumn(DataGridView grid, string columnName, NameCellProvider provider)
    {
        Attach(grid);
        if (States.TryGetValue(grid, out var state))
        {
            state.NameColumn = columnName;
            state.Provider = provider;
        }
    }

    /// <summary>Draws a column's values as small tinted pills, e.g. Running / Stopped.</summary>
    public static void SetBadgeColumn(DataGridView grid, string columnName, Func<string, Color> colorOf)
    {
        Attach(grid);
        if (States.TryGetValue(grid, out var state))
        {
            state.BadgeColumns[columnName] = colorOf;
        }
    }

    /// <summary>Left edge of a row's tree chevron within its name cell.</summary>
    public static int ChevronLeft(DataGridView grid, int depth) => Drawing.Scale(grid, 10) + (depth * Drawing.Scale(grid, 18));

    public static bool IsChevronHit(DataGridView grid, int depth, int cellX)
    {
        var left = ChevronLeft(grid, depth);
        return cellX >= left - Drawing.Scale(grid, 4) && cellX <= left + Drawing.Scale(grid, 22);
    }

    private static void SetHoverRow(DataGridView grid, int rowIndex)
    {
        if (!States.TryGetValue(grid, out var state) || state.HoverRow == rowIndex)
        {
            return;
        }

        var previous = state.HoverRow;
        state.HoverRow = rowIndex;
        if (previous >= 0 && previous < grid.RowCount)
        {
            grid.InvalidateRow(previous);
        }

        if (rowIndex >= 0 && rowIndex < grid.RowCount)
        {
            grid.InvalidateRow(rowIndex);
        }
    }

    private static void OnRowPrePaint(object? sender, DataGridViewRowPrePaintEventArgs e)
    {
        if (sender is not DataGridView grid || !States.TryGetValue(grid, out var state))
        {
            return;
        }

        var g = e.Graphics;
        var width = grid.DisplayRectangle.Width;
        var row = new Rectangle(0, e.RowBounds.Y, width, e.RowBounds.Height);
        using (var background = new SolidBrush(grid.BackgroundColor))
        {
            g.FillRectangle(background, row);
        }

        var isSelected = (e.State & DataGridViewElementStates.Selected) != 0;
        var isHover = e.RowIndex == state.HoverRow;
        if (isSelected || isHover)
        {
            var inset = Drawing.Scale(grid, 4);
            var highlight = new Rectangle(inset, row.Y + Drawing.Scale(grid, 2), Math.Max(0, width - (inset * 2)), row.Height - Drawing.Scale(grid, 4));
            Drawing.FillRounded(g, highlight, Drawing.Scale(grid, 6), isSelected ? (grid.Focused ? Theme.Selection : Theme.SelectionInactive) : Theme.SurfaceHover);
            if (isSelected)
            {
                var barHeight = Drawing.Scale(grid, 16);
                Drawing.FillRounded(g, new Rectangle(highlight.X, highlight.Y + ((highlight.Height - barHeight) / 2), Drawing.Scale(grid, 3), barHeight), Drawing.Scale(grid, 2), Theme.Accent);
            }
        }

        e.PaintParts &= ~(DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground | DataGridViewPaintParts.Focus);
    }

    private static void OnCellPainting(object? sender, DataGridViewCellPaintingEventArgs e)
    {
        if (sender is not DataGridView grid || !States.TryGetValue(grid, out var state) || e.ColumnIndex < 0 || e.Graphics is null)
        {
            return;
        }

        if (e.RowIndex < 0)
        {
            PaintHeader(grid, state, e);
            return;
        }

        var column = grid.Columns[e.ColumnIndex];
        if (state.NameColumn == column.Name && state.Provider is not null && state.Provider(e.RowIndex, out var nameCell))
        {
            PaintNameCell(grid, state, e, nameCell);
            return;
        }

        if (state.BadgeColumns.TryGetValue(column.Name, out var colorOf) && e.FormattedValue is string badgeText && badgeText.Length > 0)
        {
            PaintBadge(grid, e, badgeText, colorOf(badgeText));
            return;
        }

        // Usage "heat": a rounded chip behind the value instead of a flat cell fill.
        var cellStyle = e.CellStyle;
        if (cellStyle is not null && cellStyle.BackColor.ToArgb() != grid.DefaultCellStyle.BackColor.ToArgb() && cellStyle.BackColor.A > 0)
        {
            var chip = Rectangle.Inflate(e.CellBounds, -Drawing.Scale(grid, 4), -Drawing.Scale(grid, 6));
            Drawing.FillRounded(e.Graphics, chip, Drawing.Scale(grid, 6), cellStyle.BackColor);
            e.Paint(e.ClipBounds, DataGridViewPaintParts.ContentForeground);
            e.Handled = true;
        }
    }

    private static void PaintBadge(DataGridView grid, DataGridViewCellPaintingEventArgs e, string text, Color color)
    {
        var g = e.Graphics!;
        var font = e.CellStyle?.Font ?? grid.Font;
        using var badgeFont = new Font(font.FontFamily, font.Size * 0.9f, FontStyle.Bold);
        var textSize = TextRenderer.MeasureText(g, text, badgeFont, Size.Empty, TextFormatFlags.NoPadding);
        var height = Drawing.Scale(grid, 22);
        var dot = Drawing.Scale(grid, 6);
        var width = Math.Min(e.CellBounds.Width - Drawing.Scale(grid, 12), textSize.Width + dot + Drawing.Scale(grid, 22));
        var pill = new Rectangle(e.CellBounds.X + Drawing.Scale(grid, 8), e.CellBounds.Y + ((e.CellBounds.Height - height) / 2), Math.Max(0, width), height);
        Drawing.FillRounded(g, pill, height / 2, Color.FromArgb(38, color));
        Drawing.FillRounded(g, new Rectangle(pill.X + Drawing.Scale(grid, 9), pill.Y + ((height - dot) / 2), dot, dot), dot / 2, color);
        Drawing.DrawText(g, text, badgeFont, new Rectangle(pill.X + Drawing.Scale(grid, 9) + dot + Drawing.Scale(grid, 6), pill.Y, Math.Max(0, pill.Right - pill.X - dot - Drawing.Scale(grid, 18)), height), color);
        e.Handled = true;
    }

    private static void PaintHeader(DataGridView grid, GridState state, DataGridViewCellPaintingEventArgs e)
    {
        var g = e.Graphics!;
        var bounds = e.CellBounds;
        using (var background = new SolidBrush(grid.ColumnHeadersDefaultCellStyle.BackColor))
        {
            g.FillRectangle(background, bounds);
        }

        using (var pen = new Pen(Theme.Border))
        {
            g.DrawLine(pen, bounds.Left, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);
        }

        var column = grid.Columns[e.ColumnIndex];
        var sort = column.HeaderCell.SortGlyphDirection;
        var font = grid.ColumnHeadersDefaultCellStyle.Font ?? grid.Font;
        var color = sort != SortOrder.None ? Theme.Text : Theme.TextMuted;
        var alignRight = column.HeaderCell.Style.Alignment is DataGridViewContentAlignment.MiddleRight
            || (column.HeaderCell.Style.Alignment == DataGridViewContentAlignment.NotSet && column.DefaultCellStyle.Alignment == DataGridViewContentAlignment.MiddleRight);
        var padding = Drawing.Scale(grid, 10);
        var glyphWidth = sort != SortOrder.None ? Drawing.Scale(grid, 14) : 0;
        var textBounds = new Rectangle(bounds.X + padding, bounds.Y, Math.Max(0, bounds.Width - (padding * 2) - glyphWidth), bounds.Height);
        if (alignRight)
        {
            textBounds.X += glyphWidth;
        }

        Drawing.DrawText(g, column.HeaderText, font, textBounds, color, alignRight ? TextFormatFlags.Right : TextFormatFlags.Left);
        if (sort != SortOrder.None && state.SortGlyphFont is not null)
        {
            var textWidth = Math.Min(textBounds.Width, TextRenderer.MeasureText(g, column.HeaderText, font, Size.Empty, TextFormatFlags.NoPadding).Width);
            var glyphX = alignRight ? textBounds.Right - textWidth - glyphWidth : textBounds.X + textWidth + Drawing.Scale(grid, 4);
            Drawing.DrawGlyph(g, sort == SortOrder.Ascending ? Glyphs.ChevronUp : Glyphs.ChevronDown, state.SortGlyphFont,
                new Rectangle(glyphX, bounds.Y, glyphWidth, bounds.Height), Theme.Accent);
        }

        e.Handled = true;
    }

    private static void PaintNameCell(DataGridView grid, GridState state, DataGridViewCellPaintingEventArgs e, NameCell cell)
    {
        var g = e.Graphics!;
        var bounds = e.CellBounds;
        var previousClip = g.Clip;
        g.SetClip(bounds);
        try
        {
            var x = bounds.X + ChevronLeft(grid, cell.ShowTree ? cell.Depth : 0);
            if (cell.ShowTree)
            {
                if (cell.HasChildren && state.GlyphFont is not null)
                {
                    Drawing.DrawGlyph(g, cell.IsExpanded ? Glyphs.ChevronDown : Glyphs.ChevronRight, state.GlyphFont,
                        new Rectangle(x, bounds.Y, Drawing.Scale(grid, 16), bounds.Height), Theme.TextMuted);
                }

                x += Drawing.Scale(grid, 20);
            }

            var iconSize = Drawing.Scale(grid, 16);
            var iconBounds = new Rectangle(x, bounds.Y + ((bounds.Height - iconSize) / 2), iconSize, iconSize);
            var icon = cell.IconCommand is not null
                ? FileIconCache.GetForCommand(cell.IconCommand, grid, iconSize)
                : FileIconCache.Get(cell.IconPath, grid, iconSize);
            if (icon is not null)
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(icon, iconBounds);
            }
            else if (state.GlyphFont is not null)
            {
                Drawing.FillRounded(g, iconBounds, Drawing.Scale(grid, 4), Theme.SurfaceRaised);
                using var appFont = Glyphs.Font(7F);
                Drawing.DrawGlyph(g, Glyphs.App, appFont, iconBounds, Theme.TextMuted);
            }

            x += iconSize + Drawing.Scale(grid, 10);
            var color = e.CellStyle?.ForeColor ?? Theme.Text;
            var font = e.CellStyle?.Font ?? grid.Font;
            Drawing.DrawText(g, cell.Text, font, new Rectangle(x, bounds.Y, Math.Max(0, bounds.Right - x - Drawing.Scale(grid, 6)), bounds.Height), color);
        }
        finally
        {
            g.Clip = previousClip;
        }

        e.Handled = true;
    }
}

/// <summary>Small file icons for grid rows, extracted off the UI thread and cached per path.</summary>
internal static class FileIconCache
{
    private static readonly ConcurrentDictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConditionalWeakTable<Control, StrongBox<int>> InvalidateScheduled = new();
    private static readonly SemaphoreSlim Throttle = new(4);

    public static Bitmap? Get(string? path, Control owner, int size)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path))
        {
            return null;
        }

        return GetOrLoad($"{size}|{path}", owner, () => path, size);
    }

    /// <summary>Icon for whatever file a startup/task command runs.</summary>
    public static Bitmap? GetForCommand(string? command, Control owner, int size)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return null;
        }

        return GetOrLoad($"{size}|cmd|{command}", owner, () => CommandLineParser.ResolveExecutable(command), size);
    }

    private static Bitmap? GetOrLoad(string key, Control owner, Func<string?> resolvePath, int size)
    {
        if (Cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (Pending.TryAdd(key, 0))
        {
            _ = Task.Run(async () =>
            {
                await Throttle.WaitAsync();
                try
                {
                    Cache[key] = Load(resolvePath(), size);
                }
                catch
                {
                    Cache[key] = null;
                }
                finally
                {
                    Throttle.Release();
                    Pending.TryRemove(key, out _);
                }

                ScheduleInvalidate(owner);
            });
        }

        return null;
    }

    private static Bitmap? Load(string? path, int size)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        using var icon = Icon.ExtractAssociatedIcon(path);
        if (icon is null)
        {
            return null;
        }

        using var source = icon.ToBitmap();
        var bitmap = new Bitmap(size, size);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.DrawImage(source, new Rectangle(0, 0, size, size));
        return bitmap;
    }

    /// <summary>Many icons finish at once; repaint the grid once per burst rather than per icon.</summary>
    private static void ScheduleInvalidate(Control owner)
    {
        var flag = InvalidateScheduled.GetValue(owner, _ => new StrongBox<int>(0));
        if (Interlocked.Exchange(ref flag.Value, 1) == 1)
        {
            return;
        }

        try
        {
            if (owner.IsHandleCreated && !owner.IsDisposed)
            {
                owner.BeginInvoke(() =>
                {
                    Interlocked.Exchange(ref flag.Value, 0);
                    owner.Invalidate();
                });
                return;
            }
        }
        catch
        {
        }

        Interlocked.Exchange(ref flag.Value, 0);
    }
}

/// <summary>Machine-wide CPU and memory, read the same way Task Manager does.</summary>
internal sealed class SystemPerformanceSampler
{
    private long lastIdle;
    private long lastKernel;
    private long lastUser;
    private bool hasSample;

    public double ReadCpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return 0;
        }

        var result = 0d;
        if (hasSample)
        {
            var idleDelta = idle - lastIdle;
            var totalDelta = (kernel - lastKernel) + (user - lastUser); // kernel time includes idle time
            if (totalDelta > 0)
            {
                result = Math.Clamp((totalDelta - idleDelta) * 100d / totalDelta, 0, 100);
            }
        }

        (lastIdle, lastKernel, lastUser, hasSample) = (idle, kernel, user, true);
        return result;
    }

    public (double UsedGb, double TotalGb, double Percent) ReadMemory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status) || status.TotalPhys == 0)
        {
            return (0, 0, 0);
        }

        const double gb = 1024d * 1024 * 1024;
        var used = status.TotalPhys - status.AvailPhys;
        return (used / gb, status.TotalPhys / gb, used * 100d / status.TotalPhys);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
