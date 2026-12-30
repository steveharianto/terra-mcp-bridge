#nullable enable
using System;
using System.Text.Json;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Default;

namespace TerraMcpBridge;

public static class InventoryManager
{
    public static ApiResult HandleManageInventory(JsonElement? body)
    {
        if (Main.netMode == NetmodeID.MultiplayerClient)
            return new ApiResult(409, new { error = "Live inventory management is only supported in Singleplayer (or host)." });
        if (Main.dedServ || Main.LocalPlayer == null || !Main.LocalPlayer.active)
            return new ApiResult(409, new { error = "No active local player in this session." });

        Player p = Main.LocalPlayer;
        string action = (GetOptionalString(body, "action") ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(action))
            return new ApiResult(400, new { error = "Missing 'action'. Use select_slot, move, equip, unequip, switch_loadout, use_item, quick_stack, trash, loot_all, deposit_all, open_chest, close_chest, or read_chest." });

        return action switch
        {
            "select_slot" => DoSelectSlot(p, body),
            "move" => DoMove(p, body),
            "equip" => DoEquip(p, body),
            "unequip" => DoUnequip(p, body),
            "switch_loadout" => DoSwitchLoadout(p, body),
            "use_item" => DoUseItem(p, body),
            "quick_stack" => DoQuickStack(p),
            "trash" => DoTrash(p, body),
            "loot_all" => DoLootAll(p, body),
            "deposit_all" => DoDepositAll(p, body),
            "open_chest" => DoOpenChest(p, body),
            "close_chest" => DoCloseChest(p),
            "read_chest" => DoReadChest(p, body),
            _ => new ApiResult(400, new { error = $"Unknown action '{action}'." }),
        };
    }

    private static ApiResult DoSelectSlot(Player p, JsonElement? body)
    {
        int? slot = GetOptionalInt(body, "slot");
        string? itemSpec = GetOptionalString(body, "item");
        int targetHotbar = Math.Clamp(GetOptionalInt(body, "targetSlot") ?? 0, 0, 9);

        if (slot.HasValue)
        {
            if (slot.Value < 0 || slot.Value > 9)
                return new ApiResult(400, new { error = $"Hotbar slot {slot.Value} out of range (0..9)." });
            p.selectedItem = slot.Value;
            return new ApiResult(200, new
            {
                ok = true,
                selectedSlot = p.selectedItem,
                heldItem = p.HeldItem?.IsAir == false ? p.HeldItem.Name : null,
            });
        }

        if (!string.IsNullOrWhiteSpace(itemSpec))
        {
            if (!PlayerAndWorldActions.TryResolveItem(itemSpec, out int itemType, out _, out string displayName))
                return new ApiResult(400, new { error = $"Unknown item '{itemSpec}'." });

            // Already on hotbar?
            for (int i = 0; i < 10; i++)
            {
                if (!p.inventory[i].IsAir && p.inventory[i].type == itemType)
                {
                    p.selectedItem = i;
                    return new ApiResult(200, new { ok = true, selectedSlot = i, heldItem = p.inventory[i].Name, swappedFrom = (int?)null });
                }
            }

            // In main inventory (10..49)? Swap into targetHotbar and select it.
            for (int i = 10; i < 50; i++)
            {
                if (!p.inventory[i].IsAir && p.inventory[i].type == itemType)
                {
                    Swap(ref p.inventory[i], ref p.inventory[targetHotbar]);
                    p.selectedItem = targetHotbar;
                    return new ApiResult(200, new { ok = true, selectedSlot = targetHotbar, heldItem = p.inventory[targetHotbar].Name, swappedFrom = i });
                }
            }

            return new ApiResult(404, new { error = $"Item '{displayName}' not found in inventory (0..49)." });
        }

        return new ApiResult(400, new { error = "Specify 'slot' (0..9) or 'item' name/ID." });
    }

