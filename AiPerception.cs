#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Default;

namespace TerraMcpBridge;

public static class AiPerception
{
    public static readonly string[] BuiltInSkills =
    {
        "quick_heal",
        "quick_mana",
        "quick_buff",
        "quick_mount",
        "quick_grapple",
        "dash_left",
        "dash_right",
        "set_bonus",
        "quick_stack",
    };

    public static ApiResult HandleObserve(int visionW, int visionH, int entityRadius)
    {
        var data = BuildObservationData(visionW, visionH, entityRadius);
        return data != null
            ? new ApiResult(200, data)
            : new ApiResult(409, new { error = "No active local player in this session." });
    }

    public static object? BuildObservationData(int visionW, int visionH, int entityRadius)
    {
        if (Main.dedServ || Main.LocalPlayer == null || !Main.LocalPlayer.active)
            return null;

        visionW = Math.Clamp(visionW, 11, 100);
        visionH = Math.Clamp(visionH, 9, 60);
        entityRadius = Math.Clamp(entityRadius, 15, 160);
        float radiusPx = entityRadius * 16f;

        Player p = Main.LocalPlayer;
        int pTileX = (int)(p.Center.X / 16f);
        int pTileY = (int)(p.Bottom.Y / 16f);

        int potionSicknessIdx = p.FindBuffIndex(BuffID.PotionSickness);
        int manaSicknessIdx = p.FindBuffIndex(BuffID.ManaSickness);

        Item held = p.HeldItem;
        object? heldObj = (held == null || held.IsAir) ? null : new
        {
            slot = p.selectedItem,
            name = held.Name,
            internalId = PlayerAndWorldActions.FormatItemInternalId(held.type),
            damage = held.damage,
            useTime = held.useTime,
            autoReuse = held.autoReuse,
            pick = held.pick,
            axe = held.axe * 5,
            hammer = held.hammer,
            shoot = held.shoot,
            shootSpeed = Math.Round(held.shootSpeed, 1),
            mana = held.mana,
            consumable = held.consumable,
        };

        var hotbar = new List<object>();
        for (int i = 0; i < 10; i++)
        {
            Item it = p.inventory[i];
            if (it == null || it.IsAir) continue;
            hotbar.Add(new
            {
                slot = i,
                name = it.Name,
                stack = it.stack,
                damage = it.damage,
                pick = it.pick,
                axe = it.axe * 5,
                hammer = it.hammer,
                healLife = it.healLife,
            });
        }

        // Equipment including modded accessory slots (e.g. Calamity Wing Slot)
        var armor = SerializeEquipCompact(p.armor, 0, 3);
        var accessories = SerializeEquipCompact(p.armor, 3, 7);
        var misc = SerializeEquipCompact(p.miscEquips, 0, 5);
        var modAccessories = new List<object>();
        if (p.TryGetModPlayer<ModAccessorySlotPlayer>(out var slotPlayer))
        {
            var loader = LoaderManager.Get<AccessorySlotLoader>();
            for (int i = 0; i < slotPlayer.SlotCount; i++)
            {
                ModAccessorySlot slot = loader.Get(i, p);
                if (slot == null) continue;
                Item fi = slot.FunctionalItem;
                modAccessories.Add(new
                {
                    slot = i,
                    name = slot.Name,
                    enabled = slot.IsEnabled(),
                    item = (fi == null || fi.IsAir) ? null : fi.Name,
                });
            }
        }

        var buffs = new List<object>();
        for (int i = 0; i < Player.MaxBuffs; i++)
        {
            int bid = p.buffType[i];
            int btime = p.buffTime[i];
            if (bid > 0 && btime > 0)
            {
                buffs.Add(new
                {
                    id = bid,
                    name = Lang.GetBuffName(bid),
                    secondsLeft = Math.Round(btime / 60.0, 1),
                    isDebuff = Main.debuff[bid],
                });
            }
        }

        // Enemies (all active bosses + nearest 15 hostiles)
        var bossList = new List<(float dist, object obj)>();
        var enemyList = new List<(float dist, object obj)>();
        var townList = new List<(float dist, object obj)>();

        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC n = Main.npc[i];
            if (!n.active) continue;
            float distPx = Vector2.Distance(p.Center, n.Center);
            int ntx = (int)(n.Center.X / 16f);
            int nty = (int)(n.Center.Y / 16f);
            int dx = ntx - pTileX;
            int dy = nty - pTileY;

