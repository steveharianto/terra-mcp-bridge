#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerraMcpBridge;

public static class CraftingActions
{
    public static ApiResult HandleListRecipes(string? query, bool craftableOnly, int limit)
    {
        if (Main.dedServ || Main.LocalPlayer == null || !Main.LocalPlayer.active)
            return new ApiResult(409, new { error = "No active local player in this session." });

        limit = Math.Clamp(limit, 1, 200);
        Player p = Main.LocalPlayer;
        p.AdjTiles();
        Recipe.FindRecipes(canDelayCheck: false);

        var craftableSet = new HashSet<int>();
        for (int i = 0; i < Main.numAvailableRecipes; i++)
        {
            craftableSet.Add(Main.availableRecipe[i]);
        }

        string q = (query ?? string.Empty).Trim();
        bool hasQuery = q.Length > 0;
        var results = new List<object>();
        int totalMatches = 0;

        for (int idx = 0; idx < Recipe.numRecipes; idx++)
        {
            Recipe r = Main.recipe[idx];
            if (r == null || r.createItem == null || r.createItem.IsAir || r.createItem.type <= 0)
                continue;

            bool isCraftable = craftableSet.Contains(idx);
            if (craftableOnly && !isCraftable)
                continue;

            string itemName = r.createItem.Name;
            string internalId = PlayerAndWorldActions.FormatItemInternalId(r.createItem.type);
            if (hasQuery &&
                !itemName.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !internalId.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            totalMatches++;
            if (results.Count < limit)
            {
                results.Add(SerializeRecipe(idx, r, isCraftable, internalId));
            }
        }

        return new ApiResult(200, new
        {
            ok = true,
            craftableOnly,
            query = hasQuery ? q : null,
            totalCraftable = craftableSet.Count,
            totalMatches,
            returned = results.Count,
            recipes = results,
        });
    }

    public static ApiResult HandleCraft(JsonElement? body)
    {
        if (Main.netMode == NetmodeID.MultiplayerClient)
            return new ApiResult(409, new { error = "Live crafting is only supported in Singleplayer (or host)." });
        if (Main.dedServ || Main.LocalPlayer == null || !Main.LocalPlayer.active)
            return new ApiResult(409, new { error = "No active local player in this session." });

        int? recipeIndexArg = GetOptionalInt(body, "recipeIndex");
        string? itemSpec = GetOptionalString(body, "item");
        int count = Math.Clamp(GetOptionalInt(body, "count") ?? 1, 1, 999);

        if (!recipeIndexArg.HasValue && string.IsNullOrWhiteSpace(itemSpec))
            return new ApiResult(400, new { error = "Provide either 'recipeIndex' or 'item'." });

        Player p = Main.LocalPlayer;
        p.AdjTiles();
        Recipe.FindRecipes(canDelayCheck: false);

        int targetIndex = -1;
        if (recipeIndexArg.HasValue)
        {
            int idx = recipeIndexArg.Value;
            if (idx < 0 || idx >= Recipe.numRecipes)
                return new ApiResult(400, new { error = $"recipeIndex {idx} out of range (0..{Recipe.numRecipes - 1})." });
            targetIndex = idx;
        }
        else
        {
            int resolvedType = -1;
            if (PlayerAndWorldActions.TryResolveItem(itemSpec!, out int rt, out _, out _))
                resolvedType = rt;

            // Prefer a currently craftable recipe matching this item
            for (int i = 0; i < Main.numAvailableRecipes; i++)
            {
                int idx = Main.availableRecipe[i];
                Recipe r = Main.recipe[idx];
                if (r?.createItem == null || r.createItem.IsAir) continue;
                if ((resolvedType > 0 && r.createItem.type == resolvedType) ||
                    r.createItem.Name.Equals(itemSpec!.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    targetIndex = idx;
                    break;
                }
            }

            // Fallback: find any matching recipe so we can report missing ingredients/stations
            if (targetIndex < 0)
            {
                for (int idx = 0; idx < Recipe.numRecipes; idx++)
                {
                    Recipe r = Main.recipe[idx];
                    if (r?.createItem == null || r.createItem.IsAir) continue;
                    if ((resolvedType > 0 && r.createItem.type == resolvedType) ||
                        r.createItem.Name.Equals(itemSpec!.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        targetIndex = idx;
                        break;
                    }
                }
            }

            if (targetIndex < 0)
                return new ApiResult(404, new { error = $"No recipe found for item '{itemSpec}'." });
        }

        Recipe targetRecipe = Main.recipe[targetIndex];
        string itemName = targetRecipe.createItem.Name;
        string internalId = PlayerAndWorldActions.FormatItemInternalId(targetRecipe.createItem.type);

        if (!IsRecipeAvailable(targetIndex))
        {
            return new ApiResult(409, new
            {
                error = $"Cannot craft '{itemName}' right now (missing ingredients or required crafting station).",
                recipe = SerializeRecipe(targetIndex, targetRecipe, false, internalId),
            });
        }

        int craftedTimes = 0;
        int totalReceived = 0;
        int droppedOnGround = 0;
        string? stoppedEarly = null;

        for (int i = 0; i < count; i++)
        {
            p.AdjTiles();
            Recipe.FindRecipes(canDelayCheck: false);
            if (!IsRecipeAvailable(targetIndex))
            {
                stoppedEarly = "ran_out_of_ingredients_or_station";
                break;
            }

            Item crafted = targetRecipe.createItem.Clone();
            crafted.Prefix(-1);
            int expectedStack = crafted.stack;

            targetRecipe.Create();

            Item leftover = p.GetItem(p.whoAmI, crafted, GetItemSettings.GetItemInDropItemCheck);
            if (!leftover.IsAir && leftover.stack > 0)
            {
                Item.NewItem(
                    p.GetSource_Misc("TerraMcpBridgeCraft"),
                    p.getRect(),
                    leftover.type,
                    leftover.stack,
                    prefixGiven: leftover.prefix);
                droppedOnGround += leftover.stack;
            }

            craftedTimes++;
            totalReceived += expectedStack;
        }

        Recipe.FindRecipes(canDelayCheck: false);

        if (!Main.dedServ)
            Main.NewText($"[TerraMcpBridge] Crafted {totalReceived}x {itemName}", 120, 220, 180);

        return new ApiResult(200, new
        {
            ok = true,
            recipeIndex = targetIndex,
            item = itemName,
            internalId,
            craftedCount = craftedTimes,
            totalItemsReceived = totalReceived,
            droppedOnGround,
            stoppedEarlyReason = stoppedEarly,
        });
    }

    private static bool IsRecipeAvailable(int recipeIndex)
    {
        for (int i = 0; i < Main.numAvailableRecipes; i++)
        {
            if (Main.availableRecipe[i] == recipeIndex)
                return true;
        }
        return false;
    }

    private static object SerializeRecipe(int index, Recipe r, bool isCraftable, string internalId)
    {
        var reqTiles = new List<string>();
        foreach (int tid in r.requiredTile)
        {
            if (tid < 0) continue;
            ModTile? mt = TileLoader.GetTile(tid);
            string name = mt != null
                ? $"{mt.Mod.Name}:{mt.Name}"
                : (TileID.Search.TryGetName(tid, out string vn) ? vn : $"Tile_{tid}");
            reqTiles.Add(name);
        }

        var ingredients = new List<object>();
        foreach (Item ing in r.requiredItem)
        {
            if (ing == null || ing.IsAir || ing.type <= 0) continue;
            ingredients.Add(new
            {
                item = ing.Name,
                internalId = PlayerAndWorldActions.FormatItemInternalId(ing.type),
                stack = ing.stack,
            });
        }

        return new
        {
            index,
            item = r.createItem.Name,
            internalId,
            stack = r.createItem.stack,
            craftable = isCraftable,
            requiredTiles = reqTiles,
            ingredients,
        };
    }

    private static int? GetOptionalInt(JsonElement? body, string name) =>
        body.HasValue && body.Value.ValueKind == JsonValueKind.Object &&
        body.Value.TryGetProperty(name, out var prop) && prop.TryGetInt32(out int v)
            ? v
            : null;

    private static string? GetOptionalString(JsonElement? body, string name) =>
        body.HasValue && body.Value.ValueKind == JsonValueKind.Object &&
        body.Value.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
}