    private static ApiResult DoMove(Player p, JsonElement? body)
    {
        string fromContainer = (GetOptionalString(body, "fromContainer") ?? "inventory").Trim();
        string toContainer = (GetOptionalString(body, "toContainer") ?? "inventory").Trim();
        int? fromSlotArg = GetOptionalInt(body, "fromSlot");
        int? toSlotArg = GetOptionalInt(body, "toSlot");
        string? itemSpec = GetOptionalString(body, "item");
        int count = Math.Max(0, GetOptionalInt(body, "count") ?? 0);

        if (!toSlotArg.HasValue)
            return new ApiResult(400, new { error = "Missing 'toSlot'." });

        int fromSlot;
        if (fromSlotArg.HasValue)
        {
            fromSlot = fromSlotArg.Value;
        }
        else if (!string.IsNullOrWhiteSpace(itemSpec))
        {
            if (!PlayerAndWorldActions.TryResolveItem(itemSpec, out int t, out _, out string dn))
                return new ApiResult(400, new { error = $"Unknown item '{itemSpec}'." });
            fromSlot = FindItemInContainer(p, fromContainer, t);
            if (fromSlot < 0)
                return new ApiResult(404, new { error = $"Item '{dn}' not found in '{fromContainer}'." });
        }
        else
        {
            return new ApiResult(400, new { error = "Specify 'fromSlot' or 'item'." });
        }

        if (!TryGetSlot(p, fromContainer, fromSlot, out Item src, out string? errFrom))
            return new ApiResult(400, new { error = errFrom });
        if (!TryGetSlot(p, toContainer, toSlotArg.Value, out Item dst, out string? errTo))
            return new ApiResult(400, new { error = errTo });

        if (src.IsAir)
            return new ApiResult(409, new { error = $"Source slot {fromContainer}[{fromSlot}] is empty." });

        // Partial split if requested
        if (count > 0 && count < src.stack)
        {
            if (dst.IsAir)
            {
                Item split = src.Clone();
                split.stack = count;
                src.stack -= count;
                SetSlot(p, toContainer, toSlotArg.Value, split);
                return new ApiResult(200, new { ok = true, mode = "split", moved = count, item = split.Name });
            }
            if (dst.type == src.type && dst.prefix == src.prefix && dst.stack < dst.maxStack)
            {
                int canTake = Math.Min(count, dst.maxStack - dst.stack);
                dst.stack += canTake;
                src.stack -= canTake;
                SetSlot(p, toContainer, toSlotArg.Value, dst);
                return new ApiResult(200, new { ok = true, mode = "merge_partial", moved = canTake, item = dst.Name });
            }
            return new ApiResult(409, new { error = "Cannot split stack into an occupied incompatible slot." });
        }

        // Full merge if same item & prefix
        if (!dst.IsAir && dst.type == src.type && dst.prefix == src.prefix && dst.stack < dst.maxStack)
        {
            int take = Math.Min(src.stack, dst.maxStack - dst.stack);
            dst.stack += take;
            src.stack -= take;
            if (src.stack <= 0) src.TurnToAir();
            SetSlot(p, fromContainer, fromSlot, src);
            SetSlot(p, toContainer, toSlotArg.Value, dst);
            return new ApiResult(200, new { ok = true, mode = "merge", moved = take, item = dst.Name });
        }

        // Otherwise swap
        SetSlot(p, fromContainer, fromSlot, dst);
        SetSlot(p, toContainer, toSlotArg.Value, src);
        return new ApiResult(200, new
        {
            ok = true,
            mode = "swap",
            from = $"{fromContainer}[{fromSlot}]",
            to = $"{toContainer}[{toSlotArg.Value}]",
            item = src.Name,
        });
    }

