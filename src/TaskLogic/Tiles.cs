using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>Tile names as the workflow passes them in: rig.yml's ledArena.main tiles (and spoutTiles' valves), comma separated,
/// mapped onto an operator's property, so this C# names no rig type and no fixed tile.</summary>
public static class TileNames
{
    /// <summary>The names in a comma-separated list, each trimmed, blanks left out.</summary>
    public static string[] Split(string list)
    {
        return (list ?? "").Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).ToArray();
    }

    /// <summary>Whether <paramref name="name"/> can be a tile's name: not blank, with no comma or space at either end.</summary>
    public static bool IsName(string name)
    {
        return !string.IsNullOrEmpty(name) && name.Trim() == name && name.IndexOf(',') < 0;
    }
}

/// <summary>The rig's arena as the Go check reads it: the tiles of rig.yml's ledArena.main.tiles and the valves its spoutTiles
/// names (left, right), each a comma-separated list mapped in the workflow.</summary>
public class ArenaLayout
{
    /// <summary>The layout of <paramref name="tiles"/> and <paramref name="spoutValves"/>, each comma separated; either empty is refused.</summary>
    public ArenaLayout(string tiles, string spoutValves)
    {
        Tiles = TileNames.Split(tiles);
        SpoutValves = TileNames.Split(spoutValves);
        if (Tiles.Count == 0) throw new InvalidOperationException("The rig's LED arena tiles are unset: map them from rig.yml's ledArena.main.tiles.");
        if (SpoutValves.Count == 0) throw new InvalidOperationException("The rig's LED arena spout tiles are unset: map them from rig.yml's ledArena.main.spoutTiles.");
    }

    /// <summary>Gets the rig's tiles, in rig.yml's order.</summary>
    public IList<string> Tiles { get; private set; }

    /// <summary>Gets the valves spoutTiles names a tile for (left, right).</summary>
    public IList<string> SpoutValves { get; private set; }

    /// <summary>Why <paramref name="tile"/> at <paramref name="path"/> cannot be lit on this rig, or null.</summary>
    public string TileProblem(string path, string tile)
    {
        return Tiles.Contains(tile) ? null : string.Format("{0} {1} is not a tile of rig.yml's ledArena.main.tiles ({2})", path, tile, string.Join(", ", Tiles));
    }

    /// <summary>Why a trial's target <paramref name="target"/> has no spout on this rig, or null.</summary>
    public string TargetProblem(string target)
    {
        return SpoutValves.Contains(target) ? null : string.Format("target {0} has no entry in rig.yml's ledArena.main.spoutTiles ({1})", target, string.Join(", ", SpoutValves));
    }
}

/// <summary>What the LED arena shows: one tile lit at a colour, every other tile off; Tile empty with every tile off
/// (<see cref="Off"/>). main.bonsai maps it onto the arena's command: Tile, Red, Green, Blue (0 to 255, brightness applied).</summary>
public class TileLight
{
    /// <summary>Every tile off.</summary>
    public static readonly TileLight Off = new TileLight("", 0, 0, 0);

    /// <summary>One tile at a colour; <paramref name="tile"/> empty for every tile off.</summary>
    public TileLight(string tile, int red, int green, int blue)
    {
        if (tile == null) throw new ArgumentNullException("tile");
        if (tile.Length > 0 && !TileNames.IsName(tile)) throw new ArgumentException("TileLight: '" + tile + "' is not a tile's name.", "tile");
        if (red < 0 || red > 255 || green < 0 || green > 255 || blue < 0 || blue > 255) throw new ArgumentException("TileLight: red, green and blue must each be 0 to 255.");
        Tile = tile;
        Red = red;
        Green = green;
        Blue = blue;
    }

    /// <summary>Gets the tile lit, by its rig.yml name; empty with every tile off.</summary>
    public string Tile { get; private set; }

    /// <summary>Gets the red, 0 to 255.</summary>
    public int Red { get; private set; }

    /// <summary>Gets the green, 0 to 255.</summary>
    public int Green { get; private set; }

    /// <summary>Gets the blue, 0 to 255.</summary>
    public int Blue { get; private set; }

    /// <summary>Gets whether every tile is off.</summary>
    public bool IsOff { get { return Tile.Length == 0; } }

    public override string ToString()
    {
        return IsOff ? "off" : string.Format("{0} ({1}, {2}, {3})", Tile, Red, Green, Blue);
    }
}

/// <summary>Where the overhead camera found the mouse in one frame (MouseTracker), a row of WorkflowData_Position
/// (schemas\position-columns.yml): its Harp time, the camera's frame id, the centroid and area of the largest blob in pixels
/// (NaN and 0 when not found) and whether it was found.</summary>
public class PositionSample
{
    public PositionSample(double harpTime, long frameId, double xPixels, double yPixels, int areaPixels, bool found)
    {
        HarpTime = harpTime;
        FrameId = frameId;
        XPixels = xPixels;
        YPixels = yPixels;
        AreaPixels = areaPixels;
        Found = found;
    }

    /// <summary>Gets the frame's Harp time, in seconds.</summary>
    public double HarpTime { get; private set; }

    /// <summary>Gets the camera's frame id.</summary>
    public long FrameId { get; private set; }

    /// <summary>Gets the mouse's centroid across, in pixels from the image's left; NaN when not found.</summary>
    public double XPixels { get; private set; }

    /// <summary>Gets the mouse's centroid down, in pixels from the image's top; NaN when not found.</summary>
    public double YPixels { get; private set; }

    /// <summary>Gets the blob's area, in pixels; 0 when not found.</summary>
    public int AreaPixels { get; private set; }

    /// <summary>Gets whether a blob of at least MinAreaPixels was found.</summary>
    public bool Found { get; private set; }
}
