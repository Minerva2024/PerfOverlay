# Process whitelist and capture target

> HUDNote v3.5.0 docs. Back to [README](../../README.en.md).

In HUDNote the whitelist is always on and has no off switch. It starts empty, and an empty whitelist means no capture, no overlay and no records, so first add programs under "监控设置 → 行为 → 白名单程序". The old `WhitelistEnabled` field has been removed; if it is still present in a config file it is ignored.

To add programs, click "添加白名单程序", tick running programs and confirm. Programs already on the list are greyed out. Click "管理白名单程序" to review the list: entries are sorted alphabetically and can be removed one at a time. The list is always sorted alphabetically and de-duplicated.

Hotkey: click "白名单快捷键" and press a combination that includes Ctrl, Alt or Shift. A bare Win key is not accepted, Esc cancels and Backspace clears. Pressing it adds the foreground program to the whitelist, or removes it if it is already listed. A program added while running starts being captured and recorded as a game right away. The result is saved to the config and reported in a tray balloon. If the foreground window is HUDNote itself or cannot be identified, only a notice is shown and nothing changes.

Matching is by process name: `game` and `game.exe` are equivalent, case does not matter, and the config accepts commas, semicolons or spaces, including Chinese punctuation.

## Desktop monitoring

The "监控桌面程序" switch on the Behavior card is off by default. When on, it only applies while no whitelisted program is running: any foreground program, browsers and the desktop included, is then captured and shown on the overlay, with follow capture target positioning against the current foreground program. Those desktop programs are display-only; they are not written to `usage.json` and do not appear in 日历总览 or 游戏档案. As soon as a whitelisted program runs, the app returns to whitelist mode and desktop programs are no longer captured.

## Several programs and background capture

Several whitelisted programs can run and be captured at the same time, each with its own timer. A whitelisted window keeps being captured and timed after it goes to the background. When the foreground program is not on the whitelist, the overlay hides but background capture continues. Frame capture (PresentMon) pauses only when no whitelisted program is running and desktop monitoring is not active. System metrics (CPU usage, memory usage, VRAM usage, GPU usage, temperature) are not subject to the whitelist and keep sampling.

## Follow capture target

"Follow capture target" is on by default. It pins the overlay inside the client area of the window being captured, at top-left, top-center or top-right relative to that client area. It works only while frame capture is ready; without a frame-rate item enabled, without elevation, or with PresentMon not running, the overlay falls back to a screen position. The overlay hides while the target is covered (not in the foreground), minimized, smaller than the overlay, or closed, and comes back when the target does. Opening the settings window or using the tray does not count as leaving the target.

## Frame capture

The "帧数采集" card on the 监控设置 tab shows the current target and state. If something is off, click "恢复" (recover) to stop the current capture, clean up leftover ETW sessions and start PresentMon again.
