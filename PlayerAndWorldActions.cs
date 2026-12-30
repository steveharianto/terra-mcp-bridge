#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerraMcpBridge;

public static class PlayerAndWorldActions
{
    public static ApiResult HandleGiveItem(JsonElement? body)
    {
        if (TryGuardLocalWrite(out Player p, out ApiResult err)) return err;

        string? itemSpec = GetOptionalString(body, "item");
        if (string.IsNullOrWhiteSpace(itemSpec))
            return new ApiResult(400, new { error = "Missing required 'item' string (name, ID, or 'ModName:ItemName')." });

        int stack = Math.Clamp(GetOptionalInt(body, "stack") ?? 1, 1, 9999);
        string? prefixSpec = GetOptionalStringOrNumber(body, "prefix");

        if (!TryResolveItem(itemSpec, out int itemType, out string internalId, out string displayName))
            return new ApiResult(400, new { error = $"Unknown item '{itemSpec}'. Use a vanilla/display name, ID, or 'ModName:ItemName'." });

        int prefixId = 0;
        string prefixName = string.Empty;
        if (!string.IsNullOrWhiteSpace(prefixSpec) && !TryResolvePrefix(prefixSpec, out prefixId, out prefixName))
            return new ApiResult(400, new { error = $"Unknown prefix '{prefixSpec}'." });

        var sample = new Item();
        sample.SetDefaults(itemType);
        int maxStack = Math.Max(1, sample.maxStack);

        int remaining = stack;
        int droppedOnGround = 0;
        while (remaining > 0)
        {
            int chunk = Math.Min(remaining, maxStack);
            remaining -= chunk;

            var gift = new Item();
            gift.SetDefaults(itemType);
            gift.stack = chunk;
            if (prefixId > 0)
                gift.Prefix(prefixId);

            Item leftover = p.GetItem(p.whoAmI, gift, GetItemSettings.PickupItemFromWorld);
            if (!leftover.IsAir && leftover.stack > 0)
            {
                Item.NewItem(
                    p.GetSource_GiftOrReward(),
                    p.getRect(),
                    leftover.type,
                    leftover.stack,
                    prefixGiven: leftover.prefix);
                droppedOnGround += leftover.stack;
            }
        }

        string label = string.IsNullOrEmpty(prefixName) ? displayName : $"{prefixName} {displayName}";
        NotifyChat($"Gave {stack}x {label}" + (droppedOnGround > 0 ? $" ({droppedOnGround} dropped)" : string.Empty));

        return new ApiResult(200, new
        {
            ok = true,
            itemType,
            internalId,
            displayName,
            stackGiven = stack,
            prefix = prefixName,
            droppedOnGround,
        });
    }

    public static ApiResult HandleRemoveItem(JsonElement? body)
    {
        if (TryGuardLocalWrite(out Player p, out ApiResult err)) return err;

        string? itemSpec = GetOptionalString(body, "item");
        int? slot = GetOptionalInt(body, "slot");
        int count = Math.Max(0, GetOptionalInt(body, "count") ?? 0); // 0 = remove all matching
        bool includeBanks = GetOptionalBool(body, "includeBanks") ?? false;

        if (string.IsNullOrWhiteSpace(itemSpec) && !slot.HasValue)
            return new ApiResult(400, new { error = "Specify at least one of 'item' or 'slot'." });

        int targetType = -1;
        string? resolvedName = null;
        if (!string.IsNullOrWhiteSpace(itemSpec))
        {
            if (!TryResolveItem(itemSpec, out targetType, out _, out resolvedName))
                return new ApiResult(400, new { error = $"Unknown item '{itemSpec}'." });
        }

        int removedCount = 0;
        int slotsAffected = 0;

        if (slot.HasValue)
        {
            int idx = slot.Value;
            if (idx < 0 || idx >= p.inventory.Length)
                return new ApiResult(400, new { error = $"Slot {idx} out of range (0..{p.inventory.Length - 1})." });

            Item cur = p.inventory[idx];
            if (!cur.IsAir && cur.type > 0)
            {
                if (targetType >= 0 && cur.type != targetType)
                    return new ApiResult(409, new { error = $"Slot {idx} contains '{cur.Name}', not '{resolvedName}'." });

                int take = count > 0 ? Math.Min(count, cur.stack) : cur.stack;
                cur.stack -= take;
                if (cur.stack <= 0)
                    cur.TurnToAir();
                removedCount += take;
                slotsAffected = 1;
            }
        }
        else
        {
            int remaining = count > 0 ? count : int.MaxValue;
            var containers = new List<Item[]> { p.inventory };
            if (includeBanks)
            {
                containers.Add(p.bank.item);
                containers.Add(p.bank2.item);
                containers.Add(p.bank3.item);
                containers.Add(p.bank4.item);
            }

            foreach (Item[] items in containers)
            {
                for (int i = 0; i < items.Length && remaining > 0; i++)
                {
                    Item cur = items[i];
                    if (cur == null || cur.IsAir || cur.type != targetType)
                        continue;

                    int take = Math.Min(remaining, cur.stack);
                    cur.stack -= take;
                    if (cur.stack <= 0)
                        cur.TurnToAir();
                    removedCount += take;
                    remaining -= take;
                    slotsAffected++;
                }
            }
        }

        string what = resolvedName ?? $"slot {slot}";
        NotifyChat($"Removed {removedCount}x {what} ({slotsAffected} slot(s))");

        return new ApiResult(200, new
        {
            ok = true,
            item = resolvedName,
            slot,
            includeBanks,
            removedCount,
            slotsAffected,
        });
    }

