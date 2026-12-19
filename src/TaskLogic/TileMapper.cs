using Bonsai;
using Bonsai.Harp;
using CoenRigs.Devices;
using CoenRigs.Video;
using Newtonsoft.Json;
using OpenCV.Net;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;

/// <summary>One tile's place in the camera's image: its lit pixels' count, centroid and bounding box (inclusive), in pixels,
/// and its zone's pixel count (TileMap: the lit pixels' convex hull).</summary>
public class TileRegion
{
    public string Tile { get; internal set; }
    public int PixelCount { get; internal set; }
    public int ZonePixelCount { get; internal set; }
    public double CentroidX { get; internal set; }
    public double CentroidY { get; internal set; }
    public int Left { get; internal set; }
    public int Top { get; internal set; }
    public int Right { get; internal set; }
    public int Bottom { get; internal set; }
}

/// <summary>
/// Where each tile is in the overhead camera's image (TileMapping), from each lit pixel's label (lib-coen-rigs LitLabels, 0 for
/// none, else the tile's 1-based index). A tile's zone, where Contains and TileAt put a point on it, is its lit pixels' convex
/// hull: a floor tile is a square, seen from above as a convex shape however the camera is turned, so the hull fills the dark
/// gaps between its LEDs and anything that shadowed it while it was mapped (a mouse on it), without the corners a bounding
/// box would add on a turned camera. A lit pixel stays its own tile's; an unlit one in two zones goes to the tile whose lit
/// centroid is nearer (the earlier on a tie).
/// </summary>
public class TileMap
{
    readonly int[] zones;
    readonly string[] tiles;
    readonly List<long[]>[] hulls;   // each tile's lit pixels' convex hull, its vertices in pixels
    readonly List<long[]> arenaHull;  // the hull of every tile's hull
    readonly bool[] arena;
    readonly Dictionary<string, TileRegion> regions = new Dictionary<string, TileRegion>();

    /// <summary>The map of <paramref name="labels"/>, each pixel 0 or a 1-based index into <paramref name="tiles"/>; every tile
    /// must have a pixel.</summary>
    public TileMap(string[] tiles, LitLabels labels)
    {
        if (tiles == null) throw new ArgumentNullException("tiles");
        if (labels == null) throw new ArgumentNullException("labels");
        Width = labels.Width;
        Height = labels.Height;
        this.tiles = (string[])tiles.Clone();
        var all = labels.ToArray();
        // Each tile's leftmost and rightmost lit pixel in each row: their hull is the hull of all its lit pixels.
        var edges = tiles.Select(_ => new List<long[]>()).ToArray();
        var sumX = new double[tiles.Length];
        var sumY = new double[tiles.Length];
        var found = new TileRegion[tiles.Length];
        for (int y = 0; y < Height; y++)
        {
            var first = new int[tiles.Length];
            var last = new int[tiles.Length];
            for (int x = 0; x < Width; x++)
            {
                int label = all[y * Width + x];
                if (label == 0) continue;
                if (label > tiles.Length) throw new ArgumentException("TileMap: label " + label + " names no tile.");
                var r = found[label - 1];
                if (r == null) found[label - 1] = r = new TileRegion { Tile = tiles[label - 1], Left = x, Right = x, Top = y, Bottom = y };
                r.PixelCount++;
                sumX[label - 1] += x;
                sumY[label - 1] += y;
                r.Left = Math.Min(r.Left, x);
                r.Right = Math.Max(r.Right, x);
                r.Top = Math.Min(r.Top, y);
                r.Bottom = Math.Max(r.Bottom, y);
                if (last[label - 1] == 0) first[label - 1] = x + 1;
                last[label - 1] = x + 1;
            }
            for (int i = 0; i < tiles.Length; i++)
            {
                if (last[i] == 0) continue;
                edges[i].Add(new long[] { first[i] - 1, y });
                if (last[i] != first[i]) edges[i].Add(new long[] { last[i] - 1, y });
            }
        }
        for (int i = 0; i < tiles.Length; i++)
        {
            if (found[i] == null) throw new ArgumentException("TileMap: " + tiles[i] + " has no pixel.");
            found[i].CentroidX = sumX[i] / found[i].PixelCount;
            found[i].CentroidY = sumY[i] / found[i].PixelCount;
            regions.Add(tiles[i], found[i]);
        }
        hulls = edges.Select(Hull).ToArray();
        zones = Zones(all, found);
        foreach (var label in zones) if (label > 0) found[label - 1].ZonePixelCount++;
        arenaHull = Hull(hulls.SelectMany(h => h).ToList());
        var pitch = double.PositiveInfinity;
        for (int i = 0; i < found.Length; i++)
            for (int j = i + 1; j < found.Length; j++)
                pitch = Math.Min(pitch, Math.Sqrt(Distance(found[i], found[j].CentroidX, found[j].CentroidY)));
        ArenaMarginPixels = double.IsInfinity(pitch) ? 0 : ArenaMarginPitchFraction * pitch;
        arena = ArenaMask(arenaHull, ArenaMarginPixels);
    }

    /// <summary>How far past the tiles' hull the arena reaches, as a fraction of the smallest distance between two tiles' lit
    /// centroids (the tile pitch): a first guess, to check on the arena.</summary>
    public const double ArenaMarginPitchFraction = 0.5;

