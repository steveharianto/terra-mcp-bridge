#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using Terraria;
using Terraria.DataStructures;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerraMcpBridge;

public static class WorldBuilders
{
    public static ApiResult HandleClearRect(JsonElement? body)
    {
        if (TryGuardWrite(out var err)) return err;

        int? argX = GetOptionalInt(body, "x");
        int? argY = GetOptionalInt(body, "y");
        int width = Math.Clamp(GetOptionalInt(body, "width") ?? 40, 1, 400);
        int height = Math.Clamp(GetOptionalInt(body, "height") ?? 25, 1, 200);
        bool relativeToPlayer = GetOptionalBool(body, "relativeToPlayer") ?? (!argX.HasValue || !argY.HasValue);
        bool clearWalls = GetOptionalBool(body, "clearWalls") ?? false;
        bool clearLiquids = GetOptionalBool(body, "clearLiquids") ?? true;
        bool protectChests = GetOptionalBool(body, "protectChests") ?? true;

        int startX;
        int startY;
        if (relativeToPlayer)
        {
            if (!TryGetPlayerFeetTile(out int feetX, out int feetY))
                return new ApiResult(409, new { error = "No active local player for relative placement." });

            int centerX = feetX + (argX ?? 0);
            int bottomY = feetY + (argY ?? 0); // bottom aligns right above the floor under player's feet
            startX = centerX - width / 2;
            startY = bottomY - height;
        }
        else
        {
            startX = argX ?? 0;
            startY = argY ?? 0;
        }

        if (!ClampRect(startX, startY, width, height, out int x0, out int y0, out int w, out int h))
            return new ApiResult(400, new { error = "Target rectangle is outside world bounds." });

        BridgeSystem.UndoStack.Capture("clear_rect", x0, y0, w, h);
        var protectedTEs = protectChests ? BuildProtectedTileEntitySet() : null;

        int clearedTiles = 0;
        int skippedProtected = 0;
        for (int ty = y0; ty < y0 + h; ty++)
        {
            for (int tx = x0; tx < x0 + w; tx++)
            {
                if (SafeClearTile(tx, ty, clearWalls, clearLiquids, protectChests, protectedTEs, ref skippedProtected))
                    clearedTiles++;
            }
        }

        ReframeAndSync(x0, y0, w, h, $"Cleared {w}x{h} ({clearedTiles} tiles)");

        return new ApiResult(200, new
        {
            ok = true,
            x = x0,
            y = y0,
            width = w,
            height = h,
            relativeToPlayer,
            clearedTiles,
            skippedProtected,
            undoSnapshots = BridgeSystem.UndoStack.Count,
        });
    }

