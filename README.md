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
