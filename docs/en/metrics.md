# Metric definitions

> HUDNote v3.6.0 docs. Back to [README](../../README.en.md).

When a metric has no readable value for the moment, the whole item hides on the overlay and in records; it never shows `N/A` or `--`. Summary figures in records are averages weighted by sample interval.

- **真实帧 (real frames)**: frames the target actually renders in the last second, excluding generated frames, shown from 4 frames up. Frame-generation detection runs while either 真实帧 or FPS is shown; once a multiplier is found, generated frames are taken out of the present rows without ticking the FPS box. When there are several swapchains, only the densest one is counted so no frame is counted twice. Electron / Chromium apps fall back by process name to the GPU subprocess that does the presenting.
- **帧时 (frame time)**: median interval between consecutive presents in the same 1-second window. It is the reciprocal of the frame rate (16.7 ms ≈ 60 FPS, 6.9 ms ≈ 144 FPS). Using the median keeps a single hitch from skewing it; the slowest 5% are in the tooltip. This is submission pacing only, not display latency and not input latency.
- **1% Low**: take the slowest 1% of frames by frame time in the last 10 seconds (rounded up, at least one frame), average their frame times and invert the result. Same definition as CapFrameX / MSI Afterburner. Fewer than 100 frames: no value.
- **FPS**: the total presented frame rate with frame generation on, equal to the real frame rate times the generation multiplier. The multiplier may be fractional. DLSS, XeSS and FSR frame generation are all supported; the signals below are tried in order. With frame generation off or undetected, the whole item hides.
  - Frame type marker: PresentMon tags frames for some implementations (XeSS, driver-level AMD AFMF and so on), and the app counts the tags. That is the most reliable path. Whether FSR frame generation carries such a tag depends on the game, driver and PresentMon version; without it the next signal is tried.
  - Reflex / PCL marker: DLSS games send Reflex markers only for frames they render, so the app subtracts the marked rows from the total present rows to get the generated count. Capture uses `--track_pc_latency` to read those markers; AMD cards have no such path.
  - Frame-spacing bimodal test: when generated frames follow real ones immediately, consecutive intervals alternate short and long. Intervals under 4 ms are treated as the paired generated submit, and the long intervals count real frames. FSR frame generation without a frame-type tag (such as FSR 3.x in-game) mainly relies on this.
  - `PresentId` delta fallback: older setups did not put generated frames on capture rows, so consecutive PresentId deltas gave the multiplier. That stopped holding in late 2026 when generated frames began taking their own rows with a delta of 1, so the detector adapts across the signals above instead. A multiplier between 1.5 and 6.5 counts as detected, and two consecutive snapshots with close values must agree before the item appears.
- **Uptime**: time since the capture target process started, read from its PID the same way Task Manager does, formatted `HH:mm:ss`. Hours are not taken modulo 24: a day and two hours reads `26:05:09`. The timer keeps running in the background; when the capture target switches (including desktop monitoring switching to the foreground program), the item shows that process's own uptime.
- **当前时间 (time)**: 24-hour `HH:mm:ss`, with a "当前时间" prefix on the overlay by default. Click the name bubble in the settings window to rename it or restore the default.
- **显存使用率 (VRAM usage)**: `\GPU Adapter Memory(*)\Dedicated Usage` matched to the right adapter by LUID, same as Task Manager. On multi-GPU systems the adapter with the largest physical VRAM is used; there is no per-GPU switching.
- **GPU使用率 (GPU usage)**: the busiest engine from `\GPU Engine`, the same source Task Manager uses.
- **CPU温度 (CPU temp)**: when the optional PawnIO temperature component is installed and readable, the app prefers the embedded AMDFamily17 (AMD Zen1–Zen5) or IntelMSR (Intel Core) module and reads the SMN / MSR registers directly. If the component is missing, unreadable, or stuck on a constant value while the other source keeps moving, it falls back to the firmware ACPI thermal zone. ACPI needs no driver and no admin rights, but plenty of boards only report a fixed placeholder. Installing the temperature component is opt-in: the app opens the official signed installer (about 3.3 MB, requires admin consent). The PawnIO driver itself is not distributed here, and skipping the component does not affect other metrics. PawnIO devices are accessible only to SYSTEM and Administrators, so reading them needs admin rights.
- **GPU温度 (GPU temp)**: WDDM adapter performance data, no driver and no admin needed, works on NVIDIA and AMD alike. NVML is used as a fallback when unavailable.
- **CPU功耗 (CPU power)**: CPU package power, smoothed over about a second. On Windows 11 it uses the built-in energy meter to read the RAPL package counter, which works on both Intel and AMD without a driver or admin rights. If that fails it falls back to PawnIO's IntelMSR module (`0x606` energy unit, `0x611` package counter), which is Intel Core only and needs admin rights plus the optional PawnIO component shared with CPU温度. The item hides when neither path works.
- **GPU功耗 (GPU power)**: whole-board power in real time. NVIDIA uses the driver's `nvml.dll` (`nvmlDeviceGetPowerUsage`, milliwatts converted to watts); AMD uses `atiadlxx.dll` via ADL (`ADL2_Overdrive6_CurrentPower_Get`, a 1/256-watt fixed-point value). Neither needs admin rights, but the matching vendor driver must be installed. Intel cards cannot be read and the item hides.

## Average metrics

Averages in 日历总览, day detail, 游戏统计 and 游戏档案 are weighted by sample interval; unreadable values are omitted. The UI labels them 平均真实帧, 平均 1% Low, 平均帧时, 平均CPU使用率, 平均GPU使用率, 平均CPU功耗 and 平均GPU功耗.

## Estimated energy

A session's estimated energy is `(average CPU power + average GPU power) × duration`, using the averages recorded during that session:

- If only CPU or only GPU power is available, only that side is counted, which underestimates the result. With neither available the item hides instead of showing zero.
- Totals (本月概览 in 日历总览, 游戏统计, 游戏档案, day detail) add up each session's share of the selected range or day, so a session crossing the boundary only counts the part inside.
- Below 999.5 Wh the value is shown as a whole number of Wh; from 999.5 Wh it is shown in kWh with two decimals.
- It is only an estimate from average power times duration. Monitors, motherboard, RAM, fans and peripherals are not included, and it is not a utility-meter measurement.
