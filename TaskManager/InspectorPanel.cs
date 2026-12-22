namespace TaskManager;

/// <summary>
/// Right-hand details pane shared by the Processes, Process History, Startup and Task Scheduler tabs:
/// a header, an overview field list, the full command line in a selectable box, and the backing
/// binary's file and signature details.
/// </summary>
internal sealed class InspectorPanel : Panel
{
    private const string LoadingText = "Loading...";

    private readonly Label titleLabel;
    private readonly Label subtitleLabel;
    private readonly FieldTable overviewTable;
    private readonly Panel commandLineSection;
    private readonly TextBox commandLineTextBox;
    private readonly Button copyCommandLineButton;
    private readonly FieldTable fileTable;
    private readonly Button openLocationButton;
    private readonly Label emptyLabel;
    private readonly TableLayoutPanel content;
    private readonly ToolTip toolTip = new();
    private readonly Button closeButton;

    /// <summary>The user clicked the close button; the host hides the panel.</summary>
    public event EventHandler? CloseRequested;
    private string? currentFilePath;
    private object? fileRequestToken;

    public InspectorPanel(string emptyMessage)
    {
        BackColor = Theme.Surface;
        Padding = new Padding(22, 20, 12, 16);
        AutoScroll = true;

        content = new TableLayoutPanel
        {
            ColumnCount = 1,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Surface,
            Margin = new Padding(0),
            Padding = new Padding(0, 0, 8, 0)
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        titleLabel = new Label
        {
            AutoSize = true,
            Font = new Font(Theme.UiDisplayFontFamily, 14F, FontStyle.Bold),
            ForeColor = Theme.Text,
            Margin = new Padding(0, 0, 0, 2),
            UseMnemonic = false
        };

        subtitleLabel = new Label
        {
            AutoSize = true,
            Font = Theme.Ui(9F),
            ForeColor = Theme.TextMuted,
            Margin = new Padding(0, 0, 0, 12),
            UseMnemonic = false
        };

        overviewTable = new FieldTable();

        commandLineTextBox = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            WordWrap = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.SurfaceRaised,
            ForeColor = Theme.Text,
            Font = Theme.Mono(9F),
            Dock = DockStyle.Fill
        };

        copyCommandLineButton = CreateLinkButton("Copy");
        copyCommandLineButton.Click += (_, _) => CopyToClipboard(commandLineTextBox.Text, copyCommandLineButton);

        var commandLineBoxHost = new Panel
        {
            BackColor = Theme.SurfaceRaised,
            Padding = new Padding(12, 10, 4, 10),
            Dock = DockStyle.Top,
            Height = 128
        };
        commandLineBoxHost.Resize += (_, _) =>
        {
            if (commandLineBoxHost.Width > 0 && commandLineBoxHost.Height > 0)
            {
                using var path = Drawing.RoundedRect(new Rectangle(0, 0, commandLineBoxHost.Width, commandLineBoxHost.Height), 8);
                commandLineBoxHost.Region?.Dispose();
                commandLineBoxHost.Region = new Region(path);
            }
        };
        commandLineBoxHost.Controls.Add(commandLineTextBox);

        commandLineSection = new Panel
        {
            Height = 128 + 30,
            Margin = new Padding(0, 6, 0, 14),
            BackColor = Theme.Surface
        };
        commandLineSection.Controls.Add(commandLineBoxHost);
        commandLineSection.Controls.Add(CreateSectionHeader("COMMAND LINE", copyCommandLineButton));

        openLocationButton = CreateLinkButton("Open location");
        openLocationButton.Click += (_, _) => OpenFileLocation();
        fileTable = new FieldTable();

        emptyLabel = new Label
        {
            AutoSize = true,
            Font = Theme.Ui(9.5F),
            ForeColor = Theme.TextMuted,
            Text = emptyMessage,
            Margin = new Padding(0, 4, 0, 0)
        };

        Control[] rowsInOrder =
        [
            titleLabel,
            subtitleLabel,
            emptyLabel,
            overviewTable,
            commandLineSection,
            CreateSectionHeader("FILE & SIGNATURE", openLocationButton, dock: false),
            fileTable
        ];
        content.RowCount = rowsInOrder.Length;
        for (var row = 0; row < rowsInOrder.Length; row++)
        {
            // Explicit cells: auto-placement reorders rows when some of them are hidden.
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            content.Controls.Add(rowsInOrder[row], 0, row);
        }
        Controls.Add(content);

        closeButton = new Button
        {
            Text = Glyphs.Close,
            Font = Glyphs.Font(8F),
            FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Surface,
            ForeColor = Theme.TextMuted,
            Size = new Size(30, 30),
            Cursor = Cursors.Hand,
            TabStop = false,
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        closeButton.FlatAppearance.BorderSize = 0;
        closeButton.FlatAppearance.MouseOverBackColor = Theme.SurfaceRaised;
        closeButton.FlatAppearance.MouseDownBackColor = Theme.SurfaceHover;
        closeButton.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);
        toolTip.SetToolTip(closeButton, "Hide details");
        Controls.Add(closeButton);
        closeButton.BringToFront();

        Resize += (_, _) =>
        {
            UpdateWidths();
            closeButton.Location = new Point(ClientSize.Width - closeButton.Width - 10, 12);
        };
        ShowEmpty();
    }

