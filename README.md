# Terra MCP Bridge

A lightweight, loopback-only **tModLoader** bridge mod that connects a live Terraria session to [`terra-mcp`](https://github.com/steveharianto/terra-mcp).

## Security Model

- Listens strictly on `http://127.0.0.1:<port>/` (ports `7778`–`7788`). Never binds to external interfaces.
- Generates a random 256-bit per-session token on world load and writes connection metadata to:
  ```
  %LOCALAPPDATA%\terra-mcp\bridge.json
  ```
- Every HTTP request must supply the matching `X-Terra-Token` header (constant-time check).
- Automatically stops the listener and deletes `bridge.json` (only if the PID matches) on world unload or mod unload.
- All game-state reads and edits execute on Terraria's main thread via `Main.QueueMainThreadAction` and `ModSystem.PostUpdateEverything` so calls remain responsive while the game window is unfocused.

## Endpoints

### Phase 1 — Read & Undo
| Method | Path | Description |
|--------|------|-------------|
| `GET` | `/ping` | World info, player name, mod version, undo stack count |
| `GET` | `/player/state` | Live stats, damage/crit multipliers, buffs, biomes, world time, active bosses |
| `GET` | `/player/inventory?includeBanks=true` | Hotbar, main inventory, coins, ammo, armor, accessories, misc equips, and all 4 personal banks |
| `POST` | `/world/inspect` | Inspect a live tile rectangle (relative to player or absolute) with counts, top tiles, and ASCII preview |
| `POST` | `/world/undo` | Pop and restore the last in-memory tile snapshot |

### Phase 2 — Live Building (Relative to Player + Modded Tiles + Undo)
All Phase 2 endpoints protect chests/dressers/tile entities by default and snapshot the edited area to the in-memory undo stack before modifying tiles.

| Method | Path | Description |
|--------|------|-------------|
| `POST` | `/world/clear` | Excavate a rectangle (defaults to centered above player's feet) |
| `POST` | `/world/place-tile` | Place vanilla or modded (`ModName:TileName`) tiles, walls, or liquids |
| `POST` | `/world/build-arena` | Build a boss arena with spaced platforms, optional border, campfires, Bast statues, Heart Lanterns, Stars in a Bottle, torches, and Sunflowers |
| `POST` | `/world/build-skybridge` | Build an Asphalt, Platform, or custom/modded skybridge with cleared headroom and optional buffs |
| `POST` | `/world/dig-hellevator` | Dig a lined shaft to the Underworld with optional torches and rope |
| `POST` | `/world/build-npc-houses` | Build adjacent valid Terraria NPC houses with doors, work benches, chairs, and torches |

### Phase 3 — Live Inventory, Teleport & World Control
| Method | Path | Description |
|--------|------|-------------|
| `POST` | `/player/give` | Give vanilla or modded items (by name, ID, or `ModName:ItemName`) with optional prefix and auto stack splitting |
| `POST` | `/player/remove` | Remove items from inventory (or banks) by item name/ID or specific slot |
| `POST` | `/player/teleport` | Teleport to `spawn`, `dungeon`, `underworld`, `left_ocean`, `right_ocean`, or tile `(x, y)` (zero fall damage) |
| `POST` | `/world/control` | Set time/day/night, rain, blood moon, eclipse, heal player (clearing debuffs only), clear enemies, or spawn NPCs/bosses |

### v0.4.0 — Real-Time AI Gameplay Engine
| Method | Path | Description |
|--------|------|-------------|
| `GET` | `/ai/observe` | Single compact AI state snapshot: player physics/stats, held item, hotbar, equipped (incl. modded accessory slots), buffs, enemies, projectiles, loot, town NPCs, chests, crafting stations, autopilot state, and ASCII tactical map |
| `GET` | `/ai/map` | Downsampled full-world or zoomed-region ASCII map with landmarks (`P`, `S`, `X`, `B`, `T`) and optional fog-of-war |
| `GET` | `/ai/skills` | Lists built-in skills (`quick_heal`, `quick_buff`, `dash_left`, `set_bonus`, etc.) plus all registered modded & vanilla keybinds |
| `POST` | `/ai/act` | Persistent 60-FPS control (move, jump, fly, drop, dash, virtual aim w/ velocity lead, attack, alt-attack, mine, interact, skills, modded keybinds, auto-dodge, auto-heal) with optional background `waitMs` + `observeAfter` |
| `POST` | `/ai/sequence` | Timed 60-FPS action choreography/macro timeline (`steps` with `atMs`, optional `ifHpBelow`, `loop`, `loopCount`, `totalDurationMs`) executing seamlessly between LLM turns |
| `POST` | `/ai/navigate` | Autonomous 60-FPS goals (`to_tile`, `to_npc`, `to_item`, `kite_boss`, `explore`, `stop`) with optional `waitMs` + `observeAfter` |
| `POST` | `/player/inventory/manage` | Unified inventory, equipment & chest manager (`select_slot`, `move`, `equip` incl. modded accessory slots, `unequip`, `switch_loadout`, `use_item`, `quick_stack`, `trash`, `open_chest`, `close_chest`, `read_chest`, `loot_all`, `deposit_all`) |
| `GET` | `/ai/recipes` | List vanilla & modded recipes using live nearby crafting stations, liquids, and inventory (`query`, `craftableOnly`, `limit`) |
| `POST` | `/ai/craft` | Craft any vanilla or modded recipe live in-game with real ingredient consumption |

## Sync & Build

1. Sync this repository into your tModLoader `ModSources` directory:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\scripts\sync-mod.ps1
   ```
2. Build **Terra MCP Bridge** either:
   - Via tModLoader in-game: **Workshop → Develop Mods → Build + Reload**, or
   - Headlessly from your tModLoader install directory:
     ```powershell
     .\dotnet\dotnet.exe .\tModLoader.dll -server -build "$env:USERPROFILE\Documents\My Games\Terraria\tModLoader\ModSources\TerraMcpBridge"
     ```
3. Enable **Terra MCP Bridge** in tModLoader and load a world. You will see a subtle chat confirmation:
   `[TerraMcpBridge] Live bridge active (http://127.0.0.1:7778)`

## License

MIT
