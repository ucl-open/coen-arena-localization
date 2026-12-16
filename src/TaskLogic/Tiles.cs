using System;
using System.Text.RegularExpressions;

/// <summary>The arena's 25 floor tiles, tile01 to tile25, as rig.yml's LED arena names them (task.py TileName, the same pattern).</summary>
public static class TileNames
{
    /// <summary>A tile's name: tile01 to tile25.</summary>
    public const string Pattern = "^tile(0[1-9]|1[0-9]|2[0-5])$";

    /// <summary>How many tiles the arena has.</summary>
    public const int Count = 25;

    /// <summary>Every tile, tile01 to tile25, in order.</summary>
    public static readonly string[] All = Build();

    /// <summary>Whether <paramref name="name"/> is a tile's name.</summary>
    public static bool IsName(string name)
    {
        return name != null && Regex.IsMatch(name, Pattern);
    }

    static string[] Build()
    {
        var names = new string[Count];
        for (int i = 0; i < Count; i++) names[i] = string.Format("tile{0:00}", i + 1);
        return names;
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
        if (tile.Length > 0 && !TileNames.IsName(tile)) throw new ArgumentException("TileLight: " + tile + " is not a tile's name (tile01 to tile25).", "tile");
        if (red < 0 || red > 255 || green < 0 || green > 255 || blue < 0 || blue > 255) throw new ArgumentException("TileLight: red, green and blue must each be 0 to 255.");
        Tile = tile;
        Red = red;
        Green = green;
        Blue = blue;
    }

    /// <summary>Gets the tile lit, tile01 to tile25; empty with every tile off.</summary>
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
