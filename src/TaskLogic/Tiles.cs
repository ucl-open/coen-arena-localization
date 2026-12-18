using Bonsai;
using CoenRigs.Core;
using CoenRigs.Devices;
using CoenRigs.Rigs;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;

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
    public ArenaLayout(string tiles, string spoutValves) : this(tiles, spoutValves, null)
    {
    }

    /// <summary>The layout as above, with each tile's centre on the floor (<paramref name="centresCm"/>, {x, y} in cm; null for none).</summary>
    public ArenaLayout(string tiles, string spoutValves, IDictionary<string, double[]> centresCm)
    {
        Tiles = TileNames.Split(tiles);
        SpoutValves = TileNames.Split(spoutValves);
        CentresCm = centresCm == null ? new Dictionary<string, double[]>() : new Dictionary<string, double[]>(centresCm);
        if (Tiles.Count == 0) throw new InvalidOperationException("The rig's LED arena tiles are unset: map them from rig.yml's ledArena.main.tiles.");
        if (SpoutValves.Count == 0) throw new InvalidOperationException("The rig's LED arena spout tiles are unset: map them from rig.yml's ledArena.main.spoutTiles.");
    }

    /// <summary>Gets the rig's tiles, in rig.yml's order.</summary>
    public IList<string> Tiles { get; private set; }

    /// <summary>Gets the valves spoutTiles names a tile for (left, right).</summary>
    public IList<string> SpoutValves { get; private set; }

    /// <summary>Gets each tile's centre on the arena's floor, {x, y} in cm as the overhead camera sees it, x to the right and y down
    /// the image, tile01 top left (rig.yml's xCm, yCm), for
    /// ArenaCoordinates; empty when the layout was given only names (CheckTaskAtGo's).</summary>
    public IDictionary<string, double[]> CentresCm { get; private set; }

    /// <summary>Gets the tiles as one comma-separated list, for an operator's Tiles property.</summary>
    public string TileList { get { return string.Join(",", Tiles); } }

    /// <summary>Gets the spout valves as one comma-separated list, for CheckTaskAtGo's SpoutValves.</summary>
    public string SpoutValveList { get { return string.Join(",", SpoutValves); } }

    /// <summary>Gets each tile's centre as name:xCm:yCm, comma separated, for TileMapper's TileCentres (ParseCentres reads it).</summary>
    public string CentreList
    {
        get { return string.Join(",", CentresCm.Select(c => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}:{1:R}:{2:R}", c.Key, c.Value[0], c.Value[1]))); }
    }

    /// <summary>The centres in a CentreList's text (name:xCm:yCm, comma separated; a name may hold a colon); empty for blank.
    /// Throws naming an entry that does not read.</summary>
    public static IDictionary<string, double[]> ParseCentres(string list)
    {
        var centres = new Dictionary<string, double[]>();
        foreach (var entry in TileNames.Split(list))
        {
            var parts = entry.Split(':');
            double x, y;
            var styles = System.Globalization.NumberStyles.Float;
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            if (parts.Length < 3 || !double.TryParse(parts[parts.Length - 2], styles, culture, out x) || !double.TryParse(parts[parts.Length - 1], styles, culture, out y))
                throw new InvalidOperationException("The tile centre '" + entry + "' is not name:xCm:yCm.");
            centres[string.Join(":", parts.Take(parts.Length - 2))] = new[] { x, y };
        }
        return centres;
    }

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

/// <summary>The arena's names from its rig.yml entry (LedArena-Main): its tiles, in rig.yml's order, with their centres in cm,
/// and the valves its spoutTiles names, as an <see cref="ArenaLayout"/> whose TileList and SpoutValveList main.bonsai maps onto
/// TileMapper and CheckTaskAtGo, and whose CentresCm LivePositions reads.</summary>
[Combinator]
[Description("The LED arena's tile names, their centres (xCm, yCm) and spoutTiles valves from its rig.yml entry (LedArena-Main), as an ArenaLayout: TileList and SpoutValveList, comma separated, for TileMapper's Tiles and CheckTaskAtGo's Tiles and SpoutValves; CentresCm for LivePositions. An entry with no tiles or no spoutTiles is refused.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class ArenaNames
{
    public IObservable<ArenaLayout> Process(IObservable<NamedDevice<LedArena>> source)
    {
        return source.Select(arena => Layout(arena.Settings));
    }

    /// <summary>The layout of one arena entry.</summary>
    public static ArenaLayout Layout(LedArena arena)
    {
        return new ArenaLayout(arena.Tiles == null ? "" : string.Join(",", arena.Tiles.Keys),
            arena.SpoutTiles == null ? "" : string.Join(",", arena.SpoutTiles.Keys),
            arena.Tiles == null ? null : arena.Tiles.ToDictionary(t => t.Key, t => new[] { t.Value.XCm, t.Value.YCm }));
    }
}

/// <summary>Each <see cref="TileLight"/> as the LED arena's frame against its rig.yml entry (LedFrame.FromTiles): the tile lit
/// in its colour, every other LED off; off, every LED off.</summary>
[Combinator]
[Description("Each TileLight with the LED arena (WithLatestFrom LedArena-Main) as the arena's frame (lib-coen-rigs LedFrame.FromTiles against its rig.yml entry): the tile lit in its colour, every other LED off; off, every LED off; at the light's Brightness when it has one (the tile mapping's), else at the brightness in force. Send it into LedArena-Main.Commands.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class ArenaFrame
{
    public IObservable<LedFrame> Process(IObservable<Tuple<TileLight, NamedDevice<LedArena>>> source)
    {
        return source.Select(pair => Frame(pair.Item1, pair.Item2.Settings));
    }

    /// <summary>The frame showing <paramref name="light"/> on <paramref name="arena"/>, at the light's Brightness when it has one.</summary>
    public static LedFrame Frame(TileLight light, LedArena arena)
    {
        var frame = LedFrame.FromTiles(arena, light.Tile, (byte)light.Red, (byte)light.Green, (byte)light.Blue);
        return light.Brightness > 0 ? frame.WithBrightness((byte)light.Brightness) : frame;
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

    /// <summary>Gets the arena's brightness to show it at, 1 to 255 (lib-coen-rigs LedFrame.WithBrightness); 0, as every trial's
    /// light, keeps the brightness in force, rig.yml's ledArena brightness unless the tile mapping changed it.</summary>
    public int Brightness { get; private set; }

    /// <summary>A copy shown at <paramref name="brightness"/>, 0 to 255 (0 keeps the brightness in force).</summary>
    public TileLight WithBrightness(int brightness)
    {
        if (brightness < 0 || brightness > 255) throw new ArgumentException("TileLight: brightness must be 0 to 255, not " + brightness + ".");
        return new TileLight(Tile, Red, Green, Blue) { Brightness = brightness };
    }

    /// <summary>Gets whether every tile is off.</summary>
    public bool IsOff { get { return Tile.Length == 0; } }

    public override string ToString()
    {
        return (IsOff ? "off" : string.Format("{0} ({1}, {2}, {3})", Tile, Red, Green, Blue)) + (Brightness > 0 ? " at brightness " + Brightness : "");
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
