# Windows Update Scan & Install V2

<p align="center">
  <strong>Patch Console scans this PC or remote Windows computers, shows missing Microsoft updates, and installs only the patches you select.</strong>
</p>

This repository is the current application. The older PowerShell WinForms tool remains in [Windows_Update_Scan-Install](https://github.com/amolsp777/Windows_Update_Scan-Install).

![Patch Console after a local scan](docs/images/02-local-scan.png)

## What it does

Patch Console is a self-contained Windows desktop app. It does not need the .NET SDK on the computer that runs it.

- Starts in **This PC** mode and scans the local computer
- Can be switched to **Remote computers** for WinRM scan and install
- Shows missing Microsoft Update or WSUS patches
- Installs only the patches you select
- Checks disk space, Windows Update services, and pending reboot
- Writes a color activity log while work is running
- Opens the CBS log for the selected computer
- Does not reboot the computer

## Workflow

```mermaid
flowchart TD
    A["Start Patch Console as Administrator"] --> B["Startup checks: disk, services, reboot"]
    B --> C{"Scan mode"}
    C -- This PC --> D["Scan the local computer"]
    C -- Remote computers --> E["Add server names"]
    E --> F["Scan one server or all computers over WinRM"]
    D --> G["Review missing patches"]
    F --> G
    G --> H["Select patches"]
    H --> I["Install selected"]
    I --> J{"Reboot required?"}
    J -- Yes --> K["Restart later when ready"]
    J -- No --> L["Done"]
```

## Screenshots

### This PC, ready to scan

The app opens on the local computer. Remote scan and install stay off until **Remote computers** is selected.

![Patch Console in local mode](docs/images/01-local-ready.png)

### Local scan result

After **Scan**, missing patches appear in the list. The activity log records the scan, and the status bar shows completion.

![Patch Console local scan result](docs/images/02-local-scan.png)

### Remote computers

Turn on **Remote computers** to add server names, scan one server or **All computers**, and install selected remote patches.

![Patch Console remote computer mode](docs/images/03-remote-mode.png)

### CBS log

**CBS log** opens the recent Component-Based Servicing log for the selected computer.

![Patch Console CBS log](docs/images/04-cbs-log.png)

## Quick start

1. Copy `dist\PatchConsole.exe` to the Windows computer.
2. Right-click the file and choose **Run as administrator**.
3. Wait for the disk, service, and reboot checks.
4. Leave **This PC** selected, then click **Scan**.
5. Select the patches to install, then click **Install selected**.
6. Restart Windows later if the log says a reboot is required.

The window opens at a size that fits the current screen. On a smaller screen, it opens smaller.

## Remote scan and install

1. Select **Remote computers**.
2. Enter one or more names, separated by commas or spaces, then click **Add**.
3. Select one server, or **All computers**, then click **Scan**.
4. Select the missing patches and click **Install selected**.

Remote computers need:

- WinRM enabled
- A DNS name or IP address that this PC can resolve
- An administrator account that can connect
- The Windows Update service available

Domain computers usually connect with the account that opened Patch Console. If a server rejects that account, the app asks for a user name and password for that server. A workgroup server needs a local administrator account, for example `SERVER01\Administrator`.

Scan and install run one computer at a time. The app does not reboot a remote computer.

## Build the executable

Building requires the .NET 8 SDK.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Publish.ps1
```

The published file is `dist\PatchConsole.exe`.

## Source layout

| Path | Purpose |
| --- | --- |
| `dist\PatchConsole.exe` | Published single-file application |
| `src\PatchConsole` | WPF source |
| `src\PatchConsole\Engine\WuEngine.ps1` | Windows Update scan and install engine |
| `Publish.ps1` | Self-contained win-x64 publish |
| `docs\images` | Screenshots used in this document |

Logs are written under `%ProgramData%\PatchConsole\Logs`.