    public static ApiResult HandlePlaceTile(JsonElement? body)
    {
        if (TryGuardWrite(out var err)) return err;

        int? argX = GetOptionalInt(body, "x");
        int? argY = GetOptionalInt(body, "y");
        int width = Math.Clamp(GetOptionalInt(body, "width") ?? 1, 1, 400);
        int height = Math.Clamp(GetOptionalInt(body, "height") ?? 1, 1, 200);
        bool relativeToPlayer = GetOptionalBool(body, "relativeToPlayer") ?? (!argX.HasValue || !argY.HasValue);

        string? tileSpec = GetOptionalString(body, "tile");
        string? wallSpec = GetOptionalString(body, "wall");
        string? liquidSpec = GetOptionalString(body, "liquid");
        bool clearTile = GetOptionalBool(body, "clearTile") ?? false;
        bool clearWall = GetOptionalBool(body, "clearWall") ?? false;
        bool protectChests = GetOptionalBool(body, "protectChests") ?? true;

        bool hasTile = !string.IsNullOrWhiteSpace(tileSpec);
        bool hasWall = !string.IsNullOrWhiteSpace(wallSpec);
        bool hasLiquid = !string.IsNullOrWhiteSpace(liquidSpec);

        if (!hasTile && !hasWall && !hasLiquid && !clearTile && !clearWall)
            return new ApiResult(400, new { error = "Specify at least one of: tile, wall, liquid, clearTile, clearWall." });

        ushort tileType = 0;
        string? resolvedTile = null;
        if (hasTile && !TryResolveTile(tileSpec!, out tileType, out resolvedTile))
            return new ApiResult(400, new { error = $"Unknown tile '{tileSpec}'. Use a vanilla name/ID (e.g. 'GrayBrick', '19') or 'ModName:TileName'." });

        ushort wallType = 0;
        string? resolvedWall = null;
        if (hasWall && !TryResolveWall(wallSpec!, out wallType, out resolvedWall))
            return new ApiResult(400, new { error = $"Unknown wall '{wallSpec}'. Use a vanilla name/ID (e.g. 'Wood', '4') or 'ModName:WallName'." });

        int liquidType = LiquidID.Water;
        byte liquidAmount = 0;
        if (hasLiquid && !TryParseLiquid(liquidSpec!, out liquidType, out liquidAmount))
            return new ApiResult(400, new { error = $"Unknown liquid '{liquidSpec}'. Use water, lava, honey, shimmer, or none." });

        int startX;
        int startY;
        if (relativeToPlayer)
        {
            if (!TryGetPlayerFeetTile(out int feetX, out int feetY))
                return new ApiResult(409, new { error = "No active local player for relative placement." });

            startX = feetX + (argX ?? 0);
            startY = feetY + (argY ?? 0);
        }
        else
        {
            startX = argX ?? 0;
            startY = argY ?? 0;
        }

        if (!ClampRect(startX, startY, width, height, out int x0, out int y0, out int w, out int h))
            return new ApiResult(400, new { error = "Target rectangle is outside world bounds." });

        BridgeSystem.UndoStack.Capture("place_tile", x0, y0, w, h);
        var protectedTEs = protectChests ? BuildProtectedTileEntitySet() : null;

        int modifiedTiles = 0;
        int skippedProtected = 0;
        for (int ty = y0; ty < y0 + h; ty++)
        {
            for (int tx = x0; tx < x0 + w; tx++)
            {
                if (protectChests && IsProtected(tx, ty, protectedTEs))
                {
                    skippedProtected++;
                    continue;
                }

                Tile t = Main.tile[tx, ty];
                if (clearTile)
                {
                    t.HasTile = false;
                    t.Slope = SlopeType.Solid;
                    t.IsHalfBlock = false;
                }
                else if (hasTile)
                {
                    SetTileDirect(tx, ty, tileType);
                }

                if (clearWall)
                    t.WallType = 0;
                else if (hasWall)
                    t.WallType = wallType;

                if (hasLiquid)
                {
                    t.LiquidType = liquidType;
                    t.LiquidAmount = liquidAmount;
                }

                modifiedTiles++;
            }
        }

        string label = resolvedTile ?? resolvedWall ?? liquidSpec ?? "edit";
        ReframeAndSync(x0, y0, w, h, $"Updated {w}x{h} ({label})");

        return new ApiResult(200, new
        {
            ok = true,
            x = x0,
            y = y0,
            width = w,
            height = h,
            relativeToPlayer,
            resolvedTile,
            resolvedWall,
            liquid = hasLiquid ? liquidSpec : null,
            modifiedTiles,
            skippedProtected,
            undoSnapshots = BridgeSystem.UndoStack.Count,
        });
    }

