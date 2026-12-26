<p align="center">
  <img src="docs/logo.png" width="96" height="96" alt="HUDNote">
</p>

<h1 align="center">HUDNote · Floating HUD Notes</h1>

<p align="center">
  An in-game performance overlay that also keeps a light record of the games you have played.
</p>

<p align="center">
  <a href="README.md">简体中文</a> · <b>English</b>
</p>

<p align="center">
  <b>Built with</b> C# · WPF · .NET Framework 4.8 &nbsp;|&nbsp; <b>Platform</b> Windows 10 1809+ / 11 · x64 &nbsp;|&nbsp; <b>Size</b> ~1.6 MB single file &nbsp;|&nbsp; <b>Version</b> v3.6.1 &nbsp;|&nbsp; <b>License</b> MIT
</p>

---

> **Modified version notice**: HUDNote started from [cjx2022/PerfOverlay](https://github.com/cjx2022/PerfOverlay) (original author BillChen, MIT) v1.2.3.1. It was maintained independently as PerfOverlay 2.x by Minerva, and was renamed HUDNote in 3.0 with a rebuilt settings window and new recording features. This is **not a release by the original author**, and has no affiliation with or endorsement from them. The original copyright and license notice is kept in [LICENSE](LICENSE).

![HUDNote monitoring settings and overlay](docs/screenshot.png)

> Monitoring settings and overlay (v3.4.0, sample data): the settings page on the left, and the overlay on dark and light backgrounds on the right.

## What it does

HUDNote is an in-game performance overlay first: transparent, borderless and click-through, shown only over whitelisted program windows. It reads real frames, 1% Low, frame time, CPU/GPU usage, temperatures and power. The whitelist is always on; an empty list means nothing is captured or shown.

The settings window opens on Monitoring settings by default. Two more tabs, Calendar overview and Game archive, hold the usage record for whitelisted programs: how long each session ran and its average readings. The overlay itself has no buttons, and recording never adds anything to the game screen.

## Monitoring settings

Double-click the tray icon to open this page. Four cards cover everything the overlay does:

- **Display items**: four groups (Frame rate, CPU, GPU, Other). Each item can be toggled, dragged to reorder, renamed for the overlay, and has an eye switch for showing its label prefix or numbers only. Group names can be edited too, with their own eye switch. The ⓘ next to Real frames and FPS explains how each is calculated.
- **Appearance**: light / dark / system theme, small / medium / large font, 30–100% opacity, six text colours, text outline, 0.25 / 0.5 / 1 / 2 s refresh interval, horizontal / vertical layout, and monitor selection on multi-display setups.
- **Behaviour**: start with Windows (authorise once on first enable; no UAC prompt on later logons), show tray icon, follow capture target, monitor desktop programs; plus the three overlay presets (top-left / top-centre / top-right), whitelist hotkey, and buttons to add or manage whitelisted programs.
- **Frame capture**: administrator status, current capture target and capture state. Frame rate, 1% Low and CPU temperature need administrator rights.

The settings window starts at 960×764 and can be resized larger.

## Overlay

A fresh start enables real frames, 1% Low and uptime; the rest are off by default. Unchecked items do not open counters or hold handles. When a value is unavailable the item is hidden rather than showing `N/A`.

| Group | Item | Notes |
|---|---|---|
| Frame rate | 真实帧 / Real frames (on) | Frames the game actually renders, counted over the last second, excluding generated frames |
| Frame rate | 1% Low (on) | Average of the slowest 1% frames over the last 10 seconds, same definition as CapFrameX / MSI Afterburner |
| Frame rate | FPS (off) | Total presented frame rate with frame generation: real frames × multiplier. Detects DLSS, XeSS and FSR frame generation; hidden when undetected |
| Frame rate | 帧时 / Frame time (off) | Median interval between consecutive Presents in the last second, in ms; tooltip shows the slowest 5% |
| CPU | CPU usage / Memory usage | System-wide utilization; memory tooltip shows used and total |
| CPU | CPU temperature | Reads die registers (SMN/MSR) when the optional PawnIO temperature component is installed, otherwise the ACPI thermal zone |
| CPU | CPU power | Windows 11 energy meter interface first (Intel and AMD, no driver or admin); Windows 10 or unsupported falls back to PawnIO (Intel only) |
| GPU | GPU usage / VRAM usage / GPU temperature | Busiest-engine utilization, dedicated VRAM, WDDM temperature; no driver needed |
| GPU | GPU power | NVIDIA through NVML, AMD through the driver's ADL; hidden on Intel or when unreadable |
| Other | Clock (off) / Uptime (on) | Clock defaults to a "当前时间" prefix; uptime reads the current capture target's process start time like Task Manager |

The overlay has four groups (Frame rate, CPU, GPU, Other). Group names can be changed, and group titles or item labels can be hidden individually. With no item checked, the whole group hides. Temperatures at or above 80 °C, and memory or VRAM usage at or above 90%, turn the corresponding number red.

The overlay is always click-through and ignores dragging, double-clicks and right-clicks. Position is fixed to top-left, top-centre or top-right, aligned to the top edge, and can follow the capture target window. Show/hide and exit live in the tray right-click menu. Full definitions are in [Metric definitions](docs/en/metrics.md).

## Whitelist and desktop monitoring

The whitelist is always active; there is no off switch. Whitelisted programs with a visible window are captured; several can run at once and keep capturing and timing in the background. An empty list captures nothing.

"Monitor desktop programs" in the Behaviour card is off by default. When on, and only while no whitelisted game is running, the foreground program of any kind (browser, desktop, etc.) is captured and shown on the overlay. Those sessions are not written to the game ledger. Starting a whitelisted game switches back to whitelist mode. The whitelist hotkey still adds or removes the foreground program; once added, it starts recording as a game.

See [Process whitelist and capture target](docs/en/whitelist.md) for details.

## Calendar and game archive

The other two tabs hold the usage record: each session's duration, average frame rate, 1% Low, frame time, CPU/GPU usage and power are recorded and shown as a monthly heatmap or a per-game archive.

| Tab | Contents |
|---|---|
| Calendar overview | Monthly heatmap, month summary, per-game statistics, day detail, retention and clear controls |
| Game archive | Game list (with program icons) on the left; the selected game's summary, its own calendar, six-month trend and recent sessions on the right |

![HUDNote calendar overview](docs/calendar.png)

> Calendar overview (v3.4.0, sample data).

- The heatmap has one cell per day, starting on Monday; darker means more time played that day. Hover for date, duration, run count and games played. Month/year arrows sit in the card header, and "count mode" switches between by-start-day and by-active-day.
- Per-game statistics aggregate duration, runs, average real frames, average 1% Low, average frame time, average CPU/GPU usage and power, plus estimated energy. The range switches between this month, last 3 months, this year and all time. Up to six games are listed.
- Click any day in the heatmap to swap the right column to that day's detail: number of sessions, total duration and estimated energy, followed by each session's start/end times, average metrics and estimated energy (latest six shown).
- The archive is per game: cumulative figures and averages, the game's own monthly calendar, a six-month trend (duration bar plus duration and run count) and its recent sessions, four per page.
- Moving a game to another folder or drive records the old and new paths as two games; click "合并到…" at the top right of the archive overview, pick the target game and confirm to move the current game's finished sessions to the target path. Only the exe path changes, and `usage.json` is backed up first.

![HUDNote game archive](docs/archive.png)

> Game archive (v3.4.0, sample data).

## Ledger and definitions

- Only whitelisted programs are recorded. Each session stores the exe path, process name, start/end time, duration and the averages read while it ran. Unreadable fields stay empty and the whole item is hidden, never filled with zero.
- Sessions under 60 seconds are treated as accidental launches: they are dropped and not counted. Leaving the game idle still counts; gaps over 15 seconds (sleep or a stalled capture) are not counted. Sessions crossing midnight have their duration split by local date. Run counts follow the selected mode.
- A finished session is written once to `%APPDATA%\HUDNote\usage.json`. Active sessions write a heartbeat to `usage.open.json` every minute. If the app dies, the next start closes the session from the last heartbeat and marks it `crash-recovery`.
- Recording starts with 3.0.0; there is no earlier history. A game still running only enters the ledger after it exits.
- Retention can be 6, 12 or 24 months, or unlimited (the default). Choosing a limited window immediately prunes older finished sessions, and startup prunes again. Pruning drops a session whole based on its start time; unreadable start times are kept. Clearing all records needs a second click within 3.5 seconds.
- Estimated energy is an estimate: `(average CPU power + average GPU power) × duration` for each session, summed by each session's share of the selected window. If only one power reading exists, only that side is counted; if neither exists the item is hidden. Below 1000 Wh it shows whole Wh, otherwise kWh with two decimals. It does not include monitors, motherboard or memory, and it is not a meter reading.
- All averaged values in the tabs are weighted by sample interval or duration and are labelled "average ..." in the UI (平均真实帧, 平均 1% Low, 平均帧时, 平均 CPU/GPU 使用率, 平均 CPU/GPU 功耗).

## Quick start

1. Download `HUDNote-3.6.1.exe` from [Releases](https://github.com/Minerva2024/HUDNote/releases/latest) and run it. Capturing frames needs administrator rights; if you decline, the app still runs but frame-rate items stay unavailable.
2. The whitelist is always on and starts empty. Double-click the tray icon to open settings, add programs under Monitoring settings > Behaviour, or press the whitelist hotkey while the target program is in front. The overlay appears after a program is added.
3. The overlay starts at the top-right preset. Position, appearance and items are in Monitoring settings; show/hide and exit are in the tray menu. Switch to Calendar overview or Game archive to browse records.

Permissions, config paths (`%APPDATA%\HUDNote`, `%LOCALAPPDATA%\HUDNote\bin`) and uninstall steps: [Usage, permissions and uninstall](docs/en/usage.md).

## Grabbing logs

When reporting a problem, click "抓取日志" in the About window or the same item in the tray menu. The app packs the recent run logs, existing diagnostic reports from the temp folder, a copy of the settings file and an environment summary (version, system, hardware, current capture state) into `HUDNote-反馈包-v3.6.1-<time>.zip` right next to the exe; if the program folder is not writable it falls back to the desktop. The dialog shows the full path and can open its folder. The pack never includes the play ledger; logs and settings may contain program paths and process names, so take a look before sending.

## Documentation

| Document | Contents |
|---|---|
| [Usage, permissions and uninstall](docs/en/usage.md) | First run, admin rights, config and ledger paths, uninstall |
| [Settings and overlay behaviour](docs/en/settings.md) | Three tabs, items, appearance, colour thresholds, tray menu |
| [Process whitelist and capture target](docs/en/whitelist.md) | Whitelist, hotkey, concurrent capture, desktop monitoring, follow capture target |
| [Metric definitions](docs/en/metrics.md) | Overlay metrics, ledger rules, heatmap and estimated energy |
| [Known limitations](docs/en/limitations.md) | Exclusive fullscreen, vsync, permissions, ETW blocking, energy estimate limits |
| [Changelog](https://github.com/Minerva2024/HUDNote/releases) | Release notes for every version |
| [Third-party notices](THIRD-PARTY-NOTICES.md) | Full copyright and license texts of bundled components |

Chinese docs live in [docs/zh/](docs/zh/).

## Third-party components

| Component | Version | License | Purpose |
|---|---|---|---|
| [PresentMon](https://github.com/GameTechDev/PresentMon) | 2.6.0 | MIT (Intel Corporation) | Reads GPU present events for real frames, 1% Low, frame time and FPS |
| [PawnIO module AMDFamily17](https://github.com/namazso/PawnIO.Modules) | 0.2.11 | LGPL-2.1 | Reads AMD SMN registers for CPU temperature (optional) |
| [PawnIO module IntelMSR](https://github.com/namazso/PawnIO.Modules) | 0.2.11 | LGPL-2.1 | Reads Intel MSR registers for CPU temperature, and fallback CPU power on Windows 10 (optional) |

All three are embedded in the exe as resources. Full notices are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and `LICENSES/`. The PawnIO driver itself is not distributed here; it is fetched from upstream only when the user clicks install. AMD GPU power uses the driver's `atiadlxx.dll`, and Windows 11 CPU power uses the system energy meter, so no extra component is needed. The approaches for AMD power, the energy meter and DLSS frame-generation detection come from LibreHardwareMonitor, Joular Core and GeraFPS Overlay respectively; all are independent rewrites with no copied code, credited in THIRD-PARTY-NOTICES.md. Beyond .NET Framework's own WPF, Windows Forms and System.Drawing, there are no third-party NuGet runtime dependencies.

## Credits

HUDNote (<https://github.com/Minerva2024/HUDNote>) is based on the original author BillChen's [cjx2022/PerfOverlay](https://github.com/cjx2022/PerfOverlay) v1.2.3.1 (MIT, © 2026 BillChen). The 2.x versions added the process whitelist, follow capture target, grouped display and power readings; 3.0 renamed it HUDNote, split the window into three tabs, and added the usage ledger, game calendar, game archive and estimated energy. The original copyright and license stay in [LICENSE](LICENSE).

## License

[MIT](LICENSE) © 2026 BillChen (original work) · © 2026 Minerva (modifications). Release notes live in [Releases](https://github.com/Minerva2024/HUDNote/releases).
