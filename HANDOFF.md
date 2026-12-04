# Rose Online Tool — Engineering Handoff

- **Workspace**: `J:\Rose Online\Rose Online Tool`
- **Repository**: https://github.com/CrowSerainance/rose-online-bot.git (`main`)
- **Executable**: `dist\RoseOnlineTool.exe` (single-file x64 `.NET 9` / `net9.0-windows10.0.19041.0`)
- **Build Command**: `.\build-exe.ps1`

---

## 1. What We Consolidated & Built

Merged and modernized two legacy Rose Online bot archives (`WineBotRose-main.zip` + `RoseOnlineBot-master.zip`) into a single standalone desktop program:

| Area | Improvement Delivered | Key File(s) |
|---|---|---|
| **Standalone `.exe` Packaging** | Single-file x64 Windows executable embedding all 13 curated JSON catalogs (Monsters, Skills, 11 item categories), `offsets.json`, and transparent multi-res Rose Online `.ico`/logo assets. Supports external `Data/` overrides without rebuilding. | `src/RoseOnlineTool.App/RoseOnlineTool.App.csproj`, `build-exe.ps1`, `Assets/` |
| **Intuitive Two-Window UI** | Separated everyday controls into a clean **Quick Actions** main window (`MainForm`) and moved all technical tools (15-signature AOB scanner, raw telemetry, `offsets.json`, DLL injector, Named Pipe packet bridge, Shop Price Scanner `0x7C4`, STB parser, Remote Web UI `:2458`, full debug log) into a separate **Advanced / Technical** window (`AdvancedWindow`). | `src/RoseOnlineTool.App/MainForm.cs`, `src/RoseOnlineTool.App/AdvancedWindow.cs` |
| **Patch-Independent HUD Vision** | Added `PrintWindow` client capture + red/blue HUD bar scanning for **Live Monster HP %** and **Player HP/MP %**, plus built-in Windows OCR (`Windows.Media.Ocr`) to read the targeted monster's name without depending on shifted 2023 memory offsets. | `src/RoseOnlineTool.Core/Vision/ScreenVisionReader.cs` |
| **Strict Target List (Whitelist) Gate** | Monsters added to **Target List** in the **Monsters & Skills** tab (e.g. `[12] (4) Choropy (Basic)` → `"Choropy"`) are actively fuzzy-matched against OCR. **Live Monster HP** scanning + **Attack Key** + **Skills** only engage whitelisted monsters with `HP > 0%`. | `src/RoseOnlineTool.Core/Engine/SimpleActionRunner.cs` |
| **Target-Lock Debounce (No Target Jumping)** | Once locked onto a whitelisted monster, `TargetKey` (`Tab`) is never pressed during combat, and **3 consecutive empty/0% HP bar reads** (~750ms confirmation) are required before declaring a kill so 1-frame DirectX/HUD flickers never break target lock. Stuck timeout raised to `15s` to allow approach walking. | `src/RoseOnlineTool.Core/Engine/SimpleActionRunner.cs` |
| **Dedicated Post-Kill Ground Loot Sweep** | After death confirmation, waits `650ms` (`LootDropDelayMs`) for drops to finish spawning onto the ground, then executes an uninterrupted `5x` (`380ms` apart) ground loot sweep + `350ms` settle delay before ever allowing `TargetKey` to scan for the next monster. | `src/RoseOnlineTool.Core/Engine/SimpleActionRunner.cs` |
| **5–20 Radius Circle Roaming** | Added a **Circle Roam** toggle + **Radius (`5–20`)** slider in **Quick Actions**. Orbits smoothly in 45° steps around the starting anchor `(0, 0)` using normalized background click-to-move (`SendClickNormalized`) without drifting away from the hunting spot. | `src/RoseOnlineTool.Core/Actions/WindowInputBackend.cs`, `src/RoseOnlineTool.Core/Engine/SimpleActionRunner.cs` |
| **`Alt+` & Modifier Hotkeys** | Added `Alt+1`–`Alt+0` and `Alt+F1`–`Alt+F12` to all hotkey dropdowns using proper Win32 `WM_SYSKEYDOWN`/`WM_SYSKEYUP` (`VK_MENU` + context bit 29), plus `Ctrl+` and `Shift+` parsing. | `src/RoseOnlineTool.Core/Actions/WindowInputBackend.cs` |
| **Consolidated Core Engines** | Fixed chunk-boundary & odd-length pattern scanner bugs, FNV-1a 64-bit external inventory hash traversal, 42-opcode Rose Online packet builder/parser, `StbReader` Drink typo, `HealerHunt` revive bug (`Hp <= 0`), and upgraded Bellman-Ford to weighted Dijkstra. | `src/RoseOnlineTool.Core/` |

---

## 2. Known Limitations & Recommended Next Steps

1. **Live HUD Region Calibration Dialog**:
   - `ScreenVisionReader.Regions` currently uses normalized default regions for `ROSE Online (Early Access)` (`TargetFrame: 0.35..0.65 x 0.005..0.115`, `PlayerFrame: 0.005..0.255 x 0.005..0.145`).
   - **Next step**: If the user has moved their Target Frame or Player Frame, add a visual **"Draw/Calibrate HUD Box"** preview overlay in `MainForm` / `AdvancedWindow` so they can drag-select the exact monster HP bar and name strip on a live capture and save it to `rose-setup.json`.
2. **Optional Foreground `SendInput` Fallback**:
   - `WindowInputBackend` currently uses background `PostMessage`. If a specific Rose Online build or anti-cheat ignores background `WM_SYSKEYDOWN` for `Alt+1`/`Alt+2` or background clicks, add a toggleable **"Use Foreground SendInput"** option.
3. **2026 `trose.exe` Memory Offsets (Optional Advanced Mode)**:
   - Only `3/15` legacy 2023 AOB signatures match the current `ROSE Online (Early Access)` binary (`Wine_GameBase`, `Wine_UseItem`, `Wine_AttackWithSkill`), and player HP/MP struct offsets have shifted.
   - **Next step**: Use Cheat Engine / x64dbg on the current `trose.exe` build to update `Data/offsets.json` if direct memory-based entity/drop reading is desired alongside HUD Vision mode.
4. **Loot-Walk Verification**:
   - If drops fall slightly out of pickup range when ranged skills kill a monster, increasing `LootPressCount` (up to `10x`) or `LootIntervalMs` gives the character extra time to walk over and finish picking up all items before targeting resumes.
