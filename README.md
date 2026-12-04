# Rose Online Tool — Analysis, Extrapolation & Consolidation Report

This directory (`J:\Rose Online\Rose Online Tool`) consolidates and modernizes two complementary Rose Online automation codebases into a single, buildable **.NET 9 (x64 Windows)** solution (`RoseOnlineTool.sln`):

1. **`WineBotRose-main.zip`** — Internal CLR-injected bot (`ClrBootstrap.dll` -> .NET Framework `CodeInject.dll`) + ASP.NET Core Web Menu + 13 curated JSON game databases.
2. **`RoseOnlineBot-master.zip`** — External .NET 7 WinForms bot (`GameOffsets` + `RoseOnlineBot`) with chunked parallel pattern scanning, packet-level protocol builder/sniffer, FNV-1a inventory traversal, animation-aware combat, and `.STB` binary table parsing.

---

## 1. Side-by-Side Architecture Comparison

| Capability | `WineBotRose` | `RoseOnlineBot` | Consolidated (`RoseOnlineTool`) |
|---|---|---|---|
| **Runtime / SDK** | .NET Framework 4.x + C++ CLR Bootstrap + .NET 6 Web Menu | .NET 7 WinForms (broken external `rBotMagic.dll` dependency) | **.NET 9 x64 (`net9.0-windows`)**, zero external NuGet bloat |
| **Memory & Offsets** | Single-threaded AOB scan + fragile `Addr.txt` vtables | Parallel 84 KB chunked `PatternFinder` (had boundary & odd-length bugs) | **Unified `PatternScanner`** (overlapping 84 KB chunks, fixed matcher, JSON-driven `Data/offsets.json` with all **15** signatures from both repos) |
| **Game Data** | 13 curated JSON catalogs (Monsters, Skills, 11 Item types) | Native binary `LIST_USEITEM.STB` parser (hardcoded user path + Drink typo) | **Both**: O(1) dictionary `GameDatabase` loading all 13 JSONs + fixed generic `StbReader` |
| **Inventory Reading** | In-process `GetInventoryItemDetails` function call | External MSVC `std::unordered_map` **FNV-1a 64-bit** hash lookup | **External FNV-1a 64-bit** `ReadInventory()` across Equipment/Consumables/Materials |
| **Protocol / Actions** | Direct in-process function delegates (`Attack`, `CastSpell`, `MoveTo`, `PickUp`, `UseItem`) | Complete Rose Online packet protocol (`0x79a`, `0x798`, `0x7b3`, `0x7b2`, `0x7a7`, `0x7a3`, `0x782`, `0x7c4`) + Named Pipe sniffer | **Unified `IGameActionBackend`** + `PacketBuilder` / `PacketParser` (42 opcodes) + async `NamedPipePacketBridge` + preserved `Native/ClrBootstrap` for optional in-process mode |
| **Combat & FSM** | Clean FSM (`STANDBY`/`HUNT`/`PICK`), buff checking, mob whitelist, `HealerHunt` (had `Hp < 0` revive bug & field shadowing) | Animation-aware combat (`Stand`/`Run`/`Sit`/`ExecutingSkill`), stuck-target skip, AOE safety cap, sit-to-rest HP, aggro tracking (`0x799`) | **Merged `BotEngine`** combining FSM, buff maintenance, healer/revive (`Hp <= 0`), animation-aware stuck detection, AOE safety cap, aggro priority, and sit-to-rest |
| **Loot Filtering** | Quick category filter + Advanced item-ID whitelist | Owner/Party DBId check from `0x7a6` drop packet (no category/ID filter) | **`ProfileLootFilter`**: Owner/party check + Zulie auto-pickup + Quick categories + Advanced item-ID whitelist |
| **Navigation** | Unweighted `O(V*E)` Bellman-Ford graph search | Live XML Waypoint Recorder | **Weighted Dijkstra `Pathfinder`** + JSON `WaypointRecorder` + `FollowModule` & `BackToCenterModule` |
| **Remote Control** | Separate WebSocketSharp server + ASP.NET Core MVC project | None | **Self-hosted `RemoteControlServer`** (`http://localhost:2458/` HTML + JSON API) |
| **Extras** | Multi-client support, Profile save/load | NoClip patch, Personal Shop price scanner (`0x7c4`), Quest progress reader | **All included** (NoClip toggle, Shop Scanner tab with CSV export, JSON Profile save/load) |

---

## 2. Critical Bugs & Tech Debt Fixed During Consolidation

1. **Missing external dependency (`RoseOnlineBot`)**: Removed hardcoded `C:\develop\rBotMagic\x64\Debug\rBotMagic.dll` and `C:\Users\Rainson\Downloads\...\LIST_USEITEM.STB`. Replaced with clean runtime file pickers and decoupled `IGameActionBackend` + `NamedPipePacketBridge`.
2. **Pattern scanner bugs (`RoseOnlineBot` & `WineBotRose`)**:
   - Fixed chunk boundary misses by overlapping chunks by `maxPatternLen`.
   - Fixed `PatternFinder.cs` odd-length middle-byte check bug.
   - Eliminated `NullReferenceException` crashes when a signature is outdated—all 15 signatures report individually in the Diagnostics grid.
3. **`HealerHunt` bugs (`WineBotRose`)**: Fixed revive condition (`Hp < 0` -> `Hp <= 0`) and removed shadowed base fields.
4. **`MetaDataReader` bug (`RoseOnlineBot`)**: Fixed `Drink` classification (`type == 311` -> `type == 312` with `stat == 17`).
5. **`ItemExecutor` cooldown bug (`WineBotRose`)**: Replaced `Stopwatch.Elapsed.Seconds` (which wraps at 60s) with `DateTime.UtcNow` elapsed `TotalSeconds`.
6. **O(N) lookup overhead (`WineBotRose`)**: Replaced repeated `FirstOrDefault` scans over 40,000+ skill/item entries with O(1) `Dictionary<int, CatalogEntry>` lookups.

---

## 3. Project Layout

```text
J:\Rose Online\Rose Online Tool\
├── RoseOnlineTool.sln
├── CONSOLIDATION_ANALYSIS.md
├── Data\
│   ├── offsets.json                 # All 15 consolidated AOB signatures + struct offsets
│   └── *.json (13 files)            # Monsters, Skills, Weapons, Armor, Usables, Gems, Materials, Mounts
├── Native\
│   └── ClrBootstrap\                # Preserved C++ CLR host DLL source for optional in-process injection
├── Profiles\                        # Saved JSON hunting & waypoint profiles
└── src\
    ├── RoseOnlineTool.Core\         # Offsets, Memory, Protocol, Data (JSON+STB), Models, Actions, Engine, Web
    └── RoseOnlineTool.App\          # Dark-themed .NET 9 WinForms desktop dashboard
```

---

## 4. Running the Standalone `.exe` or Rebuilding

### Option A — Download & Run Directly
Download and run **[`dist/RoseOnlineTool.exe`](dist/RoseOnlineTool.exe)** (x64 Windows, requires [.NET 9 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/9.0)).
- All **13 game JSON catalogs**, `offsets.json`, and Rose Online icon/logo assets are **embedded directly inside the single `.exe`** (no extra folders required).
- To override offsets or catalogs without rebuilding, place a `Data/` folder next to `RoseOnlineTool.exe`.
- Run as **Administrator** when attaching to `trose.exe`.

### Option B — Rebuild the Single-File `.exe` from Source

```powershell
cd "J:\Rose Online\Rose Online Tool"
.\build-exe.ps1
```