    public static ApiResult HandleBuildArena(JsonElement? body)
    {
        if (TryGuardWrite(out var err)) return err;

        int? argX = GetOptionalInt(body, "x");
        int? argY = GetOptionalInt(body, "y");
        int width = Math.Clamp(GetOptionalInt(body, "width") ?? 140, 20, 400);
        int height = Math.Clamp(GetOptionalInt(body, "height") ?? 70, 16, 200);
        bool relativeToPlayer = GetOptionalBool(body, "relativeToPlayer") ?? (!argX.HasValue || !argY.HasValue);
        int platformSpacing = Math.Clamp(GetOptionalInt(body, "platformSpacing") ?? 14, 4, 40);
        int platformStyle = Math.Max(0, GetOptionalInt(body, "platformStyle") ?? 0);
        string? borderTileSpec = GetOptionalString(body, "borderTile");
        bool clearWalls = GetOptionalBool(body, "clearWalls") ?? false;
        bool clearLiquids = GetOptionalBool(body, "clearLiquids") ?? true;
        bool addBuffs = GetOptionalBool(body, "addBuffs") ?? true;
        bool protectChests = GetOptionalBool(body, "protectChests") ?? true;

        bool hasBorder = !string.IsNullOrWhiteSpace(borderTileSpec);
        ushort borderTileType = 0;
        string? resolvedBorder = null;
        if (hasBorder && !TryResolveTile(borderTileSpec!, out borderTileType, out resolvedBorder))
            return new ApiResult(400, new { error = $"Unknown borderTile '{borderTileSpec}'." });

        int startX;
        int startY;
        if (relativeToPlayer)
        {
            if (!TryGetPlayerFeetTile(out int feetX, out int feetY))
                return new ApiResult(409, new { error = "No active local player for relative placement." });

            int centerX = feetX + (argX ?? 0);
            int bottomY = feetY + (argY ?? 0);
            startX = centerX - width / 2;
            startY = bottomY - height;
        }
        else
        {
            startX = argX ?? 0;
            startY = argY ?? 0;
        }

        if (!ClampRect(startX, startY, width, height, out int x0, out int y0, out int w, out int h))
            return new ApiResult(400, new { error = "Target arena rectangle is outside world bounds." });

        int x1 = x0 + w;
        int y1 = y0 + h;

        BridgeSystem.UndoStack.Capture("build_arena", x0, y0, w, h);
        var protectedTEs = protectChests ? BuildProtectedTileEntitySet() : null;

        int clearedTiles = 0;
        int skippedProtected = 0;
        for (int ty = y0; ty < y1; ty++)
        {
            for (int tx = x0; tx < x1; tx++)
            {
                if (SafeClearTile(tx, ty, clearWalls, clearLiquids, protectChests, protectedTEs, ref skippedProtected))
                    clearedTiles++;
            }
        }

        if (hasBorder)
        {
            for (int tx = x0; tx < x1; tx++)
            {
                if (!protectChests || !IsProtected(tx, y0, protectedTEs))
                    SetTileDirect(tx, y0, borderTileType);
                if (!protectChests || !IsProtected(tx, y1 - 1, protectedTEs))
                    SetTileDirect(tx, y1 - 1, borderTileType);
            }
            for (int ty = y0; ty < y1; ty++)
            {
                if (!protectChests || !IsProtected(x0, ty, protectedTEs))
                    SetTileDirect(x0, ty, borderTileType);
                if (!protectChests || !IsProtected(x1 - 1, ty, protectedTEs))
                    SetTileDirect(x1 - 1, ty, borderTileType);
            }
        }

        int innerX0 = hasBorder ? x0 + 1 : x0;
        int innerX1 = hasBorder ? x1 - 1 : x1;
        int innerBottom = hasBorder ? y1 - 2 : y1 - 1;
        int innerTop = hasBorder ? y0 + 5 : y0 + 4;

        int platformsPlaced = 0;
        int platformRows = 0;
        var rowYs = new List<int>();

        for (int rowY = innerBottom - platformSpacing; rowY >= innerTop; rowY -= platformSpacing)
        {
            platformRows++;
            rowYs.Add(rowY);
            for (int tx = innerX0; tx < innerX1; tx++)
            {
                if (protectChests && IsProtected(tx, rowY, protectedTEs))
                    continue;
                if (WorldGen.PlaceTile(tx, rowY, TileID.Platforms, mute: true, forced: true, style: platformStyle))
                    platformsPlaced++;
            }
        }

        int buffsPlaced = 0;
        if (addBuffs)
        {
            const int buffStride = 40;
            for (int r = 0; r < rowYs.Count; r++)
            {
                int rowY = rowYs[r];
                int slotIdx = 0;
                for (int tx = innerX0 + 12; tx < innerX1 - 12; tx += buffStride)
                {
                    if (rowY - 1 > y0 + 1 && !IsProtected(tx, rowY - 1, protectedTEs))
                    {
                        if (slotIdx % 2 == 0)
                        {
                            if (WorldGen.PlaceObject(tx, rowY - 1, TileID.Campfire, mute: true))
                                buffsPlaced++;
                        }
                        else
                        {
                            if (WorldGen.PlaceObject(tx, rowY - 1, TileID.CatBast, mute: true))
                                buffsPlaced++;
                        }

                        int torchX = tx + 4;
                        if (torchX < innerX1 - 2 && !Main.tile[torchX, rowY - 1].HasTile)
                        {
                            if (WorldGen.PlaceTile(torchX, rowY - 1, TileID.Torches, mute: true, forced: true))
                                buffsPlaced++;
                        }
                    }

                    if (rowY + 2 < y1 - 1 && !IsProtected(tx, rowY + 1, protectedTEs))
                    {
                        int lanternStyle = slotIdx % 2 == 0 ? 9 : 7; // 9 = Heart Lantern, 7 = Star in a Bottle
                        if (WorldGen.PlaceObject(tx, rowY + 1, TileID.HangingLanterns, mute: true, style: lanternStyle))
                            buffsPlaced++;
                    }
                    slotIdx++;
                }
            }

            // Place Sunflowers on the arena floor every ~50 tiles
            int floorY = y1 - 1;
            if (floorY - 4 >= y0 + 1)
            {
                for (int tx = innerX0 + 15; tx < innerX1 - 15; tx += 50)
                {
                    if (protectChests && (IsProtected(tx, floorY, protectedTEs) || IsProtected(tx + 1, floorY, protectedTEs)))
                        continue;

                    SetTileDirect(tx, floorY, TileID.Grass);
                    SetTileDirect(tx + 1, floorY, TileID.Grass);
                    if (WorldGen.PlaceObject(tx, floorY - 1, TileID.Sunflower, mute: true))
                        buffsPlaced++;
                }
            }
        }

        ReframeAndSync(x0, y0, w, h, $"Built {w}x{h} arena ({platformRows} platform rows, {buffsPlaced} buffs)");

        return new ApiResult(200, new
        {
            ok = true,
            x = x0,
            y = y0,
            width = w,
            height = h,
            relativeToPlayer,
            borderTile = resolvedBorder,
            platformRows,
            platformsPlaced,
            buffsPlaced,
            clearedTiles,
            skippedProtected,
            undoSnapshots = BridgeSystem.UndoStack.Count,
        });
    }