    private static ApiResult DoEquip(Player p, JsonElement? body)
    {
        int? fromSlotArg = GetOptionalInt(body, "fromSlot");
        string? itemSpec = GetOptionalString(body, "item");
        int? targetSlot = GetOptionalInt(body, "targetSlot");

        int fromSlot;
        if (fromSlotArg.HasValue)
        {
            fromSlot = fromSlotArg.Value;
        }
        else if (!string.IsNullOrWhiteSpace(itemSpec))
        {
            if (!PlayerAndWorldActions.TryResolveItem(itemSpec, out int itemType, out _, out string dn))
                return new ApiResult(400, new { error = $"Unknown item '{itemSpec}'." });
            fromSlot = FindItemInContainer(p, "inventory", itemType);
            if (fromSlot < 0)
                return new ApiResult(404, new { error = $"Item '{dn}' not found in inventory." });
        }
        else
        {
            return new ApiResult(400, new { error = "Specify 'fromSlot' or 'item' to equip." });
        }

        if (fromSlot < 0 || fromSlot >= p.inventory.Length)
            return new ApiResult(400, new { error = $"Invalid inventory slot {fromSlot}." });

        Item src = p.inventory[fromSlot];
        if (src.IsAir)
            return new ApiResult(409, new { error = $"Inventory slot {fromSlot} is empty." });

        // Armor
        if (src.headSlot >= 0)
        {
            string name = src.Name;
            Swap(ref p.inventory[fromSlot], ref p.armor[0]);
            return new ApiResult(200, new { ok = true, equipped = name, destination = "armor[0] (helmet)" });
        }
        if (src.bodySlot >= 0)
        {
            string name = src.Name;
            Swap(ref p.inventory[fromSlot], ref p.armor[1]);
            return new ApiResult(200, new { ok = true, equipped = name, destination = "armor[1] (chestplate)" });
        }
        if (src.legSlot >= 0)
        {
            string name = src.Name;
            Swap(ref p.inventory[fromSlot], ref p.armor[2]);
            return new ApiResult(200, new { ok = true, equipped = name, destination = "armor[2] (leggings)" });
        }

        // Accessory (vanilla unlocked slots -> modded slots -> targetSlot override)
        if (src.accessory)
        {
            string name = src.Name;
            if (targetSlot.HasValue && targetSlot.Value >= 0 && targetSlot.Value < 7)
            {
                int armorIdx = 3 + targetSlot.Value;
                if (p.IsItemSlotUnlockedAndUsable(armorIdx))
                {
                    Swap(ref p.inventory[fromSlot], ref p.armor[armorIdx]);
                    return new ApiResult(200, new { ok = true, equipped = name, destination = $"accessories[{targetSlot.Value}]" });
                }
            }

            // First empty unlocked vanilla accessory slot
            for (int i = 0; i < 7; i++)
            {
                int armorIdx = 3 + i;
                if (p.IsItemSlotUnlockedAndUsable(armorIdx) && p.armor[armorIdx].IsAir)
                {
                    Swap(ref p.inventory[fromSlot], ref p.armor[armorIdx]);
                    return new ApiResult(200, new { ok = true, equipped = name, destination = $"accessories[{i}]" });
                }
            }

            // First empty enabled modded accessory slot (e.g. Calamity Wing Slot)
            if (p.TryGetModPlayer<ModAccessorySlotPlayer>(out var slotPlayer))
            {
                var loader = LoaderManager.Get<AccessorySlotLoader>();
                for (int i = 0; i < slotPlayer.SlotCount; i++)
                {
                    ModAccessorySlot ms = loader.Get(i, p);
                    if (ms != null && ms.IsEnabled() && ms.FunctionalItem.IsAir &&
                        ms.CanAcceptItem(src, AccessorySlotType.FunctionalSlot))
                    {
                        Item old = ms.FunctionalItem;
                        ms.FunctionalItem = src;
                        p.inventory[fromSlot] = old;
                        return new ApiResult(200, new { ok = true, equipped = name, destination = $"modAccessory[{i}] ({ms.Name})" });
                    }
                }
            }

            // Fallback: swap into last unlocked base slot (index 4 -> p.armor[7]) or targetSlot 0
            int fallback = p.IsItemSlotUnlockedAndUsable(7) ? 7 : 3;
            Swap(ref p.inventory[fromSlot], ref p.armor[fallback]);
            return new ApiResult(200, new { ok = true, equipped = name, destination = $"accessories[{fallback - 3}] (swapped)" });
        }

        // Minecart / Mount
        if (src.mountType >= 0)
        {
            int miscIdx = MountID.Sets.Cart[src.mountType] ? 2 : 3;
            string name = src.Name;
            Swap(ref p.inventory[fromSlot], ref p.miscEquips[miscIdx]);
            return new ApiResult(200, new { ok = true, equipped = name, destination = $"misc[{miscIdx}]" });
        }

        // Grappling Hook
        if (src.shoot > 0 && src.shoot < Main.projHook.Length && Main.projHook[src.shoot])
        {
            string name = src.Name;
            Swap(ref p.inventory[fromSlot], ref p.miscEquips[4]);
            return new ApiResult(200, new { ok = true, equipped = name, destination = "misc[4] (hook)" });
        }

        // Pet / Light Pet
        if (src.buffType > 0 && src.buffType < Main.vanityPet.Length && Main.vanityPet[src.buffType])
        {
            string name = src.Name;
            Swap(ref p.inventory[fromSlot], ref p.miscEquips[0]);
            return new ApiResult(200, new { ok = true, equipped = name, destination = "misc[0] (pet)" });
        }
        if (src.buffType > 0 && src.buffType < Main.lightPet.Length && Main.lightPet[src.buffType])
        {
            string name = src.Name;
            Swap(ref p.inventory[fromSlot], ref p.miscEquips[1]);
            return new ApiResult(200, new { ok = true, equipped = name, destination = "misc[1] (light pet)" });
        }

        return new ApiResult(400, new { error = $"Item '{src.Name}' is not armor, an accessory, mount, hook, or pet." });
    }