    // Each pixel inside the hull or within margin of it: the arena, where MouseTracker looks for the mouse.
    bool[] ArenaMask(List<long[]> hull, double margin)
    {
        var mask = new bool[Width * Height];
        int left = (int)Math.Max(0, Math.Floor(hull.Min(p => p[0]) - margin)), right = (int)Math.Min(Width - 1, Math.Ceiling(hull.Max(p => p[0]) + margin));
        int top = (int)Math.Max(0, Math.Floor(hull.Min(p => p[1]) - margin)), bottom = (int)Math.Min(Height - 1, Math.Ceiling(hull.Max(p => p[1]) + margin));
        for (int y = top; y <= bottom; y++)
        {
            for (int x = left; x <= right; x++)
            {
                mask[y * Width + x] = (hull.Count >= 3 && Inside(hull, x, y)) || EdgeDistance(hull, x, y) <= margin;
            }
        }
        return mask;
    }

    // The distance from the pixel to the nearest edge (or point) of the hull.
    static double EdgeDistance(List<long[]> hull, long x, long y)
    {
        var best = double.PositiveInfinity;
        for (int k = 0; k < hull.Count; k++)
        {
            long[] a = hull[k], b = hull[(k + 1) % hull.Count];
            double dx = b[0] - a[0], dy = b[1] - a[1], length = dx * dx + dy * dy;
            var t = length == 0 ? 0 : Math.Max(0, Math.Min(1, ((x - a[0]) * dx + (y - a[1]) * dy) / length));
            double ex = a[0] + t * dx - x, ey = a[1] + t * dy - y;
            best = Math.Min(best, ex * ex + ey * ey);
        }
        return Math.Sqrt(best);
    }

    /// <summary>Gets how far past the tiles' hull the arena reaches, in pixels: ArenaMarginPitchFraction of the tile pitch.</summary>
    public double ArenaMarginPixels { get; private set; }

    /// <summary>Whether the pixel (<paramref name="x"/>, <paramref name="y"/>) is in the arena: inside the hull of every tile's
    /// zone or within ArenaMarginPixels of it.</summary>
    public bool InArena(int x, int y)
    {
        return x >= 0 && y >= 0 && x < Width && y < Height && arena[y * Width + x];
    }

    /// <summary>The arena's pixels as a mask, row by row (Width a row), for BlobFinder; shared, so not to be changed.</summary>
    internal bool[] Arena { get { return arena; } }

    // The lit labels, then each tile's hull over the pixels no tile lit; a pixel in two hulls to the nearer lit centroid.
    int[] Zones(int[] lit, TileRegion[] found)
    {
        var zone = (int[])lit.Clone();
        for (int i = 0; i < found.Length; i++)
        {
            var hull = hulls[i];
            var r = found[i];
            for (int y = r.Top; y <= r.Bottom; y++)
            {
                for (int x = r.Left; x <= r.Right; x++)
                {
                    int at = y * Width + x;
                    if (lit[at] != 0 || !Inside(hull, x, y)) continue;
                    int owner = zone[at];
                    if (owner == 0 || Distance(found[i], x, y) < Distance(found[owner - 1], x, y)) zone[at] = i + 1;
                }
            }
        }
        return zone;
    }

    static double Distance(TileRegion r, double x, double y)
    {
        return (x - r.CentroidX) * (x - r.CentroidX) + (y - r.CentroidY) * (y - r.CentroidY);
    }

    static long Cross(long[] o, long[] a, long x, long y)
    {
        return (a[0] - o[0]) * (y - o[1]) - (a[1] - o[1]) * (x - o[0]);
    }