    public static ApiResult HandleTeleport(JsonElement? body)
    {
        if (TryGuardLocalWrite(out Player p, out ApiResult err)) return err;

        int fromX = (int)(p.Center.X / 16f);
        int fromY = (int)(p.Bottom.Y / 16f);

        string? destination = GetOptionalString(body, "destination")?.Trim().ToLowerInvariant();
        int? argX = GetOptionalInt(body, "x");
        int? argY = GetOptionalInt(body, "y");
        bool relativeToPlayer = GetOptionalBool(body, "relativeToPlayer") ?? false;

        int targetX;
        int targetY;
        string? resolvedDest = destination;

        if (!string.IsNullOrEmpty(destination))
        {
            switch (destination)
            {
                case "spawn":
                    targetX = Main.spawnTileX;
                    targetY = Main.spawnTileY - 3;
                    break;
                case "dungeon":
                    targetX = Main.dungeonX;
                    targetY = Main.dungeonY - 3;
                    break;
                case "underworld":
                case "hell":
                    targetX = Main.spawnTileX;
                    targetY = Main.UnderworldLayer + 25;
                    break;
                case "left_ocean":
                    targetX = 120;
                    targetY = (int)Main.worldSurface - 20;
                    break;
                case "right_ocean":
                    targetX = Main.maxTilesX - 120;
                    targetY = (int)Main.worldSurface - 20;
                    break;
                default:
                    return new ApiResult(400, new
                    {
                        error = $"Unknown destination '{destination}'. Use spawn, dungeon, underworld, left_ocean, or right_ocean.",
                    });
            }
        }
        else if (argX.HasValue && argY.HasValue)
        {
            resolvedDest = null;
            targetX = relativeToPlayer ? fromX + argX.Value : argX.Value;
            targetY = relativeToPlayer ? fromY + argY.Value : argY.Value;
        }
        else
        {
            return new ApiResult(400, new { error = "Provide either 'destination' or both 'x' and 'y'." });
        }

        targetX = Math.Clamp(targetX, 20, Main.maxTilesX - 20);
        targetY = Math.Clamp(targetY, 20, Main.maxTilesY - 20);

        p.Teleport(new Vector2(targetX * 16f, targetY * 16f), 1);
        p.velocity = Vector2.Zero;
        p.fallStart = targetY;

        NotifyChat(resolvedDest != null
            ? $"Teleported to {resolvedDest} ({targetX}, {targetY})"
            : $"Teleported to ({targetX}, {targetY})");

        return new ApiResult(200, new
        {
            ok = true,
            fromX,
            fromY,
            toX = targetX,
            toY = targetY,
            destination = resolvedDest,
        });
    }

