# TaskManager

`TaskManager` is a WinForms-based process inspection tool built as a darker, more technical alternative to the default Windows Task Manager.

It focuses on:

- process visibility in a nested parent/child view
- quick triage of running binaries
- startup item visibility
- service visibility and control
- binary-oriented details that are useful to a security-minded user

## Current Features

- Windows 11-style look: a navigation side bar (it collapses to icons on narrow windows), a page header,
  rounded cards, tall rows with hover and rounded selection, app icons in name columns, and coloured
  status pills
- live performance cards for CPU, memory, disk, network and GPU, each with a 60-second graph;
  click one to sort the processes by that resource (Network opens the Network page when tracing)
- `Hide details` / `Show details` button, and an `×` on the details panel, to give the list the full width
- `Path` column on Processes and Process history, sized to show the whole path
- right-click `Enable` / `Disable` on Startup apps and Scheduled tasks, with a `Status` column.
  Startup items use the same reversible flag as Windows Task Manager
  (`Explorer\StartupApproved\Run`, `Run32`, `StartupFolder`), so nothing is deleted; tasks use
  `schtasks /change /enable|/disable`. All-users items and most `\Microsoft\Windows` tasks need administrator rights.
  RunOnce, Winlogon and Terminal Server entries can't be switched off and show `Always on`
- menu commands (refresh processes, startup or services, end task, restart as administrator) are under `More` at the bottom of the side bar
- `Processes` tab with a Task Manager-style table
- nested process display in the `Name` column
- process columns for:
  - `Name`
  - `Process name`
  - `PID`
  - `CPU`
  - `Memory`
  - `GPU`
  - `Disk`
  - `Network`
  - `Status`
  - `Command line`
- search matches text in process names, paths, command lines, PIDs and svchost service names; if nothing contains the typed text, it falls back to loose name matching (letters in order, e.g. `ffx` finds firefox.exe)
- sorting by CPU, GPU, Disk or Network ignores small second-to-second changes, so rows only move when usage really changes; hold Ctrl to freeze the list completely
- long command lines are never cut off: the `Command line` column is as wide as its longest entry, so you can scroll right to the end
- right-click process actions (with confirmation):
  - `End Task` (`Del`)
  - `End Process Tree` (`Shift+Del`)
  - `Open File Location`
- keyboard: `Ctrl+F` search, `F5` refresh
- details panel on the right of `Processes`, `Process History`, `Startup` and `Task Scheduler`, with:
  - an overview (PID, parent name, start time and age, CPU, memory, disk, network; or scope/type/trigger/last run for startup items and tasks)
  - the full command line in a scrollable box, with a `Copy` button
  - file details: path, description, company, product, version, size, modified date
  - `Open location` button; right-click any value to copy it
  - Authenticode verification via `WinVerifyTrust`, covering both embedded and catalog signatures (most in-box Windows binaries are catalog-signed); tampered files are flagged `INVALID`
  - signer / issuer shown as readable names, plus the certificate thumbprint
  - SHA-256 hash
- process state coloring:
  - new processes shown in green for 30 seconds
  - closed processes shown in red for a short period
  - root processes shown with a distinct color
- `Process History` tab: every process seen this session as a tree, including short-lived ones (their command lines are captured as soon as they start)
  - rows stay in the order they were first seen: new processes are added at the bottom (or under their parent), and the view keeps the same row at the top while new ones arrive
  - click a column header to sort by it; click again to reverse, and a third time to go back to the order first seen
- `Startup` tab with common startup registry and folder locations
- `Task Scheduler` tab with logon/startup scheduled tasks
- for startup items and tasks, the app works out which file the command actually runs and checks its signature. It handles:
  - quoted paths, and unquoted paths with spaces (the same way Windows does)
  - `%environment%` variables, and names found on the system `PATH`
  - `.lnk` shortcuts
  - `rundll32` (it checks the DLL being loaded, not `rundll32.exe`)
- `Services` tab with service status and start/stop actions
- `Network` tab, modelled on Resource Monitor's Network Activity:
  - one row per process + remote address, with `PID`, reverse-DNS name and address; hover a row to see its ports, connection state, and first/last seen times
  - lists TCP connections plus traffic only the trace sees: UDP/QUIC (most video streaming), multicast and short-lived sockets
  - `Upload` / `Download` are live rates; `Total` is the running amount sent + received since the row appeared (hover for the split). It keeps counting after a quiet spell, and never goes backwards
  - rows keep a fixed order (process, then address) so the list doesn't jump; click a column header to sort by it, click again to reverse
  - new connections are green for 30 seconds; closed ones turn red and stay listed for the session (the oldest closed rows are dropped after 3,000)
  - the status line shows open/closed counts and compares traffic attributed to processes with what the network adapters actually moved, plus any trace events Windows dropped
- modern dark theme: dark title bar, dark scrollbars, Segoe UI Variable / Cascadia Mono fonts, heat-shaded usage columns

## Platform Notes

The project is written in C# using WinForms and targets `net10.0-windows`.

The UI itself is Windows-only because WinForms is Windows-only.

Some metadata collection is abstracted behind provider classes, but process metadata and several low-level features currently use Windows-native APIs for best results on Windows.

## Project Layout

- `TaskManager/Form1.cs`
  Main UI logic, refresh flow, process rendering, detail loading, and actions
- `TaskManager/Form1.Designer.cs`
  WinForms layout and control initialization
- `TaskManager/Form1.Inspectors.cs`
  Details panels for each tab, file/signature loading and caching, column sizing
- `TaskManager/Form1.Theme.cs`
  Colour palette, fonts and runtime theming (including dark scrollbars)