    // The convex hull (Andrew's monotone chain), its vertices in turn, collinear ones left out; one or two points for a
    // tile lit as a point or a line.
    static List<long[]> Hull(List<long[]> points)
    {
        var sorted = points.OrderBy(p => p[0]).ThenBy(p => p[1]).ToList();
        if (sorted.Count < 3) return sorted;
        var hull = new List<long[]>();
        foreach (var pass in new[] { sorted, Enumerable.Reverse(sorted).ToList() })
        {
            int start = hull.Count;
            foreach (var p in pass)
            {
                while (hull.Count >= start + 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p[0], p[1]) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
        }
        return hull;
    }

    // Whether the pixel is on or inside the hull (each edge's left side or on it); for one or two points, on them, as the
    // caller keeps to the tile's bounding box.
    static bool Inside(List<long[]> hull, long x, long y)
    {
        for (int k = 0; k < hull.Count; k++)
        {
            if (Cross(hull[k], hull[(k + 1) % hull.Count], x, y) < 0) return false;
        }
        return true;
    }

    /// <summary>Gets the image's width, in pixels.</summary>
    public int Width { get; private set; }

    /// <summary>Gets the image's height, in pixels.</summary>
    public int Height { get; private set; }

    /// <summary>Gets the camera's pixels as arena cm, fitted to rig.yml's tile centres as the map was finished (TileMapping);
    /// null for a map made without centres.</summary>
    public ArenaCoordinates Coordinates { get; internal set; }

    /// <summary>Gets the brightness and grey levels the map was made at (TileMapping); null for a map made from labels alone.</summary>
    public TileMapLevels Levels { get; internal set; }

    /// <summary>Gets the tiles mapped, in the order they were lit.</summary>
    public IList<string> Tiles { get { return Array.AsReadOnly(tiles); } }

    /// <summary>The region of <paramref name="tile"/>; throws naming a tile the map does not hold.</summary>
    public TileRegion Region(string tile)
    {
        TileRegion region;
        if (tile == null || !regions.TryGetValue(tile, out region)) throw new ArgumentException("TileMap: " + (tile ?? "null") + " was not mapped; the map holds " + string.Join(", ", tiles) + ".");
        return region;
    }

    /// <summary>Whether the point (<paramref name="x"/>, <paramref name="y"/>), in pixels, rounded to its pixel (as LitLabels
    /// rounds), is in <paramref name="tile"/>'s zone; false outside the image or for NaN. Throws for a tile the map does not hold.</summary>
    public bool Contains(string tile, double x, double y)
    {
        var index = Array.IndexOf(tiles, tile);
        if (index < 0) Region(tile);
        return ZoneAt(x, y) == index + 1;
    }

    /// <summary>The tile whose zone the point (<paramref name="x"/>, <paramref name="y"/>), in pixels, rounded to its pixel, is
    /// in; empty on no tile, outside the image or for NaN.</summary>
    public string TileAt(double x, double y)
    {
        var label = ZoneAt(x, y);
        return label == 0 ? "" : tiles[label - 1];
    }

    int ZoneAt(double x, double y)
    {
        if (double.IsNaN(x) || double.IsNaN(y)) return 0;
        var px = Math.Round(x);
        var py = Math.Round(y);
        return px < 0 || py < 0 || px >= Width || py >= Height ? 0 : zones[(int)py * Width + (int)px];
    }

    /// <summary>Gets <paramref name="tile"/>'s zone hull's vertices, each {x, y} in whole pixels, in turn: a pixel is in the hull
    /// when on it or inside it. A pixel lit by one tile stays its tile's, and an unlit one in two hulls goes to the nearer lit
    /// centroid, so the hulls and centroids rebuild the zones.</summary>
    public int[][] ZoneHull(string tile)
    {
        Region(tile);
        return Vertices(hulls[Array.IndexOf(tiles, tile)]);
    }

    /// <summary>Gets the arena's hull (every tile's zone hull's), its vertices {x, y} in pixels; the arena reaches
    /// ArenaMarginPixels past it.</summary>
    public int[][] ArenaHull { get { return Vertices(arenaHull); } }

    static int[][] Vertices(List<long[]> hull)
    {
        return hull.Select(p => new[] { (int)p[0], (int)p[1] }).ToArray();
    }

    /// <summary>Settings_TileMap's text: the image size, the arena's hull and margin, and each tile's name, lit pixel count,
    /// zone pixel count, centroid, bounding box (of its lit pixels) and zone hull; with the fit, its coefficients and error.</summary>
    public string Json()
    {
        var rows = tiles.Select(t => regions[t]).Select(r => new Dictionary<string, object>
        {
            { "tile", r.Tile },
            { "pixelCount", r.PixelCount },
            { "zonePixelCount", r.ZonePixelCount },
            { "centroidXPixels", r.CentroidX },
            { "centroidYPixels", r.CentroidY },
            { "boundingBox", new Dictionary<string, int> { { "left", r.Left }, { "top", r.Top }, { "right", r.Right }, { "bottom", r.Bottom } } },
            { "zoneHullPixels", ZoneHull(r.Tile) },
        }).ToList();
        var map = new Dictionary<string, object>
        {
            { "imageWidthPixels", Width }, { "imageHeightPixels", Height },
            { "arenaHullPixels", ArenaHull }, { "arenaMarginPixels", ArenaMarginPixels },
        };
        if (Levels != null)
        {
            // How the tiles were seen (TileMapping): the brightness they were lit at and the grey level they were cut at.
            map.Add("rigBrightness", Levels.RigBrightness);
            map.Add("mappingBrightness", Levels.MappingBrightness);
            map.Add("darkLevel", Levels.DarkLevel);
            map.Add("peakMargin", Levels.PeakMargin);
            map.Add("dimmestTilePeak", Levels.DimmestPeak);
            map.Add("mappingThreshold", Levels.Threshold);
            foreach (var row in rows)
            {
                int peak;
                if (Levels.Peaks.TryGetValue((string)row["tile"], out peak)) row.Add("peakGrey", peak);
            }
        }
        if (Coordinates != null)
        {
            // The pixel-to-cm fit (ArenaCoordinates) and its error at the tile centres, each tile's beside it.
            map.Add("fitPixelToCm", Coordinates.PixelToCm);
            map.Add("fitRmsErrorCm", Coordinates.RmsErrorCm);
            map.Add("fitMaxErrorAllowedCm", Coordinates.MaxErrorCm);
            // As app-rig-control's LED map (led_map.py) gives them, xCm to the right and yCm down the image. rig.yml's tiles are
            // numbered as the camera sees the floor, so a map that was not refused reads false and within the allowed turn of 0.
            map.Add("cameraRotationDeg", Coordinates.RotationDeg);
            map.Add("cameraRotationMaxAllowedDeg", ArenaCoordinates.MaxRotationDeg);
            map.Add("mirrored", Coordinates.Mirrored);
            foreach (var row in rows)
            {
                double error;
                if (Coordinates.TileErrorsCm.TryGetValue((string)row["tile"], out error)) row.Add("fitErrorCm", error);
                // From where the other tiles put it (ArenaCoordinates.PlaceErrorsCm), judged against fitMaxErrorAllowedCm.
                if (Coordinates.PlaceErrorsCm.TryGetValue((string)row["tile"], out error)) row.Add("placeErrorCm", error);
            }
        }
        map.Add("tiles", rows);
        return JsonConvert.SerializeObject(map, Formatting.Indented);
    }
}

/// <summary>The brightness and grey levels a map was made at (TileMapping), written in Settings_TileMap.</summary>
public class TileMapLevels
{
    /// <summary>Gets rig.yml's ledArena brightness, the trials' and the one set back after the mapping.</summary>
    public int RigBrightness { get; internal set; }

    /// <summary>Gets the brightness the tiles were lit at for the map, rig.yml's or the first rung above it that showed every tile.</summary>
    public int MappingBrightness { get; internal set; }

