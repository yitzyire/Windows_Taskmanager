using System.Diagnostics;
using Microsoft.Win32;

namespace TaskManager;

/// <summary>
/// Turns startup items on and off the same way Windows Task Manager does: nothing is deleted.
/// Registry Run entries and Startup-folder files get a flag under Explorer\StartupApproved;
/// scheduled tasks are enabled or disabled through schtasks.
/// </summary>
internal static class StartupToggle
{
    public const string Enabled = "Enabled";
    public const string Disabled = "Disabled";
    public const string AlwaysOn = "Always on";

    private const string ApprovedRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    /// <summary>Where Windows keeps the on/off flag for an entry, or null when it cannot be switched off.</summary>
    internal static (RegistryHive Hive, string SubKey, string ValueName)? ApprovalLocation(StartupEntry entry)
    {
        return (entry.Type, entry.Scope) switch
        {
            ("Registry Run", "Current user") => (RegistryHive.CurrentUser, ApprovedRoot + @"\Run", entry.Name),
            ("Registry Run", "All users x64") => (RegistryHive.LocalMachine, ApprovedRoot + @"\Run", entry.Name),
            ("Registry Run", "All users x86") => (RegistryHive.LocalMachine, ApprovedRoot + @"\Run32", entry.Name),
            ("Startup folder", "Current user") => (RegistryHive.CurrentUser, ApprovedRoot + @"\StartupFolder", Path.GetFileName(entry.Command)),
            ("Startup folder", "All users") => (RegistryHive.LocalMachine, ApprovedRoot + @"\StartupFolder", Path.GetFileName(entry.Command)),
            _ => null
        };
    }

    public static bool CanToggle(StartupEntry entry)
    {
        return entry.Type == "Scheduled Task" || ApprovalLocation(entry) is not null;
    }

    /// <summary>The state to show for a startup item, read from its StartupApproved flag.</summary>
    public static string ReadState(StartupEntry entry)
    {
        if (ApprovalLocation(entry) is not { } location)
        {
            return AlwaysOn;
        }

        try
        {
            using var key = RegistryKey.OpenBaseKey(location.Hive, RegistryView.Registry64).OpenSubKey(location.SubKey);
            return DecodeState(key?.GetValue(location.ValueName) as byte[]) ? Enabled : Disabled;
        }
        catch
        {
            return Enabled;
        }
    }

    /// <summary>Switches an item on or off. Throws with a readable message when it is not allowed.</summary>
    public static void SetEnabled(StartupEntry entry, bool enabled)
    {
        if (entry.Type == "Scheduled Task")
        {
            SetTaskEnabled(entry.Name, enabled);
            return;
        }

        if (ApprovalLocation(entry) is not { } location)
        {
            throw new InvalidOperationException($"{entry.Type} entries can't be switched off here.");
        }

        try
        {
            using var key = RegistryKey.OpenBaseKey(location.Hive, RegistryView.Registry64).CreateSubKey(location.SubKey, writable: true);
            key.SetValue(location.ValueName, EncodeState(enabled, DateTime.UtcNow), RegistryValueKind.Binary);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new UnauthorizedAccessException("Changing an all-users startup item needs administrator rights.", ex);
        }
    }

    /// <summary>
    /// StartupApproved values are 12 bytes. The first byte is even (02, 06) when enabled and odd (03, 07)
    /// when disabled, and a disabled value carries the time it was turned off as a FILETIME in bytes 4-11.
    /// A missing value means enabled.
    /// </summary>
    internal static bool DecodeState(byte[]? data)
    {
        return data is not { Length: > 0 } || (data[0] & 1) == 0;
    }

    internal static byte[] EncodeState(bool enabled, DateTime utcNow)
    {
        var data = new byte[12];
        data[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled)
        {
            BitConverter.GetBytes(utcNow.ToFileTimeUtc()).CopyTo(data, 4);
        }

        return data;
    }