    public void ShowEmpty()
    {
        SetSectionsVisible(false);
        titleLabel.Text = "Nothing selected";
        subtitleLabel.Text = string.Empty;
        currentFilePath = null;
        fileRequestToken = null;
    }

    public void SetHeader(string title, string subtitle)
    {
        SetSectionsVisible(true);
        titleLabel.Text = title;
        subtitleLabel.Text = subtitle;
    }

    public void SetOverview(params (string Label, string Value)[] fields) => overviewTable.SetFields(fields);

    public void SetCommandLine(string? commandLine)
    {
        var text = string.IsNullOrWhiteSpace(commandLine) ? "Unavailable" : commandLine;
        if (commandLineTextBox.Text != text)
        {
            commandLineTextBox.Text = text;
        }

        copyCommandLineButton.Enabled = text != LoadingText && !text.StartsWith("Unavailable", StringComparison.Ordinal);
    }

    /// <summary>
    /// Starts showing file details for <paramref name="path"/>. Returns a token; pass it back to
    /// <see cref="SetFile"/> so a slow load for an earlier selection can't overwrite a newer one.
    /// </summary>
    public object BeginFile(string? path)
    {
        currentFilePath = path;
        openLocationButton.Enabled = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        fileTable.SetFields(("Path", string.IsNullOrWhiteSpace(path) ? "Unavailable" : path), ("Signature", LoadingText));
        fileRequestToken = new object();
        return fileRequestToken;
    }

    public void SetFile(object token, BinarySecurityDetails details)
    {
        if (!ReferenceEquals(token, fileRequestToken))
        {
            return;
        }

        currentFilePath = details.Path;
        openLocationButton.Enabled = !string.IsNullOrWhiteSpace(details.Path) && File.Exists(details.Path);
        fileTable.SetFields(
            ("Path", string.IsNullOrWhiteSpace(details.Path) ? "Unavailable" : details.Path),
            ("Signature", details.SignatureStatus),
            ("Signer", details.SignerSubject),
            ("Issuer", details.SignerIssuer),
            ("Description", details.FileDescription),
            ("Company", details.CompanyName),
            ("Product", details.ProductName),
            ("Version", details.FileVersion),
            ("SHA-256", details.Sha256),
            ("Size", details.FileSize),
            ("Modified", details.LastWriteUtc),
            ("Thumbprint", details.Thumbprint));
        fileTable.SetValueColor("Signature", SignatureColor(details.SignatureStatus));
        fileTable.SetValueFont("SHA-256", Theme.Mono(8.5F));
        fileTable.SetValueFont("Thumbprint", Theme.Mono(8.5F));
        fileTable.SetValueFont("Path", Theme.Mono(8.75F));
    }

    internal static Color SignatureColor(string status)
    {
        if (status.StartsWith("Valid", StringComparison.OrdinalIgnoreCase))
        {
            return Theme.Good;
        }

        if (status.StartsWith("INVALID", StringComparison.OrdinalIgnoreCase))
        {
            return Theme.Bad;
        }

        return status.StartsWith("Not signed", StringComparison.OrdinalIgnoreCase)
            ? Theme.Warn
            : Theme.TextMuted;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            toolTip.Dispose();
        }

        base.Dispose(disposing);
    }

    private void SetSectionsVisible(bool visible)
    {
        SuspendLayout();
        overviewTable.Visible = visible;
        commandLineSection.Visible = visible;
        fileTable.Visible = visible;
        foreach (Control control in content.Controls)
        {
            if (control.Tag is "file-header")
            {
                control.Visible = visible;
            }
        }

        emptyLabel.Visible = !visible;
        ResumeLayout(true);
    }

    private void UpdateWidths()
    {
        var width = Math.Max(160, ClientSize.Width - Padding.Horizontal - content.Padding.Horizontal);
        content.Width = ClientSize.Width - Padding.Horizontal;
        commandLineSection.Width = width;
        titleLabel.MaximumSize = new Size(width, 0);
        subtitleLabel.MaximumSize = new Size(width, 0);
        emptyLabel.MaximumSize = new Size(width, 0);
        overviewTable.SetAvailableWidth(width);
        fileTable.SetAvailableWidth(width);
        foreach (Control control in content.Controls)
        {
            if (control.Tag is "file-header")
            {
                control.Width = width;
            }
        }
    }

    private void OpenFileLocation()
    {
        if (string.IsNullOrWhiteSpace(currentFilePath) || !File.Exists(currentFilePath))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{currentFilePath}\"",
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private void CopyToClipboard(string text, Control feedbackTarget)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
            toolTip.Show("Copied", feedbackTarget, 0, -24, 1200);
        }
        catch
        {
        }
    }

    private static Button CreateLinkButton(string text)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Surface,
            ForeColor = Theme.Accent,
            Font = Theme.UiSemibold(8.5F),
            Cursor = Cursors.Hand,
            Dock = DockStyle.Right,
            Padding = new Padding(0),
            Margin = new Padding(0)
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Theme.SurfaceRaised;
        button.FlatAppearance.MouseDownBackColor = Theme.SurfaceHover;
        button.EnabledChanged += (_, _) => button.ForeColor = button.Enabled ? Theme.Accent : Theme.TextFaint;
        return button;
    }

    private static Panel CreateSectionHeader(string text, Control action, bool dock = true)
    {
        var header = new Panel
        {
            Height = 28,
            Dock = dock ? DockStyle.Top : DockStyle.None,
            BackColor = Theme.Surface,
            Margin = new Padding(0, 0, 0, 2),
            Tag = dock ? null : "file-header"
        };
        var label = new Label
        {
            Text = text,
            Dock = DockStyle.Fill,
            Font = Theme.UiSemibold(8F),
            ForeColor = Theme.TextMuted,
            TextAlign = ContentAlignment.MiddleLeft,
            UseMnemonic = false
        };
        header.Controls.Add(label);
        header.Controls.Add(action);
        return header;
    }
}