    /// <summary>Gets the all-off frame's dark level: the lowest grey level with no spot of MinSpotPixels above it.</summary>
    public int DarkLevel { get; internal set; }

    /// <summary>Gets how far above the dark level each tile's peak had to be.</summary>
    public int PeakMargin { get; internal set; }

    /// <summary>Gets the dimmest tile's peak grey level at the mapping brightness.</summary>
    public int DimmestPeak { get; internal set; }

    /// <summary>Gets the grey level the tiles were cut at: halfway between the dark level and the dimmest peak, at most 254.</summary>
    public int Threshold { get; internal set; }

    /// <summary>Gets each tile's peak grey level at the mapping brightness.</summary>
    public IDictionary<string, int> Peaks { get; internal set; }
}

/// <summary>One step of the mapping: the arena command to send now (null for none) and, once, the finished map.</summary>
public class TileMapStep
{
    /// <summary>Gets the arena command to send now (a tile lit white at the mapping's brightness, or every tile off); null with
    /// none. The last step's is every tile off at rig.yml's brightness.</summary>
    public TileLight Light { get; internal set; }

    /// <summary>Gets the finished map, on the last step only; null before.</summary>
    public TileMap Map { get; internal set; }
}

/// <summary>The lit spots in an 8-bit grey frame, as the LED map's calibration (coen-qc-calibrate-led-map) finds them: runs of
/// 8-connected pixels above a grey level, a run under a smallest size (a hot pixel) not counted.</summary>
public static class LitSpots
{
    /// <summary>The brightest pixel of any spot of at least <paramref name="minPixels"/> pixels above <paramref name="level"/>;
    /// 0 with none. The frame is <paramref name="width"/> bytes a row.</summary>
    public static int Peak(byte[] gray, int width, int height, int level, int minPixels)
    {
        var seen = new bool[width * height];
        var stack = new Stack<int>();
        int best = 0;
        for (int start = 0; start < width * height; start++)
        {
            if (seen[start] || gray[start] <= level) continue;
            int count = 0, peak = 0;
            seen[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int at = stack.Pop(), x = at % width, y = at / width;
                count++;
                peak = Math.Max(peak, gray[at]);
                for (int ny = Math.Max(0, y - 1); ny <= Math.Min(height - 1, y + 1); ny++)
                {
                    for (int nx = Math.Max(0, x - 1); nx <= Math.Min(width - 1, x + 1); nx++)
                    {
                        int next = ny * width + nx;
                        if (seen[next] || gray[next] <= level) continue;
                        seen[next] = true;
                        stack.Push(next);
                    }
                }
            }
            if (count >= minPixels) best = Math.Max(best, peak);
        }
        return best;
    }

    /// <summary>The frame's dark level: the lowest grey level, 0 to 254, with no spot of <paramref name="minPixels"/> or more
    /// above it, so a few hot pixels do not count; 255 when there is one at every level.</summary>
    public static int DarkLevel(byte[] gray, int width, int height, int minPixels)
    {
        // A spot above a level lies inside one above any lower level, so the levels with none are one run up to 254.
        if (Peak(gray, width, height, 254, minPixels) > 0) return 255;
        int low = 0, high = 254;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (Peak(gray, width, height, mid, minPixels) > 0) low = mid + 1;
            else high = mid;
        }
        return low;
    }
}

/// <summary>
/// Mapping the tiles, apart from Bonsai so a test can run it, one camera frame at a time, each command read on the
/// SettleFrames-th frame from the first after the arena said it showed that command's frame (Shown: its Arduino's
/// "Bitmask shown, frame N" line, 27 to 107 ms after the send on PINK-ACUTE, more at a new brightness), so SettleFrames covers
/// only the camera's own delay. The confirmation must name the frame sent last: the LedArena piece numbers every frame it
/// writes from 1 and the sketch echoes its low 16 bits, so the frame sent is the one after the last confirmed (the first
/// frame 1) while the mapping is the arena's only sender, and a late confirmation of an earlier frame cannot clear the wait.
/// A command the arena has not said it showed within ShownSeconds of camera time stops the mapping. Every tile off: that frame's dark level D (LitSpots.DarkLevel). Then each tile lit white alone at
/// rig.yml's brightness, every tile off between, the off frame before each tile its background (a pixel bright with every tile
/// off is no tile's). A tile whose lit pixels (above D, background left out) peak under D + PeakMargin starts the tiles again
/// at the next brightness of Ladder above rig.yml's; at 255, every tile is lit and any still dim stops the mapping. Once every
/// tile peaks at least PeakMargin above D, the threshold T is halfway between D and the dimmest tile's peak (at most 254), each
/// tile's pixels above T (background at T left out) are its lit pixels, and the map is made (TileMap: each tile's zone the hull
/// of its lit pixels), its last step every tile off at rig.yml's brightness, so the trials are shown at it. A tile that shares
/// more than MaxSharedLitFraction of its pixels with an earlier one, or whose zone is under MinZoneMedianFraction of the median
/// tile's, stops the mapping, naming it.
/// </summary>
public class TileMapping
{
    /// <summary>The brightnesses the mapping may light the tiles at, dimmest first, as the LED map's calibration tries them; it
    /// starts at rig.yml's and takes only those above it.</summary>
    public static readonly int[] Ladder = { 1, 2, 4, 8, 16, 32, 64, 128, 255 };

