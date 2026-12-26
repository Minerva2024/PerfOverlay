# Usage, permissions and uninstall

> HUDNote v3.6.0 docs. Back to [README](../../README.en.md).

## Download and run

1. Download `HUDNote-3.6.0.exe` from [Releases](https://github.com/Minerva2024/HUDNote/releases/latest) and run it. It is a single portable exe: it writes nothing to system folders and never goes online (there is no online update check).
2. On first launch it asks once for administrator rights, which frame capture needs. If you decline, the app still runs, but 真实帧, 1% Low, 帧时 and FPS cannot open ETW sessions and stay hidden. CPU使用率, 内存使用率, 显存使用率, GPU使用率, GPU温度 and ACPI-based CPU温度 (when readable) still work. On Windows 11 CPU功耗 uses the system's energy meter and does not need elevation; only when it falls back to PawnIO (Windows 10 or systems without the interface) does it need rights, and otherwise stays hidden.
3. Double-click the tray icon, or right-click it and choose "控制面板", to open the settings window. The window starts at 960×764 and can be enlarged. Three tabs sit in the title bar: 监控设置, 日历总览 and 游戏档案; see [Settings and overlay behavior](settings.md).
4. The whitelist is always on and starts empty. An empty whitelist captures nothing, shows no overlay and records nothing. Go to "监控设置 → 行为 → 白名单程序", click "添加白名单程序", tick the program you want the overlay for and confirm. See [Process whitelist and capture target](whitelist.md) for details.
5. The overlay starts at the top-right preset; change it under "监控设置 → 行为 → 浮窗位置". Hide, show and exit are all in the tray context menu.

## Where data lives

- Config: `%APPDATA%\HUDNote\settings.json`. The usage ledgers `usage.json` (closed sessions) and `usage.open.json` (in-progress heartbeat) live in the same folder.
- Runtime unpack folder: `%LOCALAPPDATA%\HUDNote\bin\<version>\`. Embedded components such as PresentMon are unpacked there on first run. A `tools\PresentMon.exe` next to the exe takes priority.
- Diagnostics: `%TEMP%\hudnote-*.txt` (written when troubleshooting).
- Uninstall: turn off "开机自动启动" in the settings panel first (this deletes the scheduled task `HUDNote Auto Start`), then delete the `%APPDATA%\HUDNote` and `%LOCALAPPDATA%\HUDNote` folders and the exe. If you installed the optional PawnIO temperature component, uninstall that driver separately.

## Upgrades and old config

HUDNote has used its own config folder and format since v3.0.0, with the config schema restarted at 1. PerfOverlay v2.x configs are not migrated, so settings need to be entered again (old files are left untouched). The old `WhitelistEnabled` field has been removed and is ignored. The usage ledger also starts with v3.0.0; play before that has no data.

## Usage records

Since v3.0.0 the app keeps a background ledger of capture sessions for 日历总览 and 游戏档案:

- Only whitelisted programs are recorded, and only finished sessions: one entry per run from when capture starts until the program exits (or leaves the capture target). A session still in progress is written after it ends. Sessions under 60 seconds are not recorded. Programs captured through "监控桌面程序" never enter the ledger.
- Each session stores the exe path, process name, local start and end time, duration, and the averages for 真实帧, 1% Low, 帧时, CPU使用率, GPU使用率, CPU功耗 and GPU功耗. Metrics that could not be read stay empty (`null`) instead of zero; averages are weighted by sample interval.
- Identity is the exe path when available, otherwise the normalized process name. Programs with the same name in different paths are kept apart. Records split by a move to another folder or drive can be merged back into the target path with "合并到…" in the game archive (only the exe path is changed; the ledger is backed up first).
- Idle time still counts toward duration. A gap longer than 15 seconds between samples (sleep or a hang) adds neither time nor samples. A session crossing midnight is split by local date.
- Run counts have two modes, switched in 日历总览: by start day (the whole session counts once on its start day) or by active day (one count on each day it touches).
- A finished session is written to `usage.json`; an in-progress session writes a heartbeat to `usage.open.json` every 60 seconds. After a crash, the next launch closes the session from the last heartbeat and marks it `crash-recovery`, losing at most 60 seconds. Both files are written to a temp file first and then swapped in; a corrupted file is renamed to `.bak` and the ledger restarts empty.

## Permissions

Frame metrics rely on ETW DXGI events and need admin rights, or an account in the local **Performance Log Users** group. CPU温度 reads registers through the PawnIO temperature component and needs admin as well; CPU功耗 prefers the energy meter built into Windows 11, which needs no admin, and only needs elevation when falling back to PawnIO. GPU温度, 显存使用率 and GPU使用率 need no admin rights, and GPU功耗 runs through NVIDIA NVML or AMD ADL without admin rights either. Beyond the system-provided .NET Framework 4.8 there are no runtime dependencies.

## Start with Windows and UAC

Since v3.4.1, "开机自动启动" no longer writes `HKCU\...\Run`. It registers a logon-triggered scheduled task `HUDNote Auto Start` that runs with highest privileges as the current user. Enabling it asks for UAC consent once (to create the task and remove the old Run entry); after that, each logon starts with a full administrator token straight from the Task Scheduler service, with no UAC prompt and with frame metrics intact. Turning it off deletes the task, asking for consent again if elevation is needed. Launching the exe manually still goes through the normal elevation path.

For troubleshooting, run `HUDNote.exe --startup-task-probe`; the report goes to `%TEMP%\hudnote-startup-task.txt` and shows whether the task exists, is enabled, its registered path, and any leftover Run entry.

## Origin

HUDNote is a modified version of [cjx2022/PerfOverlay](https://github.com/cjx2022/PerfOverlay) (original author BillChen, MIT) based on v1.2.3.1. The original copyright and license are kept (see [LICENSE](../../LICENSE)), and this project has no affiliation with or endorsement from the original author. Repository: <https://github.com/Minerva2024/HUDNote>.
