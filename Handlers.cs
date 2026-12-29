#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerraMcpBridge;

public static class Handlers
{
    public static ApiResult HandlePing()
    {
        return new ApiResult(200, new
        {
            ok = true,
            worldName = Main.worldName ?? string.Empty,
            worldWidth = Main.maxTilesX,
            worldHeight = Main.maxTilesY,
            isSingleplayer = Main.netMode == NetmodeID.SinglePlayer,
            playerName = Main.dedServ ? string.Empty : (Main.LocalPlayer?.name ?? string.Empty),
            modVersion = BridgeServer.ModVersion,
            undoSnapshots = BridgeSystem.UndoStack.Count,
        });
    }

    public static ApiResult HandlePlayerState()
    {
        if (Main.dedServ || Main.LocalPlayer == null || !Main.LocalPlayer.active)
            return new ApiResult(409, new { error = "No active local player in this session." });

        Player p = Main.LocalPlayer;
        int tileX = (int)(p.Center.X / 16f);
        int tileY = (int)(p.Center.Y / 16f);

        var buffs = new List<object>();
        for (int i = 0; i < Player.MaxBuffs; i++)
        {
            int buffId = p.buffType[i];
            int buffTime = p.buffTime[i];
            if (buffId > 0 && buffTime > 0)
            {
                buffs.Add(new
                {
                    id = buffId,
                    name = Lang.GetBuffName(buffId),
                    secondsLeft = Math.Round(buffTime / 60.0, 1),
                });
            }
        }

        var biomes = new List<string>();
        if (p.ZoneSkyHeight) biomes.Add("Space");
        if (p.ZoneOverworldHeight) biomes.Add("Surface");
        if (p.ZoneDirtLayerHeight) biomes.Add("Underground");
        if (p.ZoneRockLayerHeight) biomes.Add("Cavern");
        if (p.ZoneUnderworldHeight) biomes.Add("Underworld");
        if (p.ZoneForest) biomes.Add("Forest");
        if (p.ZoneCorrupt) biomes.Add("Corruption");
        if (p.ZoneCrimson) biomes.Add("Crimson");
        if (p.ZoneHallow) biomes.Add("Hallow");
        if (p.ZoneJungle) biomes.Add("Jungle");
        if (p.ZoneSnow) biomes.Add("Snow");
        if (p.ZoneDesert) biomes.Add("Desert");
        if (p.ZoneUndergroundDesert) biomes.Add("Underground Desert");
        if (p.ZoneBeach) biomes.Add("Ocean");
        if (p.ZoneDungeon) biomes.Add("Dungeon");
        if (p.ZoneLihzhardTemple) biomes.Add("Jungle Temple");
        if (p.ZoneGlowshroom) biomes.Add("Glowing Mushroom");
        if (p.ZoneMeteor) biomes.Add("Meteor");
        if (p.ZoneGranite) biomes.Add("Granite");
        if (p.ZoneMarble) biomes.Add("Marble");
        if (p.ZoneShimmer) biomes.Add("Aether");
        if (p.ZoneGraveyard) biomes.Add("Graveyard");
        if (p.ZoneTowerSolar) biomes.Add("Solar Pillar");
        if (p.ZoneTowerVortex) biomes.Add("Vortex Pillar");
        if (p.ZoneTowerNebula) biomes.Add("Nebula Pillar");
        if (p.ZoneTowerStardust) biomes.Add("Stardust Pillar");

        foreach (var modBiome in ModContent.GetContent<ModBiome>())
        {
            if (p.InModBiome(modBiome))
                biomes.Add($"{modBiome.Mod.Name}:{modBiome.Name}");
        }

        var activeBosses = new List<object>();
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            if (npc.active && npc.boss)
            {
                activeBosses.Add(new
                {
                    name = npc.FullName,
                    type = npc.type,
                    life = npc.life,
                    lifeMax = npc.lifeMax,
                    tileX = (int)(npc.Center.X / 16f),
                    tileY = (int)(npc.Center.Y / 16f),
                });
            }
        }