    readonly string[] tiles;
    readonly int rigBrightness;
    readonly int settleFrames;
    readonly int peakMargin;
    readonly int minSpotPixels;
    readonly int[] rungs;
    readonly IDictionary<string, double[]> centresCm;
    readonly byte[][] offFrames;   // each tile's all-off frame before it, at this rung
    readonly byte[][] litFrames;   // each tile's lit frame, at this rung
    readonly int[] peaks;
    readonly List<int> dim = new List<int>();   // at the last rung, the tiles that peaked too low
    int rung;
    int darkLevel = -1;
    int width, height;
    bool started;
    int tile = -1;      // the tile lit (or last lit) at this rung, -1 before the first
    bool lit;
    int frames;         // frames since the arena said it showed the last command
    bool done;
    bool awaiting;      // the last command not yet said shown by the arena
    double sentAt;      // the camera time of the frame the last command was sent on
    int lastShown;      // the frame number of the last Bitmask shown line heard, low 16 bits
    bool heard;         // whether any Bitmask shown line has been heard: before one, the first command takes the first that comes
    int expected;       // the frame number the last command's confirmation must name
    readonly List<int> stray = new List<int>();   // confirmations heard while waiting that named another frame

    /// <summary>The mapping of <paramref name="tiles"/>, starting at rig.yml's <paramref name="rigBrightness"/>; with
    /// <paramref name="centresCm"/> (each tile's {x, y} in cm, rig.yml's xCm, yCm), the finished map is fitted to them
    /// (ArenaCoordinates) and a fit that says they disagree stops the mapping. A tile must peak <paramref name="peakMargin"/>
    /// grey levels above the dark level, in spots of at least <paramref name="minSpotPixels"/> pixels.</summary>
    public TileMapping(IList<string> tiles, int rigBrightness, int settleFrames, IDictionary<string, double[]> centresCm = null, int peakMargin = 40, int minSpotPixels = 3)
    {
        this.centresCm = centresCm;
        if (tiles == null || tiles.Count == 0) throw new ArgumentException("TileMapping: no tiles to map.");
        if (tiles.Count > 255) throw new ArgumentException("TileMapping: at most 255 tiles.");
        foreach (var t in tiles) if (!TileNames.IsName(t)) throw new ArgumentException("TileMapping: '" + t + "' is not a tile's name.");
        if (tiles.Distinct().Count() != tiles.Count) throw new ArgumentException("TileMapping: a tile is named twice.");
        if (rigBrightness < 1 || rigBrightness > 255) throw new ArgumentException("TileMapping: rig.yml's brightness " + rigBrightness + " is not 1 to 255.");
        if (settleFrames < 1) throw new ArgumentException("TileMapping: SettleFrames " + settleFrames + " must be 1 or more.");
        if (peakMargin < 1 || peakMargin > 255) throw new ArgumentException("TileMapping: PeakMargin " + peakMargin + " is not 1 to 255.");
        if (minSpotPixels < 1) throw new ArgumentException("TileMapping: MinSpotPixels " + minSpotPixels + " must be 1 or more.");
        this.tiles = tiles.ToArray();
        this.rigBrightness = rigBrightness;
        this.settleFrames = settleFrames;
        this.peakMargin = peakMargin;
        this.minSpotPixels = minSpotPixels;
        rungs = new[] { rigBrightness }.Concat(Ladder.Where(b => b > rigBrightness)).ToArray();
        offFrames = new byte[this.tiles.Length][];
        litFrames = new byte[this.tiles.Length][];
        peaks = new int[this.tiles.Length];
        ShownSeconds = DefaultShownSeconds;
    }

    /// <summary>How long, in seconds of camera time from a send, the arena may take to say it showed the frame: longer than
    /// the LedArena piece waits for each answer (its ReplySeconds, 2 s), which stops the workflow itself on a board that does
    /// not answer, so this ends only a mapping that does not hear the answers (LedArena-Main.Data not given to TileMapper) or
    /// whose frame another sender's replaced.</summary>
    public const double DefaultShownSeconds = 3;

    /// <summary>Gets or sets how long, in seconds of camera time from a send, the arena may take to say it showed the frame
    /// (DefaultShownSeconds) before the mapping stops.</summary>
    public double ShownSeconds { get; set; }

    /// <summary>Gets whether the map is finished.</summary>
    public bool Done { get { return done; } }

    /// <summary>Gets the brightness the tiles are lit at now.</summary>
    public int Brightness { get { return rungs[rung]; } }

    /// <summary>Gets whether the last command sent waits for the arena to say it showed it.</summary>
    public bool Awaiting { get { return awaiting; } }

    /// <summary>Gets the frame number (low 16 bits) the last command's confirmation must name; -1 for the first command
    /// when no Bitmask shown line has been heard yet, which takes the first that comes.</summary>
    public int ExpectedFrame { get { return expected; } }

    /// <summary>The arena said it showed frame <paramref name="frame"/> (its Arduino's "Bitmask shown, frame N" line, N the
    /// frame number's low 16 bits): when it is the frame sent last, that command is shown and its SettleFrames count from the
    /// next camera frame. Any other (a late confirmation of an earlier frame, another sender's) clears nothing; each moves on
    /// the number the next command's frame will have.</summary>
    public void Shown(int frame)
    {
        if (frame < 0 || frame > 65535) throw new ArgumentOutOfRangeException("frame", "TileMapping: a frame number the arena echoes is 0 to 65535.");
        lastShown = frame;
        heard = true;
        if (!awaiting || done) return;
        if (expected >= 0 && frame != expected)
        {
            stray.Add(frame);
            return;
        }
        awaiting = false;
        frames = 0;
    }