    public static ApiResult HandleBuildSkybridge(JsonElement? body)
    {
        if (TryGuardWrite(out var err)) return err;

        int? argX = GetOptionalInt(body, "x");
        int? argY = GetOptionalInt(body, "y");
        int length = Math.Clamp(GetOptionalInt(body, "length") ?? 400, 20, 1200);
        string direction = (GetOptionalString(body, "direction") ?? "center").Trim().ToLowerInvariant();
        bool relativeToPlayer = GetOptionalBool(body, "relativeToPlayer") ?? (!argX.HasValue || !argY.HasValue);
        string material = (GetOptionalString(body, "material") ?? "Asphalt").Trim();
        int clearHeadroom = Math.Clamp(GetOptionalInt(body, "clearHeadroom") ?? 10, 0, 40);
        bool addBuffs = GetOptionalBool(body, "addBuffs") ?? true;
        bool protectChests = GetOptionalBool(body, "protectChests") ?? true;

        bool isPlatform = material.Equals("platform", StringComparison.OrdinalIgnoreCase) ||
                          material.Equals("platforms", StringComparison.OrdinalIgnoreCase);
        ushort tileType = TileID.Platforms;
        string resolvedMaterial = "Terraria:Platforms";
        if (!isPlatform)
        {
            if (material.Equals("asphalt", StringComparison.OrdinalIgnoreCase))
            {
                tileType = TileID.Asphalt;
                resolvedMaterial = "Terraria:Asphalt";
            }
            else if (!TryResolveTile(material, out tileType, out resolvedMaterial))
            {
                return new ApiResult(400, new { error = $"Unknown material '{material}'." });
            }
        }

        int anchorX;
        int bridgeY;
        if (relativeToPlayer)
        {
            if (!TryGetPlayerFeetTile(out int feetX, out int feetY))
                return new ApiResult(409, new { error = "No active local player for relative placement." });

            anchorX = feetX + (argX ?? 0);
            bridgeY = feetY + (argY ?? 0);
        }
        else
        {
            anchorX = argX ?? 0;
            bridgeY = argY ?? 0;
        }

        int startX = direction switch
        {
            "right" => anchorX,
            "left" => anchorX - length,
            _ => anchorX - length / 2,
        };

        int topY = bridgeY - clearHeadroom;
        int totalH = clearHeadroom + 1;
        if (!ClampRect(startX, topY, length, totalH, out int x0, out int y0, out int w, out int h))
            return new ApiResult(400, new { error = "Skybridge is outside world bounds." });

        bridgeY = Math.Clamp(bridgeY, y0, y0 + h - 1);

        BridgeSystem.UndoStack.Capture("build_skybridge", x0, y0, w, h);
        var protectedTEs = protectChests ? BuildProtectedTileEntitySet() : null;

        int clearedTiles = 0;
        int skippedProtected = 0;
        for (int ty = y0; ty < bridgeY; ty++)
        {
            for (int tx = x0; tx < x0 + w; tx++)
            {
                if (SafeClearTile(tx, ty, false, true, protectChests, protectedTEs, ref skippedProtected))
                    clearedTiles++;
            }
        }

        int placedTiles = 0;
        for (int tx = x0; tx < x0 + w; tx++)
        {
            if (protectChests && IsProtected(tx, bridgeY, protectedTEs))
            {
                skippedProtected++;
                continue;
            }

            if (isPlatform)
            {
                Tile bt = Main.tile[tx, bridgeY];
                bt.HasTile = false;
                if (WorldGen.PlaceTile(tx, bridgeY, TileID.Platforms, mute: true, forced: true))
                    placedTiles++;
            }
            else
            {
                SetTileDirect(tx, bridgeY, tileType);
                placedTiles++;
            }
        }

        int buffsPlaced = 0;
        if (addBuffs && clearHeadroom >= 3)
        {
            for (int tx = x0 + 16; tx < x0 + w - 16; tx += 40)
            {
                if (protectChests && IsProtected(tx, bridgeY - 1, protectedTEs))
                    continue;
                if (WorldGen.PlaceObject(tx, bridgeY - 1, TileID.Campfire, mute: true))
                    buffsPlaced++;
                if (tx + 4 < x0 + w - 2 && WorldGen.PlaceTile(tx + 4, bridgeY - 1, TileID.Torches, mute: true, forced: true))
                    buffsPlaced++;
            }
        }

        ReframeAndSync(x0, y0, w, h, $"Built {w}-tile skybridge ({resolvedMaterial})");

        return new ApiResult(200, new
        {
            ok = true,
            x = x0,
            y = bridgeY,
            length = w,
            direction,
            material = resolvedMaterial,
            clearHeadroom,
            placedTiles,
            clearedTiles,
            buffsPlaced,
            skippedProtected,
            undoSnapshots = BridgeSystem.UndoStack.Count,
        });
    }