            if (n.boss)
            {
                bossList.Add((distPx, new
                {
                    whoAmI = i,
                    name = n.FullName,
                    type = n.type,
                    isBoss = true,
                    life = n.life,
                    lifeMax = n.lifeMax,
                    tileX = ntx,
                    tileY = nty,
                    dx,
                    dy,
                    distTiles = Math.Round(distPx / 16f, 1),
                    vx = Math.Round(n.velocity.X, 1),
                    vy = Math.Round(n.velocity.Y, 1),
                    damage = n.damage,
                }));
            }
            else if (n.townNPC)
            {
                if (distPx <= radiusPx)
                {
                    townList.Add((distPx, new
                    {
                        whoAmI = i,
                        name = n.FullName,
                        dx,
                        dy,
                        distTiles = Math.Round(distPx / 16f, 1),
                    }));
                }
            }
            else if (!n.friendly && n.lifeMax > 5 && distPx <= radiusPx)
            {
                enemyList.Add((distPx, new
                {
                    whoAmI = i,
                    name = n.FullName,
                    type = n.type,
                    isBoss = false,
                    life = n.life,
                    lifeMax = n.lifeMax,
                    tileX = ntx,
                    tileY = nty,
                    dx,
                    dy,
                    distTiles = Math.Round(distPx / 16f, 1),
                    vx = Math.Round(n.velocity.X, 1),
                    vy = Math.Round(n.velocity.Y, 1),
                    damage = n.damage,
                }));
            }
        }

        var enemies = bossList.OrderBy(e => e.dist).Select(e => e.obj)
            .Concat(enemyList.OrderBy(e => e.dist).Take(15).Select(e => e.obj))
            .ToList();
        var townNpcs = townList.OrderBy(t => t.dist).Take(8).Select(t => t.obj).ToList();

        // Hostile projectiles
        var hazardList = new List<(float dist, object obj)>();
        for (int i = 0; i < Main.maxProjectiles; i++)
        {
            Projectile proj = Main.projectile[i];
            if (!proj.active || !proj.hostile || proj.damage <= 0) continue;
            float distPx = Vector2.Distance(p.Center, proj.Center);
            if (distPx > radiusPx) continue;
            hazardList.Add((distPx, new
            {
                type = proj.type,
                name = Lang.GetProjectileName(proj.type).Value,
                dx = (int)((proj.Center.X - p.Center.X) / 16f),
                dy = (int)((proj.Center.Y - p.Center.Y) / 16f),
                distTiles = Math.Round(distPx / 16f, 1),
                vx = Math.Round(proj.velocity.X, 1),
                vy = Math.Round(proj.velocity.Y, 1),
                damage = proj.damage,
            }));
        }
        var hazards = hazardList.OrderBy(h => h.dist).Take(12).Select(h => h.obj).ToList();

        // Dropped items
        var itemList = new List<(float dist, object obj)>();
        for (int i = 0; i < Main.maxItems; i++)
        {
            Item it = Main.item[i];
            if (!it.active || it.stack <= 0) continue;
            float distPx = Vector2.Distance(p.Center, it.Center);
            if (distPx > radiusPx) continue;
            itemList.Add((distPx, new
            {
                whoAmI = i,
                name = it.Name,
                stack = it.stack,
                dx = (int)((it.Center.X - p.Center.X) / 16f),
                dy = (int)((it.Center.Y - p.Center.Y) / 16f),
                distTiles = Math.Round(distPx / 16f, 1),
            }));
        }
        var droppedItems = itemList.OrderBy(d => d.dist).Take(12).Select(d => d.obj).ToList();