    /// <summary>The step after one 8-bit grey frame (<paramref name="stride"/> bytes a row) taken at camera time
    /// <paramref name="seconds"/> (the Harp time); the first frame turns every tile off.</summary>
    public TileMapStep Step(byte[] gray, int width, int height, int stride, double seconds)
    {
        if (done) throw new InvalidOperationException("TileMapping: the map is finished.");
        if (gray == null || width < 1 || height < 1 || stride < width || gray.Length < stride * (height - 1) + width) throw new ArgumentException("TileMapping: the frame's size does not match its pixels.");
        if (!started)
        {
            started = true;
            this.width = width;
            this.height = height;
            return Send(new TileMapStep { Light = TileLight.Off }, seconds);
        }
        if (width != this.width || height != this.height) throw new InvalidOperationException(string.Format("TileMapping: the frame is {0}x{1}, not {2}x{3} as the first.", width, height, this.width, this.height));
        if (awaiting)
        {
            if (seconds - sentAt <= ShownSeconds) return new TileMapStep();
            throw new InvalidOperationException(NotShown(seconds));
        }
        frames++;
        if (frames < settleFrames) return new TileMapStep();
        frames = 0;
        var frame = Packed(gray, stride);
        if (lit)
        {
            lit = false;
            Measure(frame);
            return Send(new TileMapStep { Light = TileLight.Off }, seconds);
        }
        // This frame has every tile off: the first gives the dark level, and each is the next tile's background.
        if (darkLevel < 0)
        {
            darkLevel = LitSpots.DarkLevel(frame, width, height, minSpotPixels);
            if (darkLevel + peakMargin > 255) throw new InvalidOperationException(string.Format("TileMapper: with every tile off the overhead camera sees a spot of {0} pixels or more up to grey level {1}, so no tile can show {2} grey levels above it: take the light or reflection (a status light, the room's lights) out of the camera's view and launch again.", minSpotPixels, darkLevel, peakMargin));
        }
        if (tile + 1 < tiles.Length)
        {
            tile++;
            offFrames[tile] = frame;
            lit = true;
            return Send(new TileMapStep { Light = new TileLight(tiles[tile], 255, 255, 255).WithBrightness(Brightness) }, seconds);
        }
        if (dim.Count > 0) throw new InvalidOperationException(Dim());
        done = true;
        return new TileMapStep { Map = Map(), Light = TileLight.Off.WithBrightness(rigBrightness) };
    }

    // A command sent on the frame at camera time seconds: it waits for the confirmation of the frame after the last confirmed.
    TileMapStep Send(TileMapStep step, double seconds)
    {
        sentAt = seconds;
        frames = 0;
        awaiting = true;
        // Before any line is heard (the arena showed frames before the mapping listened, such as its connect-time blackout),
        // the first confirmation is taken: that first command turns every tile off, so an early one reads nothing wrong.
        expected = heard ? (lastShown + 1) % 65536 : -1;
        stray.Clear();
        return step;
    }

