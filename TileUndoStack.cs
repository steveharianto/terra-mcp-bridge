using System;
using System.Collections.Generic;
using Terraria;
using Terraria.ID;

namespace TerraMcpBridge;

public struct SavedTile
{
    public bool HasTile;
    public ushort TileType;
    public short TileFrameX;
    public short TileFrameY;
    public ushort WallType;
    public byte LiquidAmount;
    public int LiquidType;
    public SlopeType Slope;
    public bool IsHalfBlock;
    public byte TileColor;
    public byte WallColor;
    public bool HasActuator;
    public bool IsActuated;
    public bool RedWire;
    public bool BlueWire;
    public bool GreenWire;
    public bool YellowWire;
    public bool IsTileInvisible;
    public bool IsWallInvisible;
    public bool IsTileFullbright;
    public bool IsWallFullbright;

    public static SavedTile From(Tile tile) => new()
    {
        HasTile = tile.HasTile,
        TileType = tile.TileType,
        TileFrameX = tile.TileFrameX,
        TileFrameY = tile.TileFrameY,
        WallType = tile.WallType,
        LiquidAmount = tile.LiquidAmount,
        LiquidType = tile.LiquidType,
        Slope = tile.Slope,
        IsHalfBlock = tile.IsHalfBlock,
        TileColor = tile.TileColor,
        WallColor = tile.WallColor,
        HasActuator = tile.HasActuator,
        IsActuated = tile.IsActuated,
        RedWire = tile.RedWire,
        BlueWire = tile.BlueWire,
        GreenWire = tile.GreenWire,
        YellowWire = tile.YellowWire,
        IsTileInvisible = tile.IsTileInvisible,
        IsWallInvisible = tile.IsWallInvisible,
        IsTileFullbright = tile.IsTileFullbright,
        IsWallFullbright = tile.IsWallFullbright,
    };

    public readonly void ApplyTo(Tile tile)
    {
        tile.HasTile = HasTile;
        tile.TileType = TileType;
        tile.TileFrameX = TileFrameX;
        tile.TileFrameY = TileFrameY;
        tile.WallType = WallType;
        tile.LiquidAmount = LiquidAmount;
        tile.LiquidType = LiquidType;
        tile.Slope = Slope;
        tile.IsHalfBlock = IsHalfBlock;
        tile.TileColor = TileColor;
        tile.WallColor = WallColor;
        tile.HasActuator = HasActuator;
        tile.IsActuated = IsActuated;
        tile.RedWire = RedWire;
        tile.BlueWire = BlueWire;
        tile.GreenWire = GreenWire;
        tile.YellowWire = YellowWire;
        tile.IsTileInvisible = IsTileInvisible;
        tile.IsWallInvisible = IsWallInvisible;
        tile.IsTileFullbright = IsTileFullbright;
        tile.IsWallFullbright = IsWallFullbright;
    }
}

public sealed class TileSnapshot
{
    public string Label { get; }
    public int X { get; }
    public int Y { get; }
    public int Width { get; }
    public int Height { get; }
    public SavedTile[] Tiles { get; }

    public TileSnapshot(string label, int x, int y, int width, int height, SavedTile[] tiles)
    {
        Label = label;
        X = x;
        Y = y;
        Width = width;
        Height = height;
        Tiles = tiles;
    }
}

public sealed class TileUndoStack
{
    private const int MaxSnapshots = 25;
    private readonly LinkedList<TileSnapshot> _snapshots = new();

    public int Count => _snapshots.Count;

    public void Capture(string label, int x, int y, int width, int height)
    {
        int x0 = Math.Clamp(x, 0, Main.maxTilesX - 1);
        int y0 = Math.Clamp(y, 0, Main.maxTilesY - 1);
        int x1 = Math.Clamp(x + width, x0, Main.maxTilesX);
        int y1 = Math.Clamp(y + height, y0, Main.maxTilesY);
        int w = x1 - x0;
        int h = y1 - y0;
        if (w <= 0 || h <= 0)
            return;

        var tiles = new SavedTile[w * h];
        int idx = 0;
        for (int ty = y0; ty < y1; ty++)
        {
            for (int tx = x0; tx < x1; tx++)
            {
                tiles[idx++] = SavedTile.From(Main.tile[tx, ty]);
            }
        }

        _snapshots.AddLast(new TileSnapshot(label, x0, y0, w, h, tiles));
        while (_snapshots.Count > MaxSnapshots)
            _snapshots.RemoveFirst();
    }

    public bool TryUndo(out string label, out int restoredTiles, out int remaining)
    {
        if (_snapshots.Count == 0)
        {
            label = string.Empty;
            restoredTiles = 0;
            remaining = 0;
            return false;
        }

        TileSnapshot snap = _snapshots.Last!.Value;
        _snapshots.RemoveLast();

        int idx = 0;
        for (int ty = snap.Y; ty < snap.Y + snap.Height; ty++)
        {
            for (int tx = snap.X; tx < snap.X + snap.Width; tx++)
            {
                snap.Tiles[idx++].ApplyTo(Main.tile[tx, ty]);
            }
        }

        for (int ty = snap.Y; ty < snap.Y + snap.Height; ty++)
        {
            for (int tx = snap.X; tx < snap.X + snap.Width; tx++)
            {
                WorldGen.SquareTileFrame(tx, ty, true);
                WorldGen.SquareWallFrame(tx, ty, true);
            }
        }

        if (Main.netMode != NetmodeID.SinglePlayer)
        {
            NetMessage.SendTileSquare(-1, snap.X, snap.Y, snap.Width, snap.Height);
        }
        else
        {
            WorldGen.RangeFrame(snap.X, snap.Y, snap.X + snap.Width, snap.Y + snap.Height);
        }

        label = snap.Label;
        restoredTiles = snap.Tiles.Length;
        remaining = _snapshots.Count;
        return true;
    }

    public void Clear() => _snapshots.Clear();
}