    public static ApiResult HandleDigHellevator(JsonElement? body)
    {
        if (TryGuardWrite(out var err)) return err;

        int? argX = GetOptionalInt(body, "x");
        int? argStartY = GetOptionalInt(body, "startY");
        int endY = GetOptionalInt(body, "endY") ?? Main.UnderworldLayer;
        int shaftWidth = Math.Clamp(GetOptionalInt(body, "shaftWidth") ?? 4, 2, 10);
        bool relativeToPlayer = GetOptionalBool(body, "relativeToPlayer") ?? !argX.HasValue;
        string liningSpec = GetOptionalString(body, "liningTile") ?? "GrayBrick";
        bool addTorches = GetOptionalBool(body, "addTorches") ?? true;
        bool addRope = GetOptionalBool(body, "addRope") ?? false;
        bool protectChests = GetOptionalBool(body, "protectChests") ?? true;

        bool hasLining = !string.IsNullOrWhiteSpace(liningSpec);
        ushort liningType = 0;
        string? resolvedLining = null;
        if (hasLining && !TryResolveTile(liningSpec, out liningType, out resolvedLining))
            return new ApiResult(400, new { error = $"Unknown liningTile '{liningSpec}'." });

        int shaftX;
        int startY;
        if (relativeToPlayer)
        {
            if (!TryGetPlayerFeetTile(out int feetX, out int feetY))
                return new ApiResult(409, new { error = "No active local player for relative placement." });

            shaftX = feetX + (argX ?? 4); // default 4 tiles beside the player
            startY = argStartY ?? feetY;
        }
        else
        {
            shaftX = argX ?? Main.spawnTileX;
            startY = argStartY ?? (int)Main.worldSurface;
        }

        if (endY <= startY)
            return new ApiResult(400, new { error = $"endY ({endY}) must be greater than startY ({startY})." });

        int pad = hasLining ? 1 : 0;
        if (!ClampRect(shaftX - pad, startY, shaftWidth + pad * 2, endY - startY, out int x0, out int y0, out int w, out int h))
            return new ApiResult(400, new { error = "Hellevator bounds are outside world bounds." });

        int innerX0 = hasLining ? x0 + 1 : x0;
        int innerX1 = hasLining ? x0 + w - 1 : x0 + w;

        BridgeSystem.UndoStack.Capture("dig_hellevator", x0, y0, w, h);
        var protectedTEs = protectChests ? BuildProtectedTileEntitySet() : null;

        int clearedTiles = 0;
        int skippedProtected = 0;
        for (int ty = y0; ty < y0 + h; ty++)
        {
            if (hasLining)
            {
                if (!protectChests || !IsProtected(x0, ty, protectedTEs))
                    SetTileDirect(x0, ty, liningType);
                if (!protectChests || !IsProtected(x0 + w - 1, ty, protectedTEs))
                    SetTileDirect(x0 + w - 1, ty, liningType);
            }

            for (int tx = innerX0; tx < innerX1; tx++)
            {
                if (SafeClearTile(tx, ty, false, true, protectChests, protectedTEs, ref skippedProtected))
                    clearedTiles++;
            }
        }

        int torchesPlaced = 0;
        int ropePlaced = 0;
        int ropeX = innerX0 + shaftWidth / 2;
        for (int ty = y0; ty < y0 + h; ty++)
        {
            if (addRope && ropeX < innerX1 && !IsProtected(ropeX, ty, protectedTEs))
            {
                if (WorldGen.PlaceTile(ropeX, ty, TileID.Rope, mute: true, forced: true))
                    ropePlaced++;
            }

            if (addTorches && (ty - y0) % 12 == 2 && innerX0 < innerX1 && !IsProtected(innerX0, ty, protectedTEs))
            {
                if (WorldGen.PlaceTile(innerX0, ty, TileID.Torches, mute: true, forced: true))
                    torchesPlaced++;
            }
        }

        ReframeAndSync(x0, y0, w, h, $"Dug hellevator ({w}x{h}) from y={y0} to {y0 + h}");

        return new ApiResult(200, new
        {
            ok = true,
            x = innerX0,
            startY = y0,
            endY = y0 + h,
            shaftWidth = innerX1 - innerX0,
            liningTile = resolvedLining,
            clearedTiles,
            torchesPlaced,
            ropePlaced,
            skippedProtected,
            undoSnapshots = BridgeSystem.UndoStack.Count,
        });
    }