    string NotShown(double seconds)
    {
        var heard = stray.Count == 0 ? "none came" : "it said it showed frame " + string.Join(", ", stray.Distinct()) + " instead (another sender's frame, or one lost)";
        var which = expected >= 0 ? "frame " + expected : "the first frame";
        var line = expected >= 0 ? "'Bitmask shown, frame " + expected + "'" : "'Bitmask shown, frame N'";
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "TileMapper: the LED arena did not say it showed {0}, sent at camera time {1:F3} s, within {2:0.###} s (at {3:F3} s): each command waits for its Arduino's {5} line on LedArena-Main.Data before its settleFrames are counted, and {4}. Check that the workflow gives TileMapper LedArena-Main.Data, that nothing else sends LedArena-Main.Commands while the tiles are mapped, and the arena's USB cable.",
            which, sentAt, ShownSeconds, seconds, heard, line);
    }

    // The lit tile's peak above the dark level, its background left out; under the margin, the next rung starts the tiles again,
    // and at the last every tile is still lit so the error names each dim one.
    void Measure(byte[] frame)
    {
        litFrames[tile] = frame;
        peaks[tile] = LitSpots.Peak(Own(frame, offFrames[tile], darkLevel), width, height, darkLevel, minSpotPixels);
        if (peaks[tile] >= darkLevel + peakMargin) return;
        if (rung + 1 < rungs.Length)
        {
            rung++;
            tile = -1;
        }
        else dim.Add(tile);
    }

    string Dim()
    {
        var need = string.Format("{0} or more (the dark level {1} plus PeakMargin {2})", darkLevel + peakMargin, darkLevel, peakMargin);
        var named = string.Join(", ", dim.Select(i => tiles[i] + " peaked at " + peaks[i]));
        if (dim.Count == tiles.Length)
            return "TileMapper: the overhead camera sees no LED even at full brightness (255): each tile alone needs a peak grey level of " + need + ", and " + named + ". Check the camera's infrared filter, its lens cap and exposure, and that the LEDs light.";
        return "TileMapper: at full brightness (255) the other tiles showed, but " + named + ", under " + need + ": check those tiles' LEDs and wiring at the arena preflight.";
    }

    // The map at the threshold halfway between the dark level and the dimmest peak, each tile's pixels above it, a pixel
    // already above it in the tile's all-off frame left out.
    TileMap Map()
    {
        var dimmest = peaks.Min();
        var threshold = Math.Min(254, (int)Math.Round((darkLevel + dimmest) / 2.0, MidpointRounding.AwayFromZero));
        var labels = new LitLabels(width, height);
        for (int i = 0; i < tiles.Length; i++)
        {
            var overlap = labels.Add(LitRegion.Above(Own(litFrames[i], offFrames[i], threshold), width, height, width, threshold), i + 1);
            var count = overlap.Taken + overlap.Pixels;
            if (count == 0) throw new InvalidOperationException(string.Format("TileMapper: lit, {0} lights no pixel above the mapping's threshold ({1}) that was not already above it with every tile off: check the tile, the camera, stray light on the floor (the arena preflight).", tiles[i], threshold));
            if (overlap.Pixels > MaxSharedLitFraction * count) throw new InvalidOperationException(string.Format("TileMapper: lit, {0} lights pixels {1} already took ({2} of its {3}, more than the {4:0%} a shared border may, at the mapping's threshold {5}): check the arena's wiring.", tiles[i], tiles[overlap.MostLabel - 1], overlap.Pixels, count, MaxSharedLitFraction, threshold));
        }
        var map = new TileMap(tiles, labels);
        map.Levels = new TileMapLevels
        {
            RigBrightness = rigBrightness, MappingBrightness = Brightness, DarkLevel = darkLevel, PeakMargin = peakMargin,
            DimmestPeak = dimmest, Threshold = threshold, Peaks = tiles.Select((t, i) => new { t, i }).ToDictionary(p => p.t, p => peaks[p.i]),
        };
        // Before Ready: a hand or the mouse across a tile's edge leaves part of it unlit.
        var small = SmallZones(map);
        if (small != null) throw new InvalidOperationException("TileMapper: " + small + ".");
        if (centresCm != null)
        {
            // Before Ready: swapped tiles map cleanly but put the live cm wrong, and a layout turned or mirrored against the
            // camera (a reversed strip, a transposed layout) fits with no error but lights each tile somewhere else.
            var fit = ArenaCoordinates.Fit(map, centresCm);
            var problem = fit.Problem();
            if (problem != null) throw new InvalidOperationException("TileMapper: " + problem + ".");
            map.Coordinates = fit;
        }
        return map;
    }

    // The frame's pixels with the padding dropped, width bytes a row.
    byte[] Packed(byte[] gray, int stride)
    {
        var packed = new byte[width * height];
        for (int y = 0; y < height; y++) Array.Copy(gray, y * stride, packed, y * width, width);
        return packed;
    }

    // The lit frame with every pixel above the level in the all-off frame before it set to 0 (a hot pixel, a reflection).
    static byte[] Own(byte[] lit, byte[] off, int level)
    {
        var own = (byte[])lit.Clone();
        for (int i = 0; i < own.Length; i++) if (off[i] > level) own[i] = 0;
        return own;
    }

    /// <summary>
    /// The most of a tile's lit pixels that earlier tiles may already have lit, as a fraction of its lit pixels: a row or column
    /// of camera pixels shared along a border (a tile 40 pixels across shares 1/40 along one side), not a tile lit where another
    /// is (crossed wiring lights most of the same pixels). A fixed value until rig.yml's ledArena tileMapping can carry one,
    /// which is a lib-coen-rigs change. The arena preflight judges by the same number and by MinZoneMedianFraction
    /// (coen-qc-preflight-rig config\thresholds.yml): the two repos move together.
    /// </summary>
    public const double MaxSharedLitFraction = 0.05;

    /// <summary>The least a tile's zone pixel count may be, as a fraction of the median across tiles: a first guess, to check on the arena.</summary>
    public const double MinZoneMedianFraction = 0.7;

    // Why some tiles' zones are under MinZoneMedianFraction of the median zone, naming them and their pixel counts, or null.
    static string SmallZones(TileMap map)
    {
        var counts = map.Tiles.Select(t => map.Region(t).ZonePixelCount).OrderBy(c => c).ToList();
        int n = counts.Count;
        double median = n % 2 == 1 ? counts[n / 2] : (counts[n / 2 - 1] + counts[n / 2]) / 2.0;
        var small = map.Tiles.Select(map.Region).Where(r => r.ZonePixelCount < MinZoneMedianFraction * median).ToList();
        if (small.Count == 0) return null;
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "{0} {1} under {2:0%} of the median tile's zone ({3:0.#} pixels): something covered the tile's edge while it was lit (the mouse or a hand), a patch bright with every tile off (a reflection, a status light) across its edge takes part of it from the tile, or the tile is dim. Take the mouse or hand off and launch again, remove the light or reflection, or check the tile at the arena preflight",
            string.Join(", ", small.Select(r => r.Tile + " (" + r.ZonePixelCount + " zone pixels)")), small.Count == 1 ? "is" : "are", MinZoneMedianFraction, median);
    }
}

