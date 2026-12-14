# Core Task Manager

A minimal task manager for Windows 10/11. It shows one list of what's running, biggest RAM user first, and lets you end what you don't need. Dark UI, a single ~70 KB exe, no installer. Sibling of [CoreGlance](https://github.com/manoj652/CoreGlance).

## What it does

- **One list, sorted by memory** (private working set, the same number Task Manager shows). Click the **CPU** header to sort by CPU, or **Memory** to go back.
- **Apps view**: processes of the same program (all `chrome.exe`, for example) are grouped into one row with the total RAM, CPU and process count. Click the arrow, double-click or press → to see the individual PIDs (with window titles where there are any). **Processes view** shows every process on its own row.
- **Live refresh every 1.5 s** without jumping around: rows only swap places when one clearly overtakes the other, and the order is held while you point at the list. Your selection is kept by identity, not by row number.
- **End task**: the button, the **Del** key or right-click. A selected app ends all of its processes; a selected PID ends only that process. You get a short confirmation first.
- **Safety**: refuses to end core Windows processes (System, Idle, Registry, Memory Compression, Secure System, smss, csrss, wininit, winlogon, services, lsass, LsaIso). Warns before ending dwm, explorer (with a *Restart Explorer* option), svchost and other shell parts. It won't end every svchost at once. It checks the process start time, so a reused PID is never hit by mistake.
- **Access denied**: if Windows refuses because the process runs as administrator, it tells you so and offers **Restart as admin** (the app reopens elevated with the same app selected). For protected processes it says so plainly.
- **Search** by name, description, window title or PID. Typing anywhere in the list jumps to the search box.
- **Memory bar** at the top: used / total, free, CPU total, process and app counts.

Its own footprint is about 35 MB of private memory and close to no CPU. It reads all processes with one `NtQuerySystemInformation` call per refresh, and it stops refreshing while minimized.

## Keys

| Key | Action |
|---|---|
| Del | End the selected app or process |
| ↑ ↓ PgUp PgDn Home End | Move the selection |
| → / ← / Enter | Expand / collapse an app |
| Ctrl+F, or just type | Search |
| Esc | Clear search |
| Ctrl+1 / Ctrl+2 | Apps / Processes view |
| F5 | Refresh now |
| Shift+F10 / Menu key | Context menu |

## Build

You need only Windows. The C# compiler that ships with .NET Framework 4.x is used:

```powershell
.\build.ps1
```

The script writes `dist\CoreTaskManager.exe`. The icon is generated on first build by `tools\make-icon.ps1`.

## Files

- `src\Sampler.cs`: process sampling, app grouping, stable ordering, and app path/description/icon lookup on a background thread
- `src\ProcList.cs`: the owner-drawn list
- `src\MainForm.cs`: window, memory bar, search, end-task logic and safety rules
- `src\DarkDialog.cs`, `src\Theme.cs`, `src\Native.cs`: dialog, palette and controls, Win32 calls

Settings (window size, view, sort) are kept in `HKCU\Software\CoreTaskManager`.