    public static ApiResult HandleWorldControl(JsonElement? body)
    {
        if (TryGuardLocalWrite(out Player p, out ApiResult err)) return err;

        string? timeOfDay = GetOptionalString(body, "timeOfDay")?.Trim().ToLowerInvariant();
        bool? dayTime = GetOptionalBool(body, "dayTime");
        double? time = GetOptionalDouble(body, "time");
        bool? rain = GetOptionalBool(body, "rain");
        bool? bloodMoon = GetOptionalBool(body, "bloodMoon");
        bool? eclipse = GetOptionalBool(body, "eclipse");
        bool healPlayer = GetOptionalBool(body, "healPlayer") ?? false;
        bool clearEnemies = GetOptionalBool(body, "clearEnemies") ?? false;
        bool includeBosses = GetOptionalBool(body, "includeBosses") ?? false;
        string? spawnNpcSpec = GetOptionalString(body, "spawnNpc");

        var applied = new List<string>();

        if (!string.IsNullOrEmpty(timeOfDay))
        {
            switch (timeOfDay)
            {
                case "dawn":
                case "morning":
                    Main.dayTime = true;
                    Main.time = 0;
                    break;
                case "noon":
                case "day":
                    Main.dayTime = true;
                    Main.time = 27000;
                    break;
                case "dusk":
                case "night":
                    Main.dayTime = false;
                    Main.time = 0;
                    break;
                case "midnight":
                    Main.dayTime = false;
                    Main.time = 16200;
                    break;
                default:
                    return new ApiResult(400, new { error = $"Unknown timeOfDay '{timeOfDay}'. Use dawn, noon, dusk, or midnight." });
            }
            applied.Add($"timeOfDay={timeOfDay}");
        }

        if (dayTime.HasValue)
        {
            Main.dayTime = dayTime.Value;
            applied.Add($"dayTime={dayTime.Value}");
        }
        if (time.HasValue)
        {
            Main.time = Math.Max(0, time.Value);
            applied.Add($"time={Main.time}");
        }

        if (rain.HasValue)
        {
            if (rain.Value) Main.StartRain();
            else Main.StopRain();
            applied.Add($"rain={rain.Value}");
        }

        if (bloodMoon.HasValue)
        {
            if (bloodMoon.Value && Main.dayTime)
            {
                Main.dayTime = false;
                Main.time = 0;
            }
            Main.bloodMoon = bloodMoon.Value;
            applied.Add($"bloodMoon={bloodMoon.Value}");
        }

        if (eclipse.HasValue)
        {
            if (eclipse.Value && !Main.dayTime)
            {
                Main.dayTime = true;
                Main.time = 0;
            }
            Main.eclipse = eclipse.Value;
            applied.Add($"eclipse={eclipse.Value}");
        }

        if (healPlayer)
        {
            p.statLife = p.statLifeMax2;
            p.statMana = p.statManaMax2;
            p.HealEffect(p.statLifeMax2);
            for (int i = Player.MaxBuffs - 1; i >= 0; i--)
            {
                int bt = p.buffType[i];
                if (bt > 0 && Main.debuff[bt])
                    p.DelBuff(i);
            }
            applied.Add("healPlayer");
        }

        int enemiesCleared = 0;
        if (clearEnemies)
        {
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC npc = Main.npc[i];
                if (!npc.active || npc.friendly || npc.townNPC)
                    continue;
                if (npc.boss && !includeBosses)
                    continue;
                npc.active = false;
                enemiesCleared++;
            }
            applied.Add($"clearEnemies({enemiesCleared})");
        }

        string? spawnedNpc = null;
        if (!string.IsNullOrWhiteSpace(spawnNpcSpec))
        {
            if (!TryResolveNpc(spawnNpcSpec, out int npcType, out string resolvedNpc))
                return new ApiResult(400, new { error = $"Unknown NPC '{spawnNpcSpec}'. Use a vanilla name/ID or 'ModName:NpcName'." });

            var testNpc = new NPC();
            testNpc.SetDefaults(npcType);
            if (testNpc.boss)
            {
                NPC.SpawnOnPlayer(p.whoAmI, npcType);
            }
            else
            {
                NPC.NewNPC(
                    p.GetSource_Misc("TerraMcpBridge"),
                    (int)p.Center.X,
                    (int)p.Center.Y - 320,
                    npcType);
            }
            spawnedNpc = resolvedNpc;
            applied.Add($"spawnNpc={resolvedNpc}");
        }

        if (applied.Count == 0)
            return new ApiResult(400, new { error = "No world control actions specified." });

        NotifyChat($"World control: {string.Join(", ", applied)}");