    public static ApiResult HandleBuildNpcHouses(JsonElement? body)
    {
        if (TryGuardWrite(out var err)) return err;

        int? argX = GetOptionalInt(body, "x");
        int? argY = GetOptionalInt(body, "y");
        int count = Math.Clamp(GetOptionalInt(body, "count") ?? 4, 1, 20);
        bool relativeToPlayer = GetOptionalBool(body, "relativeToPlayer") ?? (!argX.HasValue || !argY.HasValue);
        string wallTileSpec = GetOptionalString(body, "wallTile") ?? "WoodBlock";
        string bgWallSpec = GetOptionalString(body, "bgWall") ?? "Wood";
        bool protectChests = GetOptionalBool(body, "protectChests") ?? true;

        if (!TryResolveTile(wallTileSpec, out ushort blockType, out string resolvedBlock))
            return new ApiResult(400, new { error = $"Unknown wallTile '{wallTileSpec}'." });
        if (!TryResolveWall(bgWallSpec, out ushort bgWallType, out string resolvedBgWall))
            return new ApiResult(400, new { error = $"Unknown bgWall '{bgWallSpec}'." });

        // Each house: 9 wide x 8 tall exterior (72 tiles >= 60 valid min), shared 1-tile party wall => stride 8.
        const int houseW = 9;
        const int houseH = 8;
        const int stride = houseW - 1;
        int totalW = count * stride + 1;

        int startX;
        int floorY;
        if (relativeToPlayer)
        {
            if (!TryGetPlayerFeetTile(out int feetX, out int feetY))
                return new ApiResult(409, new { error = "No active local player for relative placement." });

            startX = feetX + (argX ?? 6);
            floorY = feetY + (argY ?? 0);
        }
        else
        {
            startX = argX ?? Main.spawnTileX;
            floorY = argY ?? Main.spawnTileY;
        }

        int topY = floorY - (houseH - 1);
        if (!ClampRect(startX, topY, totalW, houseH, out int x0, out int y0, out int w, out int h) || w < houseW || h < houseH)
            return new ApiResult(400, new { error = "NPC housing strip is outside world bounds." });

        BridgeSystem.UndoStack.Capture("build_npc_houses", x0, y0, w, h);
        var protectedTEs = protectChests ? BuildProtectedTileEntitySet() : null;

        int skippedProtected = 0;
        for (int ty = y0; ty < y0 + h; ty++)
        {
            for (int tx = x0; tx < x0 + w; tx++)
            {
                SafeClearTile(tx, ty, true, true, protectChests, protectedTEs, ref skippedProtected);
            }
        }

        int housesBuilt = 0;
        for (int i = 0; i < count; i++)
        {
            int hx = x0 + i * stride;
            if (hx + houseW > x0 + w)
                break;

            int hy = y0;
            int hBottom = hy + houseH - 1;
            int hRight = hx + houseW - 1;

            // Interior background wall
            for (int ty = hy + 1; ty < hBottom; ty++)
            {
                for (int tx = hx + 1; tx < hRight; tx++)
                {
                    if (protectChests && IsProtected(tx, ty, protectedTEs))
                        continue;
                    Tile wt = Main.tile[tx, ty];
                    wt.WallType = bgWallType;
                }
            }

            // Ceiling & floor
            for (int tx = hx; tx <= hRight; tx++)
            {
                if (!protectChests || !IsProtected(tx, hy, protectedTEs))
                    SetTileDirect(tx, hy, blockType);

                // Leave 2 platforms centered in the floor? Keep solid so doors/furniture sit cleanly.
                if (!protectChests || !IsProtected(tx, hBottom, protectedTEs))
                    SetTileDirect(tx, hBottom, blockType);
            }

            // Left & right walls (leaving 3-tile doorway gap at bottom)
            for (int ty = hy; ty < hBottom; ty++)
            {
                bool isDoorGap = ty >= hBottom - 3;
                if (!isDoorGap)
                {
                    if (!protectChests || !IsProtected(hx, ty, protectedTEs))
                        SetTileDirect(hx, ty, blockType);
                    if (!protectChests || !IsProtected(hRight, ty, protectedTEs))
                        SetTileDirect(hRight, ty, blockType);
                }
            }

            // Place Closed Doors on exterior sides (and shared walls)
            WorldGen.PlaceObject(hx, hBottom - 1, TileID.ClosedDoor, mute: true);
            if (i == count - 1)
                WorldGen.PlaceObject(hRight, hBottom - 1, TileID.ClosedDoor, mute: true);

            // Furniture: Work Bench (2 wide) + Chair + Torch
            WorldGen.PlaceObject(hx + 3, hBottom - 1, TileID.WorkBenches, mute: true);
            WorldGen.PlaceObject(hx + 6, hBottom - 1, TileID.Chairs, mute: true, direction: -1);
            WorldGen.PlaceTile(hx + 4, hy + 2, TileID.Torches, mute: true, forced: true);

            housesBuilt++;
        }

        ReframeAndSync(x0, y0, w, h, $"Built {housesBuilt} NPC house(s)");

        return new ApiResult(200, new
        {
            ok = true,
            x = x0,
            y = y0,
            width = w,
            height = h,
            housesBuilt,
            wallTile = resolvedBlock,
            bgWall = resolvedBgWall,
            skippedProtected,
            undoSnapshots = BridgeSystem.UndoStack.Count,
        });
    }