    private static ApiResult DoUnequip(Player p, JsonElement? body)
    {
        string fromContainer = (GetOptionalString(body, "fromContainer") ?? "accessories").Trim();
        int? fromSlotArg = GetOptionalInt(body, "fromSlot");
        string? itemSpec = GetOptionalString(body, "item");

        int emptyInv = FindFirstEmptyInventorySlot(p);
        if (emptyInv < 0)
            return new ApiResult(409, new { error = "Inventory is full (no empty slot in 0..49)." });

        int fromSlot;
        if (fromSlotArg.HasValue)
        {
            fromSlot = fromSlotArg.Value;
        }
        else if (!string.IsNullOrWhiteSpace(itemSpec))
        {
            if (!PlayerAndWorldActions.TryResolveItem(itemSpec, out int t, out _, out string dn))
                return new ApiResult(400, new { error = $"Unknown item '{itemSpec}'." });
            fromSlot = FindItemInContainer(p, fromContainer, t);
            if (fromSlot < 0)
                return new ApiResult(404, new { error = $"Item '{dn}' not found in '{fromContainer}'." });
        }
        else
        {
            return new ApiResult(400, new { error = "Specify 'fromSlot' or 'item' to unequip." });
        }

        if (!TryGetSlot(p, fromContainer, fromSlot, out Item equipped, out string? err))
            return new ApiResult(400, new { error = err });
        if (equipped.IsAir)
            return new ApiResult(409, new { error = $"{fromContainer}[{fromSlot}] is empty." });

        string name = equipped.Name;
        p.inventory[emptyInv] = equipped;
        SetSlot(p, fromContainer, fromSlot, new Item());
        return new ApiResult(200, new { ok = true, unequipped = name, from = $"{fromContainer}[{fromSlot}]", toSlot = emptyInv });
    }

    private static ApiResult DoSwitchLoadout(Player p, JsonElement? body)
    {
        int? loadout = GetOptionalInt(body, "loadout");
        if (!loadout.HasValue || loadout.Value < 0 || loadout.Value > 2)
            return new ApiResult(400, new { error = "Specify 'loadout' (0, 1, or 2)." });

        p.TrySwitchingLoadout(loadout.Value);
        return new ApiResult(200, new { ok = true, loadoutIndex = p.CurrentLoadoutIndex });
    }

    private static ApiResult DoUseItem(Player p, JsonElement? body)
    {
        int? slot = GetOptionalInt(body, "slot");
        string? itemSpec = GetOptionalString(body, "item");

        if (slot.HasValue || !string.IsNullOrWhiteSpace(itemSpec))
        {
            ApiResult sel = DoSelectSlot(p, body);
            if (sel.StatusCode != 200) return sel;
        }

        Item held = p.HeldItem;
        if (held == null || held.IsAir)
            return new ApiResult(409, new { error = "Selected slot is empty." });

        AiControllerPlayer.QueueUseItemOnce();
        return new ApiResult(200, new { ok = true, usingItem = held.Name, slot = p.selectedItem });
    }