        // Nearby chests (25 tiles)
        var nearbyChests = new List<object>();
        for (int i = 0; i < Main.maxChests; i++)
        {
            Chest? ch = Main.chest[i];
            if (ch == null) continue;
            int dx = ch.x - pTileX;
            int dy = ch.y - pTileY;
            if (Math.Abs(dx) <= 25 && Math.Abs(dy) <= 25)
            {
                int itemCount = 0;
                for (int s = 0; s < ch.item.Length; s++)
                {
                    if (ch.item[s] != null && !ch.item[s].IsAir) itemCount++;
                }
                nearbyChests.Add(new
                {
                    index = i,
                    name = string.IsNullOrEmpty(ch.name) ? "Chest" : ch.name,
                    tileX = ch.x,
                    tileY = ch.y,
                    dx,
                    dy,
                    itemCount,
                });
            }
        }

        // Open chest contents (if player currently has a chest open)
        object? openChest = null;
        if (p.chest >= 0 && p.chest < Main.maxChests && Main.chest[p.chest] != null)
        {
            Chest oc = Main.chest[p.chest];
            var chestItems = new List<object>();
            for (int s = 0; s < oc.item.Length; s++)
            {
                Item it = oc.item[s];
                if (it == null || it.IsAir) continue;
                chestItems.Add(new
                {
                    slot = s,
                    name = it.Name,
                    internalId = PlayerAndWorldActions.FormatItemInternalId(it.type),
                    stack = it.stack,
                    prefix = it.prefix > 0 && it.prefix < Lang.prefix.Length
                        ? Lang.prefix[it.prefix].Value
                        : (PrefixLoader.GetPrefix(it.prefix)?.DisplayName.Value ?? string.Empty),
                });
            }
            openChest = new
            {
                index = p.chest,
                name = string.IsNullOrEmpty(oc.name) ? "Chest" : oc.name,
                tileX = oc.x,
                tileY = oc.y,
                items = chestItems,
            };
        }

        // Nearby crafting stations (12 tiles)
        var stations = new HashSet<string>();
        int sx0 = Math.Max(0, pTileX - 12);
        int sx1 = Math.Min(Main.maxTilesX - 1, pTileX + 12);
        int sy0 = Math.Max(0, pTileY - 12);
        int sy1 = Math.Min(Main.maxTilesY - 1, pTileY + 12);
        for (int ty = sy0; ty <= sy1; ty++)
        {
            for (int tx = sx0; tx <= sx1; tx++)
            {
                Tile t = Main.tile[tx, ty];
                if (!t.HasTile) continue;
                ushort tt = t.TileType;
                if (IsCraftingStation(tt, out string label))
                    stations.Add(label);
            }
        }

        // Tactical ASCII vision grid
        var vision = BuildTacticalVision(pTileX, pTileY, visionW, visionH);