- `TaskManager/Form1.Shell.cs`
  Side bar, page header, performance cards and grid painting setup
- `TaskManager/ModernControls.cs`
  Custom-drawn controls: navigation bar, performance cards, grid painting, file icon cache
- `TaskManager/StartupToggle.cs`
  Enable / disable startup items and scheduled tasks, and the right-click menus
- `TaskManager/InspectorPanel.cs`
  Reusable details panel (overview, command-line box, file and signature section)
- `TaskManager/AuthenticodeVerifier.cs`
  Embedded and catalog signature verification via `WinVerifyTrust`
- `TaskManager/CommandLineParser.cs`
  Works out which file a startup or task command actually runs
- `TaskManager/NetworkUsageMonitor.cs`
  Kernel ETW network trace: per-process and per-process + remote address byte counts and rates
- `TaskManager/TreeFlattener.cs`
  Cycle-safe parent/child tree flattening
- `TaskManager/NativeProcessMethods.cs`
  Native Windows interop helpers for process and service metadata
- `TaskManager/ProcessMetadataProvider.cs`
  Metadata provider abstraction
- `TaskManager/Program.cs`
  Application entry point
- `TaskManager/TaskManager.csproj`
  Project file
- `TaskManager.Tests/`
  xUnit tests

## Build

From the repository root (the repo's `nuget.config` pins nuget.org as the package source):

```powershell
dotnet build TaskManager\TaskManager.csproj -c Release
```

## Test

```powershell
dotnet test TaskManager.Tests\TaskManager.Tests.csproj
```

The tests cover the parent/child tree builder (including PID-reuse cycles), parent validation, port decoding, CSV parsing, Authenticode verification, resolving startup/task commands to the file they run, value formatting and the native process queries. The release workflow runs them before publishing.

## Publish Single File

To create the standalone Windows x64 binary locally:

```powershell
.\publish-single-file.ps1
```

That uses `TaskManager/Properties/PublishProfiles/SingleFile-win-x64.pubxml` and writes the output to:

```text
TaskManager\bin\Publish\win-x64-single\TaskManager.exe
```

GitHub Releases publishing is handled by `.github/workflows/release-single-file.yml`.

- push a tag like `v1.0.0` to build and publish the zipped single-file executable automatically
- or run the `Release Single File Binary` workflow manually and provide the tag to create/update

## Run

You can launch the built executable from the standard build output:

```text
TaskManager\bin\Release\net10.0-windows\TaskManager.exe
```

## How It Works

### Process Refresh

- the app periodically reads the process list
- parent/child relationships are built into a nested display
- rows are rendered through a virtualized backing model to reduce visible refresh churn
- selected process details are loaded separately from the main refresh loop

### Command Line Collection

- command lines are not collected by PowerShell
- command lines are retrieved through the Windows native process metadata path
- the selected process is resolved immediately when needed
- visible rows are also hydrated in the background so the `Command line` column fills in without requiring exact clicks on every row

### Parent/Child Accuracy

Windows records a parent PID at creation and never updates it, and PIDs are reused. A parent is only accepted when it was created before the child (the same rule Process Explorer uses), and the tree builder still breaks any remaining cycle instead of looping or hiding processes. A PID that is recycled for a new process gets a fresh row, and `End Task` refuses to act if the PID now belongs to a different process.

### Network Accounting

The kernel trace reports each TCP/UDP send and receive with its process and both endpoints. The side that isn't one of this machine's own addresses is taken as the remote end, and IPv4-mapped IPv6 addresses and IPv6 scope ids are normalised so one host maps to one row. Counters for addresses that go quiet are recycled after 10 minutes. Each Network row adds only the growth it hasn't counted yet; when a counter is recycled and starts again from zero, the new bytes are added on top. That way a row's `Total` stays correct across long pauses.

### Security Details

When a process, history entry, startup item or task is selected, the tool collects:

- binary path (for startup items and tasks, the file the command actually runs)
- file metadata (description, company, product, version)
- SHA-256 hash
- signature status (embedded or catalog; `INVALID` if the file was tampered with)
- signer and issuer
- certificate thumbprint
- file size
- last write time

The file is checked off the UI thread. Results are cached per path and re-checked when the file's last write time changes. When a file can't be inspected, the panel says why: a kernel process, an exited process, a deleted file, access denied, or a COM-handler task.

## Known Limitations

- `Disk` now shows per-process throughput derived from Windows I/O counters
- `GPU` uses the Windows `GPU Engine` performance counters, so some systems or drivers may report little or no usable data
- per-process network throughput (TCP and UDP, including QUIC/HTTP3) comes from a kernel ETW trace and therefore needs administrator rights; without them the `Network` column shows connection counts and the Network tab shows only open TCP connections, with `—` for traffic. Use `File > Restart as Administrator`
- network totals start when TaskManager starts tracing, and reset when it restarts
- the trace counts payload bytes, so figures run slightly below the adapter's, which also counts packet headers
- rates are per refresh, so they move more than Resource Monitor's, which are smoothed over time
- command line hydration is asynchronous, so it may populate progressively instead of appearing instantly for every row
- some protected system processes may not expose full metadata; the command line then shows the reason (for example "access denied; run as administrator")
- scheduled tasks with a COM handler action have no command line or file to inspect
- because the app uses WinForms, it is not cross-platform as a UI application

## Development Notes

- the codebase has been tuned to reduce obvious refresh flicker, but future improvements could include more diff-based row updates and richer live metrics

## Next Improvements

- deeper process ancestry and child expansion controls
- richer service details
- export / snapshot support
- more security-enrichment data for binaries

## Name

Application name:

`TaskManager`