    private static bool TryGuardWrite(out ApiResult error)
    {
        if (Main.netMode == NetmodeID.MultiplayerClient)
        {
            error = new ApiResult(409, new { error = "Live tile editing is only supported in Singleplayer (or on a host/server)." });
            return true;
        }
        error = default!;
        return false;
    }

    private static bool TryGetPlayerFeetTile(out int feetX, out int feetY)
    {
        if (!Main.dedServ && Main.LocalPlayer != null && Main.LocalPlayer.active)
        {
            feetX = (int)(Main.LocalPlayer.Center.X / 16f);
            feetY = (int)(Main.LocalPlayer.Bottom.Y / 16f);
            return true;
        }
        feetX = 0;
        feetY = 0;
        return false;
    }

    private static bool ClampRect(int startX, int startY, int width, int height, out int x0, out int y0, out int w, out int h)
    {
        x0 = Math.Clamp(startX, 1, Main.maxTilesX - 2);
        y0 = Math.Clamp(startY, 1, Main.maxTilesY - 2);
        int x1 = Math.Clamp(startX + width, x0, Main.maxTilesX - 1);
        int y1 = Math.Clamp(startY + height, y0, Main.maxTilesY - 1);
        w = x1 - x0;
        h = y1 - y0;
        return w > 0 && h > 0;
    }

    private static HashSet<Point16> BuildProtectedTileEntitySet()
    {
        var set = new HashSet<Point16>();
        foreach (var te in TileEntity.ByPosition.Values)
        {
            // Protect a 3x3 safety footprint for multi-tile entities (e.g. Magic Storage 2x2 units, Pylons)
            for (int dy = 0; dy <= 2; dy++)
            {
                for (int dx = 0; dx <= 2; dx++)
                {
                    set.Add(new Point16(te.Position.X + dx, te.Position.Y + dy));
                }
            }
        }
        return set;
    }

    private static bool IsProtected(int tx, int ty, HashSet<Point16>? protectedTEs)
    {
        if (protectedTEs != null && protectedTEs.Contains(new Point16(tx, ty)))
            return true;

        Tile t = Main.tile[tx, ty];
        if (t.HasTile)
        {
            ushort type = t.TileType;
            if (TileID.Sets.BasicChest[type] ||
                TileID.Sets.BasicChestFake[type] ||
                TileID.Sets.BasicDresser[type] ||
                type == TileID.Containers ||
                type == TileID.Containers2)
            {
                return true;
            }
        }

        return Chest.FindChest(tx, ty) >= 0 ||
               Chest.FindChest(tx - 1, ty) >= 0 ||
               Chest.FindChest(tx, ty - 1) >= 0 ||
               Chest.FindChest(tx - 1, ty - 1) >= 0;
    }

    private static bool SafeClearTile(
        int tx,
        int ty,
        bool clearWalls,
        bool clearLiquids,
        bool protectChests,
        HashSet<Point16>? protectedTEs,
        ref int skippedProtected)
    {
        if (protectChests && IsProtected(tx, ty, protectedTEs))
        {
            skippedProtected++;
            return false;
        }

        Tile t = Main.tile[tx, ty];
        bool changed = false;
        if (t.HasTile)
        {
            t.HasTile = false;
            t.Slope = SlopeType.Solid;
            t.IsHalfBlock = false;
            changed = true;
        }
        if (clearWalls && t.WallType > 0)
        {
            t.WallType = 0;
            changed = true;
        }
        if (clearLiquids && t.LiquidAmount > 0)
        {
            t.LiquidAmount = 0;
            changed = true;
        }
        return changed;
    }

    private static void SetTileDirect(int tx, int ty, ushort tileType)
    {
        Tile t = Main.tile[tx, ty];
        t.HasTile = true;
        t.TileType = tileType;
        t.Slope = SlopeType.Solid;
        t.IsHalfBlock = false;
        t.IsActuated = false;
    }

    private static void ReframeAndSync(int x0, int y0, int w, int h, string summary)
    {
        int fx0 = Math.Max(1, x0 - 1);
        int fy0 = Math.Max(1, y0 - 1);
        int fx1 = Math.Min(Main.maxTilesX - 2, x0 + w);
        int fy1 = Math.Min(Main.maxTilesY - 2, y0 + h);

        for (int ty = fy0; ty <= fy1; ty++)
        {
            for (int tx = fx0; tx <= fx1; tx++)
            {
                WorldGen.SquareTileFrame(tx, ty, true);
                WorldGen.SquareWallFrame(tx, ty, true);
            }
        }

        if (Main.netMode != NetmodeID.SinglePlayer)
            NetMessage.SendTileSquare(-1, x0, y0, w, h);
        else
            WorldGen.RangeFrame(x0, y0, x0 + w, y0 + h);

        if (!Main.dedServ)
            Main.NewText($"[TerraMcpBridge] {summary}", 120, 220, 180);
    }

