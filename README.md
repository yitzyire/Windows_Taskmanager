# Windows_Taskmanager

![Windows_Taskmanager showing the Processes page with live CPU, memory, disk, network and GPU cards](docs/screenshot.png)

**A modern, security-minded alternative to Windows Task Manager.** See every process as a tree, with its full
command line, signature and network traffic. Catch short-lived processes in the session history, and switch
startup items on and off without deleting anything.

![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows&logoColor=white)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![WinForms](https://img.shields.io/badge/UI-WinForms-5C2D91)

---

## Highlights

| | |
|---|---|
| **Process tree** | Parents and children nested the way they were launched, with PID-reuse protection so a recycled PID never ends up under the wrong parent. |
| **Full command lines** | Never cut off. Scroll to the end in the list, or read and copy it in the details panel. |
| **Signatures and hashes** | Authenticode check (embedded *and* catalog), signer, issuer, thumbprint and SHA-256 for every binary. Tampered files are flagged `INVALID`. |
| **Process history** | Every process seen this session, including ones that lived for milliseconds. |
| **Per-connection traffic** | A Resource Monitor-style network view per process and remote address, covering TCP, UDP and QUIC, with running totals. |
| **svchost, explained** | Each svchost.exe shows the services it hosts, like `tasklist /svc`. |
| **Startup control** | Enable or disable startup apps and scheduled tasks with the same reversible switch Windows uses. |
| **Live performance cards** | CPU, memory, disk, network and GPU with 60-second graphs. Click a card to sort processes by it. |

## Getting started

**Download:** grab `TaskManager.exe` from the [Releases](../../releases) page. It's a single self-contained
file, so there's nothing to install.

**Run as administrator** for the full picture. It's optional, but without it you won't get per-process network
traffic, details for protected processes, or the ability to change all-users startup items. Without admin rights,
the **Run as administrator** button at the bottom of the side bar restarts the app elevated.

**Build it yourself:** see [Development](#development).

## Using it

### Pages

| Page | What it shows |
|---|---|
| **Processes** | Live process tree with CPU, memory, GPU, disk, network, status, path and command line |
| **Process history** | Every process seen this session, as a tree, including ones that have already exited |
| **Startup apps** | Registry Run keys, Startup folders and Winlogon entries, with their status |
| **Scheduled tasks** | Tasks that run at logon or startup |
| **Services** | Every service, with status, start type and start/stop actions |
| **Network** | One row per process and remote address: live upload/download rates and running totals |

### Tips

| Action | How |
|---|---|
| Search | `Ctrl+F`, then type. Matches names, paths, command lines, PIDs and svchost service names |
| Refresh now | `F5`, or **Refresh** in the side bar |
| Freeze the list | Hold `Ctrl`; refreshing pauses until you let go |
| End a process / its whole tree | `Del` / `Shift+Del`, or right-click (both ask first) |
| Sort | Click a column header; click again to reverse |
| Show details | Click a row. **Hide details** or `×` gives the list the full width again |
| Copy a value | Right-click it in the details panel |
| Enable / disable startup items and tasks | Right-click the row |
| Jump to the heaviest processes | Click a performance card |

### The details panel

Click any process, history entry, startup item or task to see:

- **Overview:** PID, parent, start time and age, CPU, memory, disk and network, plus the services it
  hosts. Startup items and tasks show scope, type, trigger and last run instead.
- **Command line:** in a scrollable box with a **Copy** button.
- **File and signature:** path, description, company, product, version, size, modified date, signature
  status, signer, issuer, thumbprint and SHA-256, plus an **Open location** button.

For startup items and tasks, TaskManager works out which file the command *actually* runs before checking it. It
handles quoted and unquoted paths with spaces, `%environment%` variables, names found on `PATH`, `.lnk` shortcuts
and `rundll32` (it checks the DLL being loaded, not `rundll32.exe`).

### Colours

- **Green:** a process or connection that appeared in the last 30 seconds
- **Red:** one that has closed. Closed processes leave the Processes list after about 10 seconds, but stay
  in Process history and on the Network page for the session
- **Blue:** the root of a process tree
- **Amber chips:** heavy CPU, memory, GPU, disk or network use

## How it works

<details>
<summary><b>Process refresh</b></summary>

The process list is read once a second through native Windows APIs, not PowerShell or WMI. Rows are drawn from a
virtual list, so only visible rows are painted. Command lines are read straight from each process, for the selected
row first and then in the background for the rows on screen.

Sorting by CPU, GPU, disk or network ignores small second-to-second changes: rates are compared in steps of
about 40%. Rows only move when usage really changes, and rows with similar usage keep a steady order.

</details>

<details>
<summary><b>Parent/child accuracy</b></summary>

Windows records a parent PID when a process starts and never updates it, and PIDs get reused. TaskManager only
accepts a parent that was created *before* the child (the same rule Process Explorer uses), and the tree builder
breaks any remaining cycle instead of looping or hiding processes. A recycled PID gets a fresh row, and
**End Task** refuses to act if the PID now belongs to a different process.

</details>

<details>
<summary><b>Network accounting</b></summary>

With administrator rights, TaskManager runs a kernel ETW trace that reports every TCP and UDP send and receive,
with its process and both endpoints. That covers QUIC/HTTP3 (most video streaming), multicast and short-lived
sockets that the TCP table never shows.

The end that isn't one of this machine's addresses is the remote side. IPv4-mapped IPv6 addresses and scope ids are
normalised so each host maps to one row. A row's **Total** only ever grows: when a quiet counter is recycled
and starts from zero, the new bytes are added on top. The status line compares traffic attributed to processes
with what the network adapters moved, and reports any trace events Windows dropped.

</details>

<details>
<summary><b>Startup enable/disable</b></summary>

Nothing is ever deleted. Registry Run entries and Startup-folder files get an on/off flag under
`Explorer\StartupApproved` (`Run`, `Run32`, `StartupFolder`), the same flag Windows Task Manager writes.
Scheduled tasks use `schtasks /change /enable|/disable`. RunOnce, Winlogon and Terminal Server entries have no
such switch, so they show as **Always on**.

</details>

<details>
<summary><b>svchost service names</b></summary>

Service names come from the Service Control Manager (`EnumServicesStatusEx`), the same source `tasklist /svc`
uses. They're refreshed every 10 seconds, and no administrator rights are needed.

</details>

<details>
<summary><b>Signature checks</b></summary>

Files are checked off the UI thread with `WinVerifyTrust`, covering embedded signatures and catalog signatures.
Most in-box Windows binaries are catalog-signed. Results are cached per path and re-checked when the file
changes. When a file can't be inspected, the panel says why: a kernel process, an exited process, a deleted file,
access denied, or a COM-handler task.

</details>

## Known limitations

- **Network traffic needs administrator rights.** Without them, the Network column shows connection counts and the
  Network page lists open TCP connections only.
- Network totals start when tracing starts and reset when the app restarts. The trace counts payload bytes,
  so figures run slightly below the adapter's, which also counts packet headers.
- Rates are per refresh, so they move more than Resource Monitor's smoothed figures.
- **GPU** uses Windows' `GPU Engine` performance counters, and some drivers report little or nothing.
- Some protected processes don't expose everything. The panel then shows the reason (for example "access denied;
  run as administrator").
- Scheduled tasks that run a COM handler have no command line or file to inspect.
- Windows only (WinForms).

## Development

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows. The repo's `nuget.config` pins
nuget.org as the package source.

```powershell
dotnet build TaskManager\TaskManager.csproj -c Release
```

```powershell
dotnet test TaskManager.Tests\TaskManager.Tests.csproj
```

The tests cover:
- the process tree builder, including PID-reuse cycles
- parent validation
- command-line resolution, signature checks and CSV parsing
- network endpoint handling and running totals
- startup enable/disable flags
- history sorting, live-sort stability and the service-host lookup
- value formatting

**Single-file build:** `.\publish-single-file.ps1` writes a self-contained
`TaskManager\bin\Publish\win-x64-single\TaskManager.exe`.

**Releases:** pushing a tag like `v1.0.0` runs `.github/workflows/release-single-file.yml`, which tests,
builds and publishes the zipped executable. The workflow can also be run by hand with a tag.

### Project layout

| Path | Purpose |
|---|---|
| `TaskManager/Form1.cs` | Refresh loop, process tree, history, network, startup, tasks and services pages |
| `TaskManager/Form1.Shell.cs` | Side bar, page header, performance cards, details-panel visibility |
| `TaskManager/Form1.Inspectors.cs` | Details panels, file and signature loading, column sizing |
| `TaskManager/Form1.Theme.cs` | Colour palette, fonts and dark theming (title bar, scrollbars, menus) |
| `TaskManager/Form1.Designer.cs` | WinForms layout |
| `TaskManager/ModernControls.cs` | Custom-drawn controls: navigation, performance cards, grid painting, icon cache |
| `TaskManager/InspectorPanel.cs` | The reusable details panel |
| `TaskManager/StartupToggle.cs` | Enable / disable for startup items and scheduled tasks |
| `TaskManager/ServiceHostMap.cs` | Which services each process hosts |
| `TaskManager/NetworkUsageMonitor.cs` | Kernel ETW network trace and per-endpoint counters |
| `TaskManager/AuthenticodeVerifier.cs` | Embedded and catalog signature checks via `WinVerifyTrust` |
| `TaskManager/CommandLineParser.cs` | Works out which file a startup or task command runs |
| `TaskManager/TreeFlattener.cs` | Cycle-safe parent/child tree flattening |
| `TaskManager/NativeProcessMethods.cs` | Native process interop |
| `TaskManager.Tests/` | xUnit tests |

## Roadmap

- Richer service details
- Export and snapshots
- More security enrichment for binaries