        return new ApiResult(200, new
        {
            name = p.name,
            tileX,
            tileY,
            depthLayer = GetDepthLayer(tileY),
            life = p.statLife,
            lifeMax = p.statLifeMax2,
            mana = p.statMana,
            manaMax = p.statManaMax2,
            defense = (int)p.statDefense,
            endurance = Math.Round(p.endurance, 3),
            lifeRegen = p.lifeRegen,
            manaRegen = p.manaRegen,
            luck = Math.Round(p.luck, 3),
            damagePercent = new
            {
                generic = Math.Round(p.GetTotalDamage(DamageClass.Generic).ApplyTo(100f), 1),
                melee = Math.Round(p.GetTotalDamage(DamageClass.Melee).ApplyTo(100f), 1),
                ranged = Math.Round(p.GetTotalDamage(DamageClass.Ranged).ApplyTo(100f), 1),
                magic = Math.Round(p.GetTotalDamage(DamageClass.Magic).ApplyTo(100f), 1),
                summon = Math.Round(p.GetTotalDamage(DamageClass.Summon).ApplyTo(100f), 1),
            },
            critPercent = new
            {
                generic = Math.Round(p.GetTotalCritChance(DamageClass.Generic), 1),
                melee = Math.Round(p.GetTotalCritChance(DamageClass.Melee), 1),
                ranged = Math.Round(p.GetTotalCritChance(DamageClass.Ranged), 1),
                magic = Math.Round(p.GetTotalCritChance(DamageClass.Magic), 1),
            },
            attackSpeed = new
            {
                melee = Math.Round(p.GetTotalAttackSpeed(DamageClass.Melee), 2),
            },
            mobility = new
            {
                moveSpeed = Math.Round(p.moveSpeed, 2),
                maxRunSpeed = Math.Round(p.maxRunSpeed, 2),
                wingTimeMax = p.wingTimeMax,
            },
            minions = new
            {
                maxMinions = p.maxMinions,
                maxTurrets = p.maxTurrets,
            },
            buffs,
            biomes,
            worldTime = new
            {
                dayTime = Main.dayTime,
                time = Math.Round(Main.time, 0),
                raining = Main.raining,
                bloodMoon = Main.bloodMoon,
                eclipse = Main.eclipse,
            },
            activeBosses,
        });
    }

    public static ApiResult HandlePlayerInventory(bool includeBanks)
    {
        if (Main.dedServ || Main.LocalPlayer == null || !Main.LocalPlayer.active)
            return new ApiResult(409, new { error = "No active local player in this session." });

        Player p = Main.LocalPlayer;
        var payload = new Dictionary<string, object?>
        {
            ["playerName"] = p.name,
            ["hotbar"] = SerializeSlots(p.inventory, 0, 10),
            ["mainInventory"] = SerializeSlots(p.inventory, 10, 40),
            ["coins"] = SerializeSlots(p.inventory, 50, 4),
            ["ammo"] = SerializeSlots(p.inventory, 54, 4),
            ["armor"] = SerializeSlots(p.armor, 0, 3),
            ["accessories"] = SerializeSlots(p.armor, 3, 7),
            ["socialArmor"] = SerializeSlots(p.armor, 10, 3),
            ["socialAccessories"] = SerializeSlots(p.armor, 13, 7),
            ["miscEquips"] = SerializeSlots(p.miscEquips, 0, 5),
        };

        if (includeBanks)
        {
            payload["piggyBank"] = SerializeSlots(p.bank.item, 0, p.bank.item.Length);
            payload["safe"] = SerializeSlots(p.bank2.item, 0, p.bank2.item.Length);
            payload["defendersForge"] = SerializeSlots(p.bank3.item, 0, p.bank3.item.Length);
            payload["voidVault"] = SerializeSlots(p.bank4.item, 0, p.bank4.item.Length);
        }

        return new ApiResult(200, payload);
    }

    public static ApiResult HandleWorldInspect(JsonElement? body)
    {
        int? argX = GetOptionalInt(body, "x");
        int? argY = GetOptionalInt(body, "y");
        int width = Math.Clamp(GetOptionalInt(body, "width") ?? 40, 1, 200);
        int height = Math.Clamp(GetOptionalInt(body, "height") ?? 25, 1, 120);
        bool relativeToPlayer = GetOptionalBool(body, "relativeToPlayer") ?? (!argX.HasValue || !argY.HasValue);

        int playerTileX = -1;
        int playerTileY = -1;
        if (!Main.dedServ && Main.LocalPlayer != null && Main.LocalPlayer.active)
        {
            playerTileX = (int)(Main.LocalPlayer.Center.X / 16f);
            playerTileY = (int)(Main.LocalPlayer.Center.Y / 16f);
        }

        int startX;
        int startY;
        if (relativeToPlayer)
        {
            if (playerTileX < 0 || playerTileY < 0)
                return new ApiResult(409, new { error = "No active local player for relative inspection." });

            int centerX = playerTileX + (argX ?? 0);
            int centerY = playerTileY + (argY ?? 0);
            startX = centerX - width / 2;
            startY = centerY - height / 2;
        }
        else
        {
            startX = argX ?? 0;
            startY = argY ?? 0;
        }

        int x0 = Math.Clamp(startX, 0, Main.maxTilesX - 1);
        int y0 = Math.Clamp(startY, 0, Main.maxTilesY - 1);
        int x1 = Math.Clamp(startX + width, x0 + 1, Main.maxTilesX);
        int y1 = Math.Clamp(startY + height, y0 + 1, Main.maxTilesY);
        int w = x1 - x0;
        int h = y1 - y0;

        int air = 0;
        int solid = 0;
        int platforms = 0;
        int walls = 0;
        int liquids = 0;
        int chests = 0;
        var tileCounts = new Dictionary<string, int>();
        var previewLines = new List<string>(h);
        var lineBuilder = new StringBuilder(w);

        for (int ty = y0; ty < y1; ty++)
        {
            lineBuilder.Clear();
            for (int tx = x0; tx < x1; tx++)
            {
                Tile t = Main.tile[tx, ty];
                bool isPlayer = tx == playerTileX && ty == playerTileY;
                if (t.WallType > 0) walls++;
                if (t.LiquidAmount > 0) liquids++;

                char ch;
                if (t.HasTile)
                {
                    ushort type = t.TileType;
                    string tileName = GetTileName(type);
                    tileCounts[tileName] = tileCounts.TryGetValue(tileName, out int c) ? c + 1 : 1;

                    bool isChest = TileID.Sets.BasicChest[type] || type == TileID.Containers || type == TileID.Containers2;
                    bool isPlatform = TileID.Sets.Platforms[type];

                    if (isChest)
                    {
                        chests++;
                        ch = 'C';
                    }
                    else if (isPlatform)
                    {
                        platforms++;
                        ch = '=';
                    }
                    else if (Main.tileSolid[type] || Main.tileSolidTop[type])
                    {
                        solid++;
                        ch = '#';
                    }
                    else
                    {
                        ch = '+';
                    }
                }
                else
                {
                    air++;
                    ch = t.LiquidAmount > 0 ? '~' : '.';
                }

                if (isPlayer) ch = 'P';
                lineBuilder.Append(ch);
            }
            previewLines.Add(lineBuilder.ToString());
        }

        var topTiles = tileCounts
            .OrderByDescending(kv => kv.Value)
            .Take(25)
            .Select(kv => new { name = kv.Key, count = kv.Value })
            .ToList();

        return new ApiResult(200, new
        {
            x = x0,
            y = y0,
            width = w,
            height = h,
            relativeToPlayer,
            playerTileX,
            playerTileY,
            counts = new
            {
                air,
                solid,
                platforms,
                walls,
                liquids,
                chests,
            },
            topTiles,
            legend = "P=player, C=chest, ==platform, #=solid, +=other tile, ~=liquid, .=air",
            asciiPreview = string.Join('\n', previewLines),
        });
    }

    public static ApiResult HandleWorldUndo()
    {
        bool undone = BridgeSystem.UndoStack.TryUndo(out string label, out int restoredTiles, out int remaining);
        return new ApiResult(200, new
        {
            ok = true,
            undone,
            label,
            restoredTiles,
            remainingSnapshots = remaining,
        });
    }

    private static List<object> SerializeSlots(Item[] items, int start, int count)
    {
        var list = new List<object>();
        int end = Math.Min(start + count, items.Length);
        for (int i = start; i < end; i++)
        {
            Item item = items[i];
            if (item == null || item.IsAir || item.type <= 0)
                continue;

            string prefix = string.Empty;
            if (item.prefix > 0)
            {
                if (item.prefix < Lang.prefix.Length)
                    prefix = Lang.prefix[item.prefix].Value;
                else
                    prefix = PrefixLoader.GetPrefix(item.prefix)?.DisplayName.Value ?? string.Empty;
            }

            string internalId;
            if (item.ModItem != null)
                internalId = $"{item.ModItem.Mod.Name}/{item.ModItem.Name}";
            else if (ItemID.Search.TryGetName(item.type, out var name))
                internalId = $"Terraria/{name}";
            else
                internalId = $"Terraria/{item.type}";

            list.Add(new
            {
                slot = i,
                type = item.type,
                internalId,
                name = item.Name,
                stack = item.stack,
                prefix,
                favorited = item.favorited,
            });
        }
        return list;
    }

    private static string GetDepthLayer(int tileY)
    {
        if (tileY < Main.worldSurface * 0.35) return "Space";
        if (tileY < Main.worldSurface) return "Surface";
        if (tileY < Main.rockLayer) return "Underground";
        if (tileY < Main.UnderworldLayer) return "Cavern";
        return "Underworld";
    }

    private static string GetTileName(ushort tileType)
    {
        ModTile? modTile = TileLoader.GetTile(tileType);
        if (modTile != null)
            return $"{modTile.Mod.Name}:{modTile.Name}";

        return TileID.Search.TryGetName(tileType, out var name)
            ? $"Terraria:{name}"
            : $"Terraria:Tile_{tileType}";
    }

    private static int? GetOptionalInt(JsonElement? body, string name)
    {
        if (body == null || body.Value.ValueKind != JsonValueKind.Object)
            return null;
        if (body.Value.TryGetProperty(name, out var prop) && prop.TryGetInt32(out int val))
            return val;
        return null;
    }

    private static bool? GetOptionalBool(JsonElement? body, string name)
    {
        if (body == null || body.Value.ValueKind != JsonValueKind.Object)
            return null;
        if (body.Value.TryGetProperty(name, out var prop) && (prop.ValueKind == JsonValueKind.True || prop.ValueKind == JsonValueKind.False))
            return prop.GetBoolean();
        return null;
    }
}