        return new
        {
            game = new
            {
                tick = Main.GameUpdateCount,
                hasFocus = Main.hasFocus,
                gamePaused = Main.gamePaused,
                isSingleplayer = Main.netMode == NetmodeID.SinglePlayer,
                dayTime = Main.dayTime,
                time = Math.Round(Main.time, 0),
                raining = Main.raining,
                bloodMoon = Main.bloodMoon,
                eclipse = Main.eclipse,
            },
            player = new
            {
                name = p.name,
                tileX = pTileX,
                tileY = pTileY,
                pixelX = Math.Round(p.Center.X, 1),
                pixelY = Math.Round(p.Center.Y, 1),
                vx = Math.Round(p.velocity.X, 2),
                vy = Math.Round(p.velocity.Y, 2),
                facing = p.direction >= 0 ? "right" : "left",
                onGround = Math.Abs(p.velocity.Y) < 0.01f,
                inWater = p.wet,
                dead = p.dead,
                respawnTimer = p.respawnTimer,
                life = p.statLife,
                lifeMax = p.statLifeMax2,
                mana = p.statMana,
                manaMax = p.statManaMax2,
                defense = (int)p.statDefense,
                wingTime = Math.Round(p.wingTime, 1),
                wingTimeMax = p.wingTimeMax,
                potionSicknessSec = potionSicknessIdx >= 0 ? Math.Round(p.buffTime[potionSicknessIdx] / 60.0, 1) : 0,
                manaSicknessSec = manaSicknessIdx >= 0 ? Math.Round(p.buffTime[manaSicknessIdx] / 60.0, 1) : 0,
                immune = p.immune,
                selectedSlot = p.selectedItem,
                loadoutIndex = p.CurrentLoadoutIndex,
                mountActive = p.mount.Active,
            },
            heldItem = heldObj,
            hotbar,
            equipped = new
            {
                armor,
                accessories,
                misc,
                modAccessories,
            },
            buffs,
            autopilot = AiControllerPlayer.State.DescribeStatus(),
            enemies,
            hazards,
            droppedItems,
            townNpcs,
            nearbyChests,
            openChest,
            nearbyStations = stations.OrderBy(s => s).ToList(),
            vision,
        };
    }

    public static ApiResult HandleWorldMap(int? x, int? y, int? width, int? height, int cols, int rows, bool exploredOnly)
    {
        if (Main.dedServ || Main.LocalPlayer == null || !Main.LocalPlayer.active)
            return new ApiResult(409, new { error = "No active local player in this session." });

        cols = Math.Clamp(cols, 20, 160);
        rows = Math.Clamp(rows, 10, 64);

        int x0 = Math.Clamp(x ?? 0, 0, Main.maxTilesX - 1);
        int y0 = Math.Clamp(y ?? 0, 0, Main.maxTilesY - 1);
        int w = Math.Clamp(width ?? (Main.maxTilesX - x0), 1, Main.maxTilesX - x0);
        int h = Math.Clamp(height ?? (Main.maxTilesY - y0), 1, Main.maxTilesY - y0);

        var grid = new char[rows][];
        for (int r = 0; r < rows; r++)
        {
            grid[r] = new char[cols];
            int ty0 = y0 + (int)((long)r * h / rows);
            int ty1 = Math.Max(ty0 + 1, y0 + (int)((long)(r + 1) * h / rows));
            for (int c = 0; c < cols; c++)
            {
                int tx0 = x0 + (int)((long)c * w / cols);
                int tx1 = Math.Max(tx0 + 1, x0 + (int)((long)(c + 1) * w / cols));
                grid[r][c] = SampleCell(tx0, ty0, tx1, ty1, exploredOnly);
            }
        }

        void Plot(int worldX, int worldY, char ch)
        {
            if (worldX < x0 || worldX >= x0 + w || worldY < y0 || worldY >= y0 + h) return;
            int c = Math.Clamp((int)((long)(worldX - x0) * cols / w), 0, cols - 1);
            int r = Math.Clamp((int)((long)(worldY - y0) * rows / h), 0, rows - 1);
            grid[r][c] = ch;
        }

        var townNpcs = new List<object>();
        var activeBosses = new List<object>();
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC n = Main.npc[i];
            if (!n.active) continue;
            int ntx = (int)(n.Center.X / 16f);
            int nty = (int)(n.Center.Y / 16f);
            if (n.townNPC)
            {
                Plot(ntx, nty, 'T');
                townNpcs.Add(new { name = n.FullName, tileX = ntx, tileY = nty });
            }
            else if (n.boss)
            {
                Plot(ntx, nty, 'B');
                activeBosses.Add(new { name = n.FullName, tileX = ntx, tileY = nty, life = n.life, lifeMax = n.lifeMax });
            }
        }

        int pTileX = (int)(Main.LocalPlayer.Center.X / 16f);
        int pTileY = (int)(Main.LocalPlayer.Bottom.Y / 16f);
        Plot(Main.dungeonX, Main.dungeonY, 'X');
        Plot(Main.spawnTileX, Main.spawnTileY, 'S');
        Plot(pTileX, pTileY, 'P');

        var lines = grid.Select(row => new string(row)).ToArray();

        return new ApiResult(200, new
        {
            x = x0,
            y = y0,
            width = w,
            height = h,
            cols,
            rows,
            exploredOnly,
            worldWidth = Main.maxTilesX,
            worldHeight = Main.maxTilesY,
            worldSurface = (int)Main.worldSurface,
            rockLayer = (int)Main.rockLayer,
            underworldLayer = Main.UnderworldLayer,
            player = new { tileX = pTileX, tileY = pTileY },
            spawn = new { tileX = Main.spawnTileX, tileY = Main.spawnTileY },
            dungeon = new { tileX = Main.dungeonX, tileY = Main.dungeonY },
            activeBosses,
            townNpcs,
            legend = "P=player, S=spawn, X=dungeon, B=boss, T=townNPC, L=lava, ~=water, D=dungeonBrick, J=jungle, I=snow, R=evil, H=hallow, #=solid, .=air, ?=unexplored",
            grid = string.Join('\n', lines),
        });
    }

    public static ApiResult HandleListSkills()
    {
        var modKeybinds = new List<string>();
        var vanillaKeybinds = new List<string>();

        foreach (string key in PlayerInput.Triggers.Current.KeyStatus.Keys.OrderBy(k => k))
        {
            if (key.Contains(": "))
                modKeybinds.Add(key);
            else
                vanillaKeybinds.Add(key);
        }

        return new ApiResult(200, new
        {
            builtInSkills = BuiltInSkills,
            modKeybinds,
            vanillaKeybinds,
        });
    }

    private static char SampleCell(int tx0, int ty0, int tx1, int ty1, bool exploredOnly)
    {
        int stepX = Math.Max(1, (tx1 - tx0) / 4);
        int stepY = Math.Max(1, (ty1 - ty0) / 4);
        int sampled = 0;
        int solid = 0;
        int water = 0;
        int lava = 0;
        int dungeon = 0;
        int jungle = 0;
        int snow = 0;
        int evil = 0;
        int hallow = 0;
        int revealed = 0;

        for (int ty = ty0; ty < ty1; ty += stepY)
        {
            for (int tx = tx0; tx < tx1; tx += stepX)
            {
                sampled++;
                if (exploredOnly && !Main.Map.IsRevealed(tx, ty))
                    continue;
                revealed++;

                Tile t = Main.tile[tx, ty];
                if (t.LiquidAmount > 64)
                {
                    if (t.LiquidType == LiquidID.Lava) lava++;
                    else water++;
                }
                if (!t.HasTile) continue;
                ushort type = t.TileType;
                if (Main.tileSolid[type]) solid++;
                if (type is TileID.BlueDungeonBrick or TileID.GreenDungeonBrick or TileID.PinkDungeonBrick) dungeon++;
                else if (type is TileID.Mud or TileID.JungleGrass or TileID.LihzahrdBrick) jungle++;
                else if (type is TileID.SnowBlock or TileID.IceBlock) snow++;
                else if (type is TileID.Ebonstone or TileID.CorruptGrass or TileID.Crimstone or TileID.CrimsonGrass) evil++;
                else if (type is TileID.Pearlstone or TileID.HallowedGrass or TileID.HallowedIce) hallow++;
            }
        }

        if (exploredOnly && revealed == 0) return '?';
        if (sampled == 0) return '.';
        if (lava > 0 && lava >= solid / 2) return 'L';
        if (dungeon > 0) return 'D';
        if (water > solid && water > 0) return '~';
        if (solid == 0) return '.';
        if (evil > solid / 3) return 'R';
        if (hallow > solid / 3) return 'H';
        if (jungle > solid / 3) return 'J';
        if (snow > solid / 3) return 'I';
        return '#';
    }

    private static object BuildTacticalVision(int pTileX, int pTileY, int w, int h)
    {
        int x0 = Math.Clamp(pTileX - w / 2, 0, Math.Max(0, Main.maxTilesX - w));
        int y0 = Math.Clamp(pTileY - h / 2, 0, Math.Max(0, Main.maxTilesY - h));
        int x1 = Math.Min(Main.maxTilesX, x0 + w);
        int y1 = Math.Min(Main.maxTilesY, y0 + h);
        int aw = x1 - x0;
        int ah = y1 - y0;

        var buf = new char[ah][];
        for (int row = 0; row < ah; row++)
        {
            buf[row] = new char[aw];
            int ty = y0 + row;
            for (int col = 0; col < aw; col++)
            {
                int tx = x0 + col;
                Tile t = Main.tile[tx, ty];
                if (t.HasTile)
                {
                    ushort type = t.TileType;
                    if (TileID.Sets.BasicChest[type] || type == TileID.Containers || type == TileID.Containers2)
                        buf[row][col] = 'C';
                    else if (TileID.Sets.Platforms[type])
                        buf[row][col] = '=';
                    else if (type is TileID.ClosedDoor or TileID.OpenDoor)
                        buf[row][col] = 'D';
                    else if (type < TileID.Sets.Ore.Length && TileID.Sets.Ore[type])
                        buf[row][col] = 'O';
                    else if (Main.tileSolid[type])
                        buf[row][col] = '#';
                    else
                        buf[row][col] = '.';
                }
                else if (t.LiquidAmount > 32)
                {
                    buf[row][col] = t.LiquidType == LiquidID.Lava ? 'L' : '~';
                }
                else
                {
                    buf[row][col] = '.';
                }
            }
        }

        void Mark(int wx, int wy, char ch)
        {
            int c = wx - x0;
            int r = wy - y0;
            if (c >= 0 && c < aw && r >= 0 && r < ah)
                buf[r][c] = ch;
        }

        // Overlay loot, NPCs, enemies, bosses, player (highest priority last)
        for (int i = 0; i < Main.maxItems; i++)
        {
            Item it = Main.item[i];
            if (it.active && it.stack > 0)
                Mark((int)(it.Center.X / 16f), (int)(it.Center.Y / 16f), '$');
        }
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC n = Main.npc[i];
            if (!n.active) continue;
            int nx = (int)(n.Center.X / 16f);
            int ny = (int)(n.Center.Y / 16f);
            if (n.townNPC) Mark(nx, ny, 'N');
            else if (n.boss) Mark(nx, ny, 'B');
            else if (!n.friendly && n.lifeMax > 5) Mark(nx, ny, 'E');
        }
        Mark(pTileX, pTileY, 'P');

        return new
        {
            x = x0,
            y = y0,
            width = aw,
            height = ah,
            legend = "P=player, B=boss, E=enemy, N=townNPC, $=loot, C=chest, O=ore, D=door, ==platform, #=solid, L=lava, ~=liquid, .=air",
            grid = string.Join('\n', buf.Select(row => new string(row))),
        };
    }

    private static List<object> SerializeEquipCompact(Item[] arr, int start, int count)
    {
        var list = new List<object>();
        int end = Math.Min(start + count, arr.Length);
        for (int i = start; i < end; i++)
        {
            Item it = arr[i];
            if (it == null || it.IsAir) continue;
            list.Add(new
            {
                slot = i - start,
                name = it.Name,
                internalId = PlayerAndWorldActions.FormatItemInternalId(it.type),
                prefix = it.prefix > 0 && it.prefix < Lang.prefix.Length
                    ? Lang.prefix[it.prefix].Value
                    : (PrefixLoader.GetPrefix(it.prefix)?.DisplayName.Value ?? string.Empty),
            });
        }
        return list;
    }

    private static bool IsCraftingStation(ushort type, out string label)
    {
        switch (type)
        {
            case TileID.WorkBenches: label = "Work Bench"; return true;
            case TileID.Furnaces: label = "Furnace"; return true;
            case TileID.Hellforge: label = "Hellforge"; return true;
            case TileID.AdamantiteForge: label = "Adamantite/Titanium Forge"; return true;
            case TileID.Anvils: label = "Anvil"; return true;
            case TileID.MythrilAnvil: label = "Mythril/Orichalcum Anvil"; return true;
            case TileID.TinkerersWorkbench: label = "Tinkerer's Workshop"; return true;
            case TileID.AlchemyTable: label = "Alchemy Table"; return true;
            case TileID.Bottles: label = "Placed Bottle"; return true;
            case TileID.DemonAltar: label = "Demon/Crimson Altar"; return true;
            case TileID.HeavyWorkBench: label = "Heavy Work Bench"; return true;
            case TileID.Sawmill: label = "Sawmill"; return true;
            case TileID.Loom: label = "Loom"; return true;
            case TileID.CookingPots: label = "Cooking Pot"; return true;
            case TileID.ImbuingStation: label = "Imbuing Station"; return true;
            case TileID.CrystalBall: label = "Crystal Ball"; return true;
            case TileID.LunarCraftingStation: label = "Ancient Manipulator"; return true;
            default:
                ModTile? mt = TileLoader.GetTile(type);
                if (mt != null && (mt.Name.Contains("StorageHeart") || mt.Name.Contains("CraftingAccess") || mt.Name.Contains("Anvil") || mt.Name.Contains("Forge")))
                {
                    label = $"{mt.Mod.Name}:{mt.Name}";
                    return true;
                }
                label = string.Empty;
                return false;
        }
    }
}