/// <summary>Two-column label/value list whose values wrap and can be copied with a right-click.</summary>
internal sealed class FieldTable : TableLayoutPanel
{
    private const int LabelColumnWidth = 92;
    private readonly List<(Label Key, Label Value)> rows = [];
    private readonly ContextMenuStrip copyMenu = new();
    private int availableWidth = 300;
    private Label? menuTarget;

    public FieldTable()
    {
        ColumnCount = 2;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Theme.Surface;
        Margin = new Padding(0, 0, 0, 10);
        Padding = new Padding(0);
        GrowStyle = TableLayoutPanelGrowStyle.AddRows;
        ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LabelColumnWidth));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

        copyMenu.Renderer = new DarkMenuRenderer();
        copyMenu.BackColor = Theme.SurfaceRaised;
        copyMenu.Items.Add("Copy", null, (_, _) =>
        {
            if (menuTarget is not null && !string.IsNullOrEmpty(menuTarget.Text))
            {
                try
                {
                    Clipboard.SetText(menuTarget.Text);
                }
                catch
                {
                }
            }
        });
    }

    public void SetAvailableWidth(int width)
    {
        availableWidth = width;
        Width = width;
        foreach (var (_, value) in rows)
        {
            value.MaximumSize = new Size(Math.Max(80, width - LabelColumnWidth - 4), 0);
        }
    }

    public void SetFields(params (string Label, string Value)[] fields)
    {
        var sameShape = fields.Length == rows.Count
            && fields.Select(field => field.Label).SequenceEqual(rows.Select(row => row.Key.Text));
        if (!sameShape)
        {
            Rebuild(fields.Select(field => field.Label).ToArray());
        }

        for (var index = 0; index < fields.Length; index++)
        {
            var value = string.IsNullOrWhiteSpace(fields[index].Value) ? "-" : fields[index].Value;
            var label = rows[index].Value;
            if (label.Text != value)
            {
                label.Text = value;
            }
        }
    }

    public void SetValueColor(string fieldLabel, Color color)
    {
        foreach (var (key, value) in rows)
        {
            if (key.Text == fieldLabel)
            {
                value.ForeColor = color;
            }
        }
    }

    public void SetValueFont(string fieldLabel, Font font)
    {
        foreach (var (key, value) in rows)
        {
            if (key.Text == fieldLabel)
            {
                value.Font = font;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            copyMenu.Dispose();
        }

        base.Dispose(disposing);
    }

    private void Rebuild(IReadOnlyList<string> labels)
    {
        SuspendLayout();
        Controls.Clear();
        foreach (var (key, value) in rows)
        {
            key.Dispose();
            value.Dispose();
        }

        rows.Clear();
        RowStyles.Clear();
        RowCount = labels.Count;
        for (var index = 0; index < labels.Count; index++)
        {
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var key = new Label
            {
                Text = labels[index],
                AutoSize = true,
                Font = Theme.Ui(8.75F),
                ForeColor = Theme.TextMuted,
                Margin = new Padding(0, 3, 6, 5),
                UseMnemonic = false
            };
            var value = new Label
            {
                AutoSize = true,
                Font = Theme.Ui(9.25F),
                ForeColor = Theme.Text,
                Margin = new Padding(0, 3, 0, 5),
                MaximumSize = new Size(Math.Max(80, availableWidth - LabelColumnWidth - 4), 0),
                UseMnemonic = false,
                ContextMenuStrip = copyMenu
            };
            value.MouseDown += (_, e) =>
            {
                if (e.Button == MouseButtons.Right)
                {
                    menuTarget = value;
                }
            };
            Controls.Add(key, 0, index);
            Controls.Add(value, 1, index);
            rows.Add((key, value));
        }

        ResumeLayout(true);
    }
}
