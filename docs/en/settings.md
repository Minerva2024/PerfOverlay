# Settings and overlay behavior

> HUDNote v3.6.0 docs. Back to [README](../../README.en.md).

## Three tabs

The title bar of the settings window holds three tabs: 监控设置 | 日历总览 | 游戏档案. The window starts at 960×764, can be dragged larger, and cannot shrink below that size. 监控设置 is the original settings panel with four cards: display items, appearance, behavior and frame capture. The other two tabs show the usage records, described under "日历总览" and "游戏档案" below.

## Overlay and groups

The overlay is split into four groups: Frame rate, CPU, GPU and Other, with those names shown by default. In horizontal layout a vertical bar separates the groups; in vertical layout each group title gets its own row. If a group has no checked item, the whole group hides along with its title.

## Display items

Display items live in 监控设置 → 显示项目, split into the same four sections, with memory usage placed in the CPU group. Click a group pill to rename the group; an empty name restores the default. A small eye toggle to the right of the group title hides only that group's title on the overlay when crossed out, while its items, and the separator between groups, stay as they are. Items inside a group can be dragged as a block to reorder (left column top to bottom, then the right column). They cannot move to another group, and the four groups keep their fixed order. Each item shows its name once. The switch, name, ⓘ hint and eye icon each sit in a fixed column, so rows line up across both columns. Click the name to rename the item on the overlay or restore its default; long names are cut off with an ellipsis.

Each item has a small eye toggle on the right. When open (accent color), the overlay shows that item's label prefix; when crossed out (gray), only the value remains and the line gets more compact. Custom names are kept and come back when the eye opens again.

The 真实帧 and FPS checkboxes each have an ⓘ icon explaining how they are calculated: 真实帧 comes from the Present layer and is the rate the game actually submits; FPS is the total presented frame rate with DLSS Frame Generation on, equal to the real frame rate times the generation multiplier. With frame generation off, both show the same number.

## Overlay interaction and tray

The overlay is display-only. It is always click-through and ignores mouse input: no dragging, no double-click, no context menu. Position is limited to three presets (top-left, top-center, top-right), all anchored to the top edge. Show/hide and exit are in the tray icon's context menu; the control panel also opens from the tray, by double-clicking the icon or choosing "控制面板" in that menu.

The tray menu holds the control panel, grab logs, show/hide overlay, the startup toggle and exit. You cannot turn off the tray icon while the overlay is hidden; the two never go off together.

## Appearance

Appearance options under 监控设置 → 外观: theme (Light / Dark / Follow system, applied instantly), font size (S / M / L), opacity 30–100%, text color (white / yellow / cyan / green / orange / near-black), text outline, refresh interval (0.25 / 0.5 / 1 / 2 s), horizontal or vertical layout, and which monitor to follow on multi-monitor setups.

## Behavior

The Behavior card has four switches: 开机自动启动, 显示托盘图标, 跟随采集目标 (on by default) and 监控桌面程序 (off by default), followed by overlay position, the whitelist hotkey and adding or managing whitelist programs. The whitelist is always on in HUDNote and has no off switch. 监控桌面程序 only takes effect while no whitelisted program is running; desktop programs captured that way are display-only and never recorded. See [Process whitelist and capture target](whitelist.md) for details.

## 日历总览 (calendar overview)

The left side is a monthly heat map: one cell per day, weeks starting Monday. Darker cells mean more total time that day, today has an accent border, and hovering shows the date, total time, run count and the games played. The `« ‹ 年 月 › »` buttons at the top right move by month or year, and the legend along the bottom runs from 少 to 多 in four steps. The heat map shows one calendar month at a time.

Above it, "次数口径" switches between 按开始日 and 按活跃日. Clicking any day switches the right side to that day's detail ("M 月 D 日明细").

The top-right card is "本月概览": total time this month, run count, active days and estimated energy, in that order. Its bottom row holds "记录保留" and "清空记录":