    private static bool TryResolveTile(string spec, out ushort tileType, out string resolvedName)
    {
        spec = spec.Trim();
        if (ushort.TryParse(spec, out ushort numeric) && numeric < TileLoader.TileCount)
        {
            tileType = numeric;
            ModTile? mt = TileLoader.GetTile(numeric);
            resolvedName = mt != null
                ? $"{mt.Mod.Name}:{mt.Name}"
                : (TileID.Search.TryGetName(numeric, out string vn) ? $"Terraria:{vn}" : $"Terraria:Tile_{numeric}");
            return true;
        }

        int sep = spec.IndexOfAny(new[] { ':', '/' });
        if (sep > 0 && sep < spec.Length - 1)
        {
            string modName = spec[..sep].Trim();
            string tileName = spec[(sep + 1)..].Trim();
            if (modName.Equals("Terraria", StringComparison.OrdinalIgnoreCase))
                return TryFindVanillaTileByName(tileName, out tileType, out resolvedName);

            if (ModContent.TryFind<ModTile>(modName, tileName, out var modTile))
            {
                tileType = modTile.Type;
                resolvedName = $"{modTile.Mod.Name}:{modTile.Name}";
                return true;
            }
            tileType = 0;
            resolvedName = string.Empty;
            return false;
        }

        return TryFindVanillaTileByName(spec, out tileType, out resolvedName);
    }

    private static bool TryFindVanillaTileByName(string name, out ushort tileType, out string resolvedName)
    {
        if (TileID.Search.TryGetId(name, out int id))
        {
            tileType = (ushort)id;
            resolvedName = $"Terraria:{TileID.Search.GetName(id)}";
            return true;
        }

        foreach (string candidate in TileID.Search.Names)
        {
            if (candidate.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                int cid = TileID.Search.GetId(candidate);
                tileType = (ushort)cid;
                resolvedName = $"Terraria:{candidate}";
                return true;
            }
        }

        tileType = 0;
        resolvedName = string.Empty;
        return false;
    }

    private static bool TryResolveWall(string spec, out ushort wallType, out string resolvedName)
    {
        spec = spec.Trim();
        if (ushort.TryParse(spec, out ushort numeric) && numeric < WallLoader.WallCount)
        {
            wallType = numeric;
            ModWall? mw = WallLoader.GetWall(numeric);
            resolvedName = mw != null
                ? $"{mw.Mod.Name}:{mw.Name}"
                : (WallID.Search.TryGetName(numeric, out string vn) ? $"Terraria:{vn}" : $"Terraria:Wall_{numeric}");
            return true;
        }

        int sep = spec.IndexOfAny(new[] { ':', '/' });
        if (sep > 0 && sep < spec.Length - 1)
        {
            string modName = spec[..sep].Trim();
            string wallName = spec[(sep + 1)..].Trim();
            if (modName.Equals("Terraria", StringComparison.OrdinalIgnoreCase))
                return TryFindVanillaWallByName(wallName, out wallType, out resolvedName);

            if (ModContent.TryFind<ModWall>(modName, wallName, out var modWall))
            {
                wallType = modWall.Type;
                resolvedName = $"{modWall.Mod.Name}:{modWall.Name}";
                return true;
            }
            wallType = 0;
            resolvedName = string.Empty;
            return false;
        }

        return TryFindVanillaWallByName(spec, out wallType, out resolvedName);
    }

    private static bool TryFindVanillaWallByName(string name, out ushort wallType, out string resolvedName)
    {
        if (WallID.Search.TryGetId(name, out int id))
        {
            wallType = (ushort)id;
            resolvedName = $"Terraria:{WallID.Search.GetName(id)}";
            return true;
        }

        foreach (string candidate in WallID.Search.Names)
        {
            if (candidate.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                int cid = WallID.Search.GetId(candidate);
                wallType = (ushort)cid;
                resolvedName = $"Terraria:{candidate}";
                return true;
            }
        }

        wallType = 0;
        resolvedName = string.Empty;
        return false;
    }

    private static bool TryParseLiquid(string spec, out int liquidType, out byte amount)
    {
        switch (spec.Trim().ToLowerInvariant())
        {
            case "water":
                liquidType = LiquidID.Water;
                amount = 255;
                return true;
            case "lava":
                liquidType = LiquidID.Lava;
                amount = 255;
                return true;
            case "honey":
                liquidType = LiquidID.Honey;
                amount = 255;
                return true;
            case "shimmer":
                liquidType = LiquidID.Shimmer;
                amount = 255;
                return true;
            case "none":
            case "clear":
                liquidType = LiquidID.Water;
                amount = 0;
                return true;
            default:
                liquidType = LiquidID.Water;
                amount = 0;
                return false;
        }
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

    private static string? GetOptionalString(JsonElement? body, string name)
    {
        if (body == null || body.Value.ValueKind != JsonValueKind.Object)
            return null;
        if (body.Value.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
            return prop.GetString();
        return null;
    }
}