        return new ApiResult(200, new
        {
            ok = true,
            applied,
            enemiesCleared,
            spawnedNpc,
            worldTime = new
            {
                dayTime = Main.dayTime,
                time = Math.Round(Main.time, 0),
                raining = Main.raining,
                bloodMoon = Main.bloodMoon,
                eclipse = Main.eclipse,
            },
        });
    }

    private static bool TryGuardLocalWrite(out Player player, out ApiResult error)
    {
        if (Main.netMode == NetmodeID.MultiplayerClient)
        {
            player = null!;
            error = new ApiResult(409, new { error = "Live actions are only supported in Singleplayer (or on a host/server)." });
            return true;
        }
        if (Main.dedServ || Main.LocalPlayer == null || !Main.LocalPlayer.active)
        {
            player = null!;
            error = new ApiResult(409, new { error = "No active local player in this session." });
            return true;
        }
        player = Main.LocalPlayer;
        error = default!;
        return false;
    }

    private static void NotifyChat(string message)
    {
        if (!Main.dedServ)
            Main.NewText($"[TerraMcpBridge] {message}", 120, 220, 180);
    }

    internal static bool TryResolveItem(string spec, out int itemType, out string internalId, out string displayName)
    {
        spec = spec.Trim();
        if (int.TryParse(spec, out int numeric) && numeric > 0 && numeric < ItemLoader.ItemCount)
        {
            itemType = numeric;
            internalId = FormatItemInternalId(numeric);
            displayName = Lang.GetItemNameValue(numeric);
            return true;
        }

        int sep = spec.IndexOfAny(new[] { ':', '/' });
        if (sep > 0 && sep < spec.Length - 1)
        {
            string modName = spec[..sep].Trim();
            string itemName = spec[(sep + 1)..].Trim();
            if (modName.Equals("Terraria", StringComparison.OrdinalIgnoreCase))
                return TryFindVanillaItemByInternalName(itemName, out itemType, out internalId, out displayName);

            if (ModContent.TryFind<ModItem>(modName, itemName, out var modItem))
            {
                itemType = modItem.Type;
                internalId = $"{modItem.Mod.Name}/{modItem.Name}";
                displayName = Lang.GetItemNameValue(modItem.Type);
                return true;
            }
            itemType = 0;
            internalId = string.Empty;
            displayName = string.Empty;
            return false;
        }

        if (TryFindVanillaItemByInternalName(spec, out itemType, out internalId, out displayName))
            return true;

        // Fallback: match display name across vanilla + all loaded modded items
        for (int i = 1; i < ItemLoader.ItemCount; i++)
        {
            string name = Lang.GetItemNameValue(i);
            if (!string.IsNullOrEmpty(name) && name.Equals(spec, StringComparison.OrdinalIgnoreCase))
            {
                itemType = i;
                internalId = FormatItemInternalId(i);
                displayName = name;
                return true;
            }
        }

        itemType = 0;
        internalId = string.Empty;
        displayName = string.Empty;
        return false;
    }

    private static bool TryFindVanillaItemByInternalName(string name, out int itemType, out string internalId, out string displayName)
    {
        if (ItemID.Search.TryGetId(name, out int id))
        {
            itemType = id;
            internalId = $"Terraria/{ItemID.Search.GetName(id)}";
            displayName = Lang.GetItemNameValue(id);
            return true;
        }

        foreach (string candidate in ItemID.Search.Names)
        {
            if (candidate.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                int cid = ItemID.Search.GetId(candidate);
                itemType = cid;
                internalId = $"Terraria/{candidate}";
                displayName = Lang.GetItemNameValue(cid);
                return true;
            }
        }

        itemType = 0;
        internalId = string.Empty;
        displayName = string.Empty;
        return false;
    }

    internal static string FormatItemInternalId(int itemType)
    {
        ModItem? mi = ItemLoader.GetItem(itemType);
        if (mi != null)
            return $"{mi.Mod.Name}/{mi.Name}";
        return ItemID.Search.TryGetName(itemType, out string name)
            ? $"Terraria/{name}"
            : $"Terraria/{itemType}";
    }

    private static bool TryResolvePrefix(string spec, out int prefixId, out string prefixName)
    {
        spec = spec.Trim();
        if (spec.Length == 0 || spec == "0" || spec.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            prefixId = 0;
            prefixName = string.Empty;
            return true;
        }

        if (int.TryParse(spec, out int numeric) && numeric >= 0 && numeric < PrefixLoader.PrefixCount)
        {
            prefixId = numeric;
            prefixName = GetPrefixName(numeric);
            return true;
        }

        int sep = spec.IndexOfAny(new[] { ':', '/' });
        if (sep > 0 && sep < spec.Length - 1)
        {
            string modName = spec[..sep].Trim();
            string pName = spec[(sep + 1)..].Trim();
            if (ModContent.TryFind<ModPrefix>(modName, pName, out var modPrefix))
            {
                prefixId = modPrefix.Type;
                prefixName = modPrefix.DisplayName.Value;
                return true;
            }
            if (modName.Equals("Terraria", StringComparison.OrdinalIgnoreCase))
                spec = pName;
            else
            {
                prefixId = 0;
                prefixName = string.Empty;
                return false;
            }
        }

        if (PrefixID.Search.TryGetId(spec, out int vid))
        {
            prefixId = vid;
            prefixName = GetPrefixName(vid);
            return true;
        }

        foreach (string candidate in PrefixID.Search.Names)
        {
            if (candidate.Equals(spec, StringComparison.OrdinalIgnoreCase))
            {
                int cid = PrefixID.Search.GetId(candidate);
                prefixId = cid;
                prefixName = GetPrefixName(cid);
                return true;
            }
        }

        for (int i = 1; i < Lang.prefix.Length; i++)
        {
            string val = Lang.prefix[i].Value;
            if (!string.IsNullOrEmpty(val) && val.Equals(spec, StringComparison.OrdinalIgnoreCase))
            {
                prefixId = i;
                prefixName = val;
                return true;
            }
        }

        foreach (var mp in ModContent.GetContent<ModPrefix>())
        {
            if (mp.Name.Equals(spec, StringComparison.OrdinalIgnoreCase) ||
                mp.DisplayName.Value.Equals(spec, StringComparison.OrdinalIgnoreCase))
            {
                prefixId = mp.Type;
                prefixName = mp.DisplayName.Value;
                return true;
            }
        }

        prefixId = 0;
        prefixName = string.Empty;
        return false;
    }

    private static string GetPrefixName(int prefixId)
    {
        if (prefixId <= 0) return string.Empty;
        if (prefixId < Lang.prefix.Length) return Lang.prefix[prefixId].Value;
        return PrefixLoader.GetPrefix(prefixId)?.DisplayName.Value ?? string.Empty;
    }

    private static bool TryResolveNpc(string spec, out int npcType, out string resolvedName)
    {
        spec = spec.Trim();
        if (int.TryParse(spec, out int numeric) && numeric > 0 && numeric < NPCLoader.NPCCount)
        {
            npcType = numeric;
            ModNPC? mn = NPCLoader.GetNPC(numeric);
            resolvedName = mn != null
                ? $"{mn.Mod.Name}:{mn.Name}"
                : (NPCID.Search.TryGetName(numeric, out string vn) ? $"Terraria:{vn}" : $"Terraria:NPC_{numeric}");
            return true;
        }

        int sep = spec.IndexOfAny(new[] { ':', '/' });
        if (sep > 0 && sep < spec.Length - 1)
        {
            string modName = spec[..sep].Trim();
            string npcName = spec[(sep + 1)..].Trim();
            if (modName.Equals("Terraria", StringComparison.OrdinalIgnoreCase))
                return TryFindVanillaNpcByName(npcName, out npcType, out resolvedName);

            if (ModContent.TryFind<ModNPC>(modName, npcName, out var modNpc))
            {
                npcType = modNpc.Type;
                resolvedName = $"{modNpc.Mod.Name}:{modNpc.Name}";
                return true;
            }
            npcType = 0;
            resolvedName = string.Empty;
            return false;
        }

        return TryFindVanillaNpcByName(spec, out npcType, out resolvedName);
    }

    private static bool TryFindVanillaNpcByName(string name, out int npcType, out string resolvedName)
    {
        if (NPCID.Search.TryGetId(name, out int id))
        {
            npcType = id;
            resolvedName = $"Terraria:{NPCID.Search.GetName(id)}";
            return true;
        }

        foreach (string candidate in NPCID.Search.Names)
        {
            if (candidate.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                int cid = NPCID.Search.GetId(candidate);
                npcType = cid;
                resolvedName = $"Terraria:{candidate}";
                return true;
            }
        }

        npcType = 0;
        resolvedName = string.Empty;
        return false;
    }

    private static int? GetOptionalInt(JsonElement? body, string name)
    {
        if (body == null || body.Value.ValueKind != JsonValueKind.Object)
            return null;
        if (body.Value.TryGetProperty(name, out var prop) && prop.TryGetInt32(out int val))
            return val;
        return null;
    }

    private static double? GetOptionalDouble(JsonElement? body, string name)
    {
        if (body == null || body.Value.ValueKind != JsonValueKind.Object)
            return null;
        if (body.Value.TryGetProperty(name, out var prop) && prop.TryGetDouble(out double val))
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

    private static string? GetOptionalString(JsonElement? body, string name)
    {
        if (body == null || body.Value.ValueKind != JsonValueKind.Object)
            return null;
        if (body.Value.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            return prop.GetString();
        return null;
    }

    private static string? GetOptionalStringOrNumber(JsonElement? body, string name)
    {
        if (body == null || body.Value.ValueKind != JsonValueKind.Object)
            return null;
        if (!body.Value.TryGetProperty(name, out var prop))
            return null;
        if (prop.ValueKind == JsonValueKind.String)
            return prop.GetString();
        if (prop.ValueKind == JsonValueKind.Number)
            return prop.GetRawText();
        return null;
    }
}