- 记录保留 offers 6 / 12 / 24 months or 不限 (default), counted in calendar months including the current one. Choosing a limited value immediately removes closed sessions that started before the window, and each later launch prunes again. The check uses the session's start time and removes the whole session (a session crossing the cutoff is not trimmed by day); records without a parseable start time are kept.
- 清空记录 needs two clicks: the button changes to "确认清空？" and a second click within 3.5 seconds clears the saved records. Ongoing capture and the current session are not interrupted, and that session is still recorded when it ends.

Below it, "游戏统计" groups by game for the selected range and lists total time, run count, average metrics and estimated energy. Ranges are 本月 / 近 3 月 / 今年 / 全部 (近 3 月 = the selected month and the two before it; 今年 = the whole selected year). At most 6 games are listed, longest time first; the rest are summarized as "另有 N 个游戏未显示".

Day detail: the right side is titled "M 月 D 日明细" and starts with the day's session count, total time and estimated energy (when power data exists). Each session card shows the game, start and end time, that day's share of the duration, average metrics and the session's estimated energy. Only the latest 6 sessions are listed, with a note for the rest; "返回月度" goes back to the monthly view. A session crossing midnight appears once on each day it touches, with that day's share.

日历总览 counts finished sessions only: a game still running enters the ledger after it exits. The ledger itself only has data from v3.0.0 onward. All summary and per-session figures are weighted by sample interval and labelled 平均真实帧 / 平均 1% Low / 平均帧时 / 平均CPU使用率 / 平均GPU使用率 / 平均CPU功耗 / 平均GPU功耗; unreadable values are omitted. See [Metric definitions](metrics.md).

## 游戏档案 (game archive)

The left column, "游戏列表", lists every recorded game by total time, longest first, 8 per page with paging. The footer reads "共 N 款 · 累计 X". Each game shows the real icon from its exe (28×28, cached in memory); if the exe is missing or the icon cannot be read, a first-letter badge is used instead.

The right column shows the selected game:

- Overview: total time, run count, active days and estimated energy, with two lines of average metrics below: 平均真实帧, 平均 1% Low, 平均帧时, then 平均CPU使用率, 平均GPU使用率, 平均CPU功耗 and 平均GPU功耗.
- That game's own monthly calendar, with month arrows; cell depth is that game's time on that day.
- Monthly trend for the last 6 months: one row per month with a time bar and "time · runs"; months without records read "没有记录".
- Recent sessions: this game's closed sessions, 4 per page, showing date, start and end time, full session duration, average metrics and estimated energy.

The archive covers finished sessions only; active days are counted after splitting sessions by date.

If a game is moved to another folder or drive, the old and new paths are tracked as two separate games. The "合并到…" button at the top right of the overview opens a target picker where each candidate shows its program icon (a first-letter badge when unavailable). Pick a target, check the two paths, session counts, time and run counts, then confirm to rewrite the current game's finished sessions to the target path. Duration, run counts and averages stay the same. Before writing, `usage.json` is backed up next to itself as `usage.json.bak-<timestamp>`. Both games must carry an exe path, and the merge is refused while the current game is still being recorded.

## Grabbing logs (feedback pack)

When reporting a problem, click "抓取日志" in the About window or the same item in the tray menu. The app packs the recent run logs (`hudnote-error`, `hudnote-frames`, `hudnote-handles` and their rotated files in `%TEMP%`), existing diagnostic reports from the temp folder, a copy of the settings file and an environment summary into `HUDNote-反馈包-v3.6.0-<time>.zip` right next to the exe; if the program folder is not writable it falls back to the desktop and says so in the prompt. The dialog shows the full path and offers to open the containing folder with the zip selected.

The environment summary lists the app version, system version, CPU / memory / GPU and driver, monitors, admin and capture permissions, and the current capture state (whether frame capture is running, the capture target, whether the whitelist is allowing capture). The pack never includes the play ledger `usage.json` / `usage.open.json`; logs and settings may contain program paths and process names, so open the pack and check before sending.

## Color thresholds

Values turn red at temperatures ≥ 80 °C or memory / VRAM usage ≥ 90%, and go back to normal once they drop.