    private static ApiResult DoQuickStack(Player p)
    {
        p.QuickStackAllChests();
        return new ApiResult(200, new { ok = true, action = "quick_stack" });
    }

    private static ApiResult DoTrash(Player p, JsonElement? body)
    {
        string fromContainer = (GetOptionalString(body, "fromContainer") ?? "inventory").Trim();
        int? fromSlot = GetOptionalInt(body, "fromSlot");
        if (!fromSlot.HasValue)
            return new ApiResult(400, new { error = "Missing 'fromSlot'." });

        if (!TryGetSlot(p, fromContainer, fromSlot.Value, out Item cur, out string? err))
            return new ApiResult(400, new { error = err });

        string removed = cur.IsAir ? string.Empty : $"{cur.stack}x {cur.Name}";
        SetSlot(p, fromContainer, fromSlot.Value, new Item());
        return new ApiResult(200, new { ok = true, removed, from = $"{fromContainer}[{fromSlot.Value}]" });
    }

    private static ApiResult DoOpenChest(Player p, JsonElement? body)
    {
        if (!TryResolveTargetChest(p, body, requireNear: true, out int idx, out Chest chest, out ApiResult err))
            return err;
        p.OpenChest(chest.x, chest.y, idx);
        return new ApiResult(200, new
        {
            ok = true,
            chestIndex = idx,
            name = string.IsNullOrEmpty(chest.name) ? "Chest" : chest.name,
            tileX = chest.x,
            tileY = chest.y,
            items = SerializeChestItems(chest),
        });
    }

    private static ApiResult DoCloseChest(Player p)
    {
        p.chest = -1;
        return new ApiResult(200, new { ok = true, closed = true });
    }

    private static ApiResult DoReadChest(Player p, JsonElement? body)
    {
        if (!TryResolveTargetChest(p, body, requireNear: false, out int idx, out Chest chest, out ApiResult err))
            return err;
        return new ApiResult(200, new
        {
            ok = true,
            chestIndex = idx,
            name = string.IsNullOrEmpty(chest.name) ? "Chest" : chest.name,
            tileX = chest.x,
            tileY = chest.y,
            items = SerializeChestItems(chest),
        });
    }

    private static ApiResult DoLootAll(Player p, JsonElement? body)
    {
        if (!TryResolveTargetChest(p, body, requireNear: true, out int idx, out Chest chest, out ApiResult err))
            return err;

        int lootedStacks = 0;
        int lootedItems = 0;
        var lootedSummary = new System.Collections.Generic.List<object>();

        for (int s = 0; s < chest.item.Length; s++)
        {
            Item cur = chest.item[s];
            if (cur == null || cur.IsAir || cur.type <= 0) continue;

            int beforeStack = cur.stack;
            string name = cur.Name;
            Item leftover = p.GetItem(p.whoAmI, cur.Clone(), GetItemSettings.PickupItemFromWorld);
            int taken = beforeStack - (leftover.IsAir ? 0 : leftover.stack);
            if (taken > 0)
            {
                lootedStacks++;
                lootedItems += taken;
                lootedSummary.Add(new { name, count = taken });
                if (leftover.IsAir || leftover.stack <= 0)
                    chest.item[s].TurnToAir();
                else
                    chest.item[s] = leftover;
            }
        }

        int remaining = 0;
        for (int s = 0; s < chest.item.Length; s++)
        {
            if (chest.item[s] != null && !chest.item[s].IsAir) remaining++;
        }

        return new ApiResult(200, new
        {
            ok = true,
            chestIndex = idx,
            chestName = string.IsNullOrEmpty(chest.name) ? "Chest" : chest.name,
            lootedStacks,
            lootedItems,
            items = lootedSummary,
            remainingSlotsInChest = remaining,
        });
    }