    private static void SetTaskEnabled(string taskName, bool enabled)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "schtasks.exe",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("/change");
        startInfo.ArgumentList.Add("/tn");
        startInfo.ArgumentList.Add(taskName);
        startInfo.ArgumentList.Add(enabled ? "/enable" : "/disable");

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Couldn't start schtasks.");
        var error = process.StandardError.ReadToEnd();
        process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(15000))
        {
            try
            {
                process.Kill();
            }
            catch
            {
            }

            throw new TimeoutException("schtasks didn't respond.");
        }

        if (process.ExitCode != 0)
        {
            var message = error.Replace("ERROR:", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
            if (message.Contains("denied", StringComparison.OrdinalIgnoreCase))
            {
                throw new UnauthorizedAccessException("Changing this task needs administrator rights.");
            }

            throw new InvalidOperationException(string.IsNullOrWhiteSpace(message) ? $"schtasks exited with code {process.ExitCode}." : message);
        }
    }
}

/// <summary>Right-click Enable / Disable on the Startup apps and Scheduled tasks pages.</summary>
public partial class Form1
{
    private void SetupStartupToggles()
    {
        AttachToggleMenu(startupGrid, "StartupStatus", startupStatusLabel);
        AttachToggleMenu(tasksGrid, "TaskStatus", tasksStatusLabel);
        startupGrid.Columns["StartupStatus"]!.MinimumWidth = Drawing.Scale(this, 120);
        tasksGrid.Columns["TaskStatus"]!.MinimumWidth = Drawing.Scale(this, 120);
    }

    private void AttachToggleMenu(DataGridView grid, string statusColumn, Label statusLabel)
    {
        var menu = new ContextMenuStrip
        {
            Renderer = new DarkMenuRenderer(),
            BackColor = Theme.SurfaceRaised,
            ForeColor = Theme.Text,
            Font = Theme.Ui(9.5F),
            ShowImageMargin = false,
            Padding = new Padding(4)
        };
        var enableItem = new ToolStripMenuItem("Enable");
        var disableItem = new ToolStripMenuItem("Disable");
        var note = new ToolStripMenuItem { Enabled = false, ForeColor = Theme.TextMuted };
        menu.Items.AddRange([enableItem, disableItem, note]);

        // Right-click selects the row under the mouse first, as Explorer does.
        grid.CellMouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Right && e.RowIndex >= 0)
            {
                grid.ClearSelection();
                grid.Rows[e.RowIndex].Selected = true;
                grid.CurrentCell = grid.Rows[e.RowIndex].Cells[Math.Max(0, e.ColumnIndex)];
            }
        };

        menu.Opening += (_, e) =>
        {
            if (grid.CurrentRow?.Tag is not StartupEntry entry)
            {
                e.Cancel = true;
                return;
            }

            var canToggle = StartupToggle.CanToggle(entry);
            enableItem.Enabled = canToggle && entry.State == StartupToggle.Disabled;
            disableItem.Enabled = canToggle && entry.State != StartupToggle.Disabled;
            note.Visible = !canToggle;
            note.Text = $"{entry.Type} entries can't be switched off";
        };

        enableItem.Click += async (_, _) => await ToggleSelectedAsync(grid, statusColumn, statusLabel, enabled: true);
        disableItem.Click += async (_, _) => await ToggleSelectedAsync(grid, statusColumn, statusLabel, enabled: false);
        grid.ContextMenuStrip = menu;
    }

    private async Task ToggleSelectedAsync(DataGridView grid, string statusColumn, Label statusLabel, bool enabled)
    {
        if (grid.CurrentRow is not { Tag: StartupEntry entry } row)
        {
            return;
        }

        var verb = enabled ? "enabled" : "disabled";
        try
        {
            await Task.Run(() => StartupToggle.SetEnabled(entry, enabled));
            var updated = entry with { State = enabled ? StartupToggle.Enabled : StartupToggle.Disabled };
            row.Tag = updated;
            row.Cells[statusColumn].Value = updated.State;
            grid.InvalidateRow(row.Index);
            statusLabel.Text = $"{DisplayName(updated)} {verb}  \u00B7  {grid.Rows.Count} items";
        }
        catch (Exception ex)
        {
            var hint = ex is UnauthorizedAccessException && !IsElevated ? "  Use Run as administrator in the side bar." : string.Empty;
            statusLabel.Text = $"Couldn't change {DisplayName(entry)}: {ex.Message}{hint}";
        }

        static string DisplayName(StartupEntry item) => item.Name.TrimStart('\\');
    }
}