[Combinator]
[Description("Maps where each floor tile is in the overhead camera's image (TileMapping): every tile off, its dark level D (the lowest grey level with no spot of MinSpotPixels pixels), then each tile lit white alone at rig.yml's Brightness, raised for the mapping only along 1, 2, 4 ... 128, 255 until every tile peaks PeakMargin above D; the tiles' pixels above the threshold halfway between D and the dimmest tile's peak are taken, each command read SettleFrames camera frames after the arena said it showed it (its 'Bitmask shown, frame N' line for that frame on LedArena-Main.Data, the second input; none within ShownSeconds stops the mapping). Each output is a step: Light (send it to the LED arena; null for none; the last every tile off at rig.yml's Brightness) and, last, Map (to StartZone, and Map.Json() as Settings_TileMap, with the brightness and threshold used); the sequence ends after the map. No tile seen at 255 stops it. Tiles is rig.yml's ledArena tiles, Brightness its brightness and SettleFrames its tileMapping; unset, it refuses to run.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class TileMapper
{
    public TileMapper()
    {
        PeakMargin = 40;
        MinSpotPixels = 3;
        ShownSeconds = TileMapping.DefaultShownSeconds;
    }

    [Description("The tiles to map, separated by commas, in order (rig.yml's ledArena tiles, mapped from the arena's entry); blank, unset, is refused.")]
    public string Tiles { get; set; }

    [Description("rig.yml's ledArena brightness, 1 to 255: the mapping starts at it, raises it only while mapping, and sets it back before Ready; 0, unset, is refused.")]
    public int Brightness { get; set; }

    [Description("Camera frames to wait, from the first after the arena said it showed each command (its 'Bitmask shown, frame N' line on LedArena-Main.Data, the second input), before the frame is read, 1 or more (rig.yml ledArena tileMapping.settleFrames); 0, unset, is refused.")]
    public int SettleFrames { get; set; }

    [Description("How many grey levels above the all-off frame's dark level every tile's brightest pixel must be before the tiles are mapped at that brightness (the LED map calibration's 40).")]
    public int PeakMargin { get; set; }

    [Description("The smallest run of lit pixels counted as a spot, for the dark level and each tile's peak; smaller ones (hot pixels) are noise.")]
    public int MinSpotPixels { get; set; }

    [Description("Each tile's centre on the floor as name:xCm:yCm, separated by commas (rig.yml's ledArena tiles' xCm and yCm, ArenaLayout's CentreList); the finished map is fitted to them, and a tile more than half the smallest tile pitch from where the other tiles put it, or a layout mirrored or turned more than ArenaCoordinates.MaxRotationDeg against the camera (the tiles are numbered as it sees the floor), stops the mapping. Blank, unset, is refused.")]
    public string TileCentres { get; set; }

    internal TileMapping Create()
    {
        if (Brightness <= 0) throw new InvalidOperationException("TileMapper: Brightness is unset: map it from rig.yml's ledArena brightness.");
        if (SettleFrames <= 0) throw new InvalidOperationException("TileMapper: SettleFrames is unset: map it from rig.yml's ledArena tileMapping.settleFrames.");
        var names = TileNames.Split(Tiles);
        if (names.Length == 0) throw new InvalidOperationException("TileMapper: Tiles is unset: map it from rig.yml's ledArena tiles.");
        var centres = ArenaLayout.ParseCentres(TileCentres);
        if (centres.Count == 0) throw new InvalidOperationException("TileMapper: TileCentres is unset: map it from ArenaLayout's CentreList (rig.yml's ledArena tiles' xCm and yCm).");
        return new TileMapping(names, Brightness, SettleFrames, centres, PeakMargin, MinSpotPixels);
    }

    [Description("Seconds of camera time from a send after which a command the arena has not said it showed (no 'Bitmask shown, frame N' line for it on LedArena-Main.Data) stops the mapping: longer than the LedArena piece's own 2 s wait for each answer.")]
    public double ShownSeconds { get; set; }

    /// <summary>The frame number (low 16 bits) of the arena's "Bitmask shown, frame N" line (LedArenaLink.FrameShown); -1
    /// for any other line.</summary>
    public static int ShownFrame(string line)
    {
        int frame;
        if (line == null || !line.StartsWith(LedArenaLink.FrameShown, StringComparison.Ordinal)) return -1;
        if (!int.TryParse(line.Substring(LedArenaLink.FrameShown.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out frame) || frame > 65535) return -1;
        return frame;
    }

    /// <summary>The steps from the overhead camera's frames and the lines the arena's Arduino sends (LedArena-Main.Data):
    /// both are needed, so a workflow that does not give the lines does not build.</summary>
    public IObservable<TileMapStep> Process(IObservable<Timestamped<VideoDataFrame>> frames, IObservable<string> lines)
    {
        return Process(frames.Select(frame => Tuple.Create(frame.Value.Image, frame.Seconds)), lines);
    }

    /// <summary>The same from each frame's image and Harp time.</summary>
    public IObservable<TileMapStep> Process(IObservable<Tuple<IplImage, double>> frames, IObservable<string> lines)
    {
        return Observable.Create<TileMapStep>(observer =>
        {
            var mapping = Create();
            if (ShownSeconds > 0) mapping.ShownSeconds = ShownSeconds;
            // The arena's confirmations, queued without a lock: the LedArena piece passes each line on under its own lock,
            // and each step's command goes into the piece (its lock taken) from the frame handler, so a lock shared by the
            // two could deadlock them. Each camera frame hands the mapping those come since the last, before its step.
            var shown = new System.Collections.Concurrent.ConcurrentQueue<int>();
            Exception linesFailed = null;
            var replies = lines.Subscribe(line =>
            {
                var frame = ShownFrame(line);
                if (frame >= 0) shown.Enqueue(frame);
            }, error => System.Threading.Interlocked.CompareExchange(ref linesFailed, error, null));
            // Every step up to and including the one with the map, then the end.
            var watched = frames.Subscribe(frame =>
            {
                if (mapping.Done) return;
                TileMapStep step;
                try
                {
                    var failed = System.Threading.Volatile.Read(ref linesFailed);
                    if (failed != null) throw new InvalidOperationException("TileMapper: LedArena-Main.Data failed: " + failed.Message, failed);
                    int number;
                    while (shown.TryDequeue(out number)) mapping.Shown(number);
                    int width, height, stride;
                    var gray = LitRegion.Gray(frame.Item1, out width, out height, out stride);
                    step = mapping.Step(gray, width, height, stride, frame.Item2);
                }
                catch (Exception e)
                {
                    observer.OnError(e);
                    return;
                }
                observer.OnNext(step);
                if (step.Map != null) observer.OnCompleted();
            }, observer.OnError, observer.OnCompleted);
            return new System.Reactive.Disposables.CompositeDisposable(watched, replies);
        });
    }
}