    private static ApiResult DoDepositAll(Player p, JsonElement? body)
    {
        if (!TryResolveTargetChest(p, body, requireNear: true, out int idx, out Chest chest, out ApiResult err))
            return err;

        int depositedStacks = 0;
        int depositedItems = 0;

        for (int i = 10; i < 50; i++)
        {
            Item src = p.inventory[i];
            if (src == null || src.IsAir || src.favorited) continue;

            // First merge into matching stacks
            for (int s = 0; s < chest.item.Length && !src.IsAir; s++)
            {
                Item dst = chest.item[s];
                if (dst == null || dst.IsAir) continue;
                if (dst.type == src.type && dst.prefix == src.prefix && dst.stack < dst.maxStack)
                {
                    int move = Math.Min(src.stack, dst.maxStack - dst.stack);
                    dst.stack += move;
                    src.stack -= move;
                    depositedItems += move;
                    if (src.stack <= 0) { src.TurnToAir(); depositedStacks++; }
                }
            }

            // Then place into first empty chest slot
            if (!src.IsAir)
            {
                for (int s = 0; s < chest.item.Length; s++)
                {
                    if (chest.item[s] == null || chest.item[s].IsAir)
                    {
                        depositedItems += src.stack;
                        depositedStacks++;
                        chest.item[s] = src.Clone();
                        src.TurnToAir();
                        break;
                    }
                }
            }
        }

        return new ApiResult(200, new
        {
            ok = true,
            chestIndex = idx,
            chestName = string.IsNullOrEmpty(chest.name) ? "Chest" : chest.name,
            depositedStacks,
            depositedItems,
        });
    }

    private static bool TryResolveTargetChest(Player p, JsonElement? body, bool requireNear, out int index, out Chest chest, out ApiResult error)
    {
        chest = null!;
        error = default!;
        int? reqIdx = GetOptionalInt(body, "chestIndex");
        if (reqIdx.HasValue)
        {
            index = reqIdx.Value;
        }
        else if (p.chest >= 0 && p.chest < Main.maxChests && Main.chest[p.chest] != null)
        {
            index = p.chest;
        }
        else
        {
            // Find nearest chest within 12 tiles
            int px = (int)(p.Center.X / 16f);
            int py = (int)(p.Bottom.Y / 16f);
            int bestIdx = -1;
            int bestDistSq = 12 * 12;
            for (int i = 0; i < Main.maxChests; i++)
            {
                Chest? ch = Main.chest[i];
                if (ch == null) continue;
                int dx = ch.x - px;
                int dy = ch.y - py;
                int d2 = dx * dx + dy * dy;
                if (d2 <= bestDistSq)
                {
                    bestDistSq = d2;
                    bestIdx = i;
                }
            }
            index = bestIdx;
        }

        if (index < 0 || index >= Main.maxChests || Main.chest[index] == null)
        {
            error = new ApiResult(404, new { error = "No open chest or nearby chest found (pass chestIndex or move closer)." });
            return false;
        }

        chest = Main.chest[index];
        if (requireNear)
        {
            int px = (int)(p.Center.X / 16f);
            int py = (int)(p.Bottom.Y / 16f);
            if (Math.Abs(chest.x - px) > 15 || Math.Abs(chest.y - py) > 15)
            {
                error = new ApiResult(409, new { error = $"Chest #{index} at ({chest.x}, {chest.y}) is too far away (player at {px}, {py})." });
                return false;
            }
        }
        return true;
    }

    private static System.Collections.Generic.List<object> SerializeChestItems(Chest chest)
    {
        var list = new System.Collections.Generic.List<object>();
        for (int s = 0; s < chest.item.Length; s++)
        {
            Item it = chest.item[s];
            if (it == null || it.IsAir) continue;
            list.Add(new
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
        return list;
    }

    private static bool TryGetSlot(Player p, string container, int slot, out Item item, out string? error)
    {
        item = new Item();
        error = null;
        string c = container.ToLowerInvariant();
        if (c == "modaccessory")
        {
            if (p.TryGetModPlayer<ModAccessorySlotPlayer>(out var sp) && slot >= 0 && slot < sp.SlotCount)
            {
                ModAccessorySlot ms = LoaderManager.Get<AccessorySlotLoader>().Get(slot, p);
                if (ms != null) { item = ms.FunctionalItem; return true; }
            }
            error = $"Invalid modAccessory slot {slot}.";
            return false;
        }

        if (!ResolveArray(p, c, out Item[] arr, out int offset, out int len))
        {
            error = $"Unknown container '{container}'. Use inventory, armor, accessories, socialArmor, socialAccessories, misc, piggyBank, safe, defendersForge, voidVault, modAccessory, or chest.";
            return false;
        }
        if (slot < 0 || slot >= len)
        {
            error = $"Slot {slot} out of range for '{container}' (0..{len - 1}).";
            return false;
        }
        item = arr[offset + slot];
        return true;
    }

    private static void SetSlot(Player p, string container, int slot, Item item)
    {
        string c = container.ToLowerInvariant();
        if (c == "modaccessory")
        {
            if (p.TryGetModPlayer<ModAccessorySlotPlayer>(out var sp) && slot >= 0 && slot < sp.SlotCount)
            {
                ModAccessorySlot ms = LoaderManager.Get<AccessorySlotLoader>().Get(slot, p);
                if (ms != null) ms.FunctionalItem = item;
            }
            return;
        }

        if (ResolveArray(p, c, out Item[] arr, out int offset, out int len) && slot >= 0 && slot < len)
            arr[offset + slot] = item;
    }

    private static int FindItemInContainer(Player p, string container, int itemType)
    {
        string c = container.ToLowerInvariant();
        if (c == "modaccessory")
        {
            if (p.TryGetModPlayer<ModAccessorySlotPlayer>(out var sp))
            {
                var loader = LoaderManager.Get<AccessorySlotLoader>();
                for (int i = 0; i < sp.SlotCount; i++)
                {
                    Item fi = loader.Get(i, p).FunctionalItem;
                    if (!fi.IsAir && fi.type == itemType) return i;
                }
            }
            return -1;
        }

        if (!ResolveArray(p, c, out Item[] arr, out int offset, out int len))
            return -1;

        for (int i = 0; i < len; i++)
        {
            Item it = arr[offset + i];
            if (it != null && !it.IsAir && it.type == itemType)
                return i;
        }
        return -1;
    }

    private static bool ResolveArray(Player p, string lowerContainer, out Item[] arr, out int offset, out int len)
    {
        switch (lowerContainer)
        {
            case "inventory": arr = p.inventory; offset = 0; len = 58; return true;
            case "armor": arr = p.armor; offset = 0; len = 3; return true;
            case "accessories": arr = p.armor; offset = 3; len = 7; return true;
            case "socialarmor": arr = p.armor; offset = 10; len = 3; return true;
            case "socialaccessories": arr = p.armor; offset = 13; len = 7; return true;
            case "misc": arr = p.miscEquips; offset = 0; len = 5; return true;
            case "piggybank": arr = p.bank.item; offset = 0; len = p.bank.item.Length; return true;
            case "safe": arr = p.bank2.item; offset = 0; len = p.bank2.item.Length; return true;
            case "defendersforge": arr = p.bank3.item; offset = 0; len = p.bank3.item.Length; return true;
            case "voidvault": arr = p.bank4.item; offset = 0; len = p.bank4.item.Length; return true;
            case "chest":
                if (p.chest >= 0 && p.chest < Main.maxChests && Main.chest[p.chest] != null)
                {
                    arr = Main.chest[p.chest].item;
                    offset = 0;
                    len = arr.Length;
                    return true;
                }
                arr = Array.Empty<Item>(); offset = 0; len = 0; return false;
            default: arr = Array.Empty<Item>(); offset = 0; len = 0; return false;
        }
    }

    private static int FindFirstEmptyInventorySlot(Player p)
    {
        for (int i = 0; i < 50; i++)
        {
            if (p.inventory[i].IsAir) return i;
        }
        return -1;
    }

    private static void Swap(ref Item a, ref Item b) => (a, b) = (b, a);

    private static int? GetOptionalInt(JsonElement? body, string name)
    {
        if (body == null || body.Value.ValueKind != JsonValueKind.Object) return null;
        return body.Value.TryGetProperty(name, out var prop) && prop.TryGetInt32(out int v) ? v : null;
    }

    private static string? GetOptionalString(JsonElement? body, string name)
    {
        if (body == null || body.Value.ValueKind != JsonValueKind.Object) return null;
        return body.Value.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
    }
}
