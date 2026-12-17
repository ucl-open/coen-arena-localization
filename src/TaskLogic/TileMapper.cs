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
        if (Coordinates != null)
        {
            // The pixel-to-cm fit (ArenaCoordinates) and its error at the tile centres, each tile's beside it.
            map.Add("fitPixelToCm", Coordinates.PixelToCm);
            map.Add("fitRmsErrorCm", Coordinates.RmsErrorCm);
            map.Add("fitMaxErrorAllowedCm", Coordinates.MaxErrorCm);
            // As app-rig-control's LED map (led_map.py) gives them, xCm to the right and yCm down the image. An upright camera
            // reads about 0 and false; a whole 5 x 5 arena wired reversed fits with no error as a half turn (about 180, false),
            // as a camera turned round does.
            map.Add("cameraRotationDeg", Coordinates.RotationDeg);
            map.Add("mirrored", Coordinates.Mirrored);
            foreach (var row in rows)
            {
                double error;
                if (Coordinates.TileErrorsCm.TryGetValue((string)row["tile"], out error)) row.Add("fitErrorCm", error);
            }
        }
        map.Add("tiles", rows);
        return JsonConvert.SerializeObject(map, Formatting.Indented);
    }
}

/// <summary>One step of the mapping: the arena command to send now (null for none) and, once, the finished map.</summary>
public class TileMapStep
{
    /// <summary>Gets the arena command to send now (a tile lit white, or every tile off); null with none.</summary>
    public TileLight Light { get; internal set; }

    /// <summary>Gets the finished map, on the last step only; null before.</summary>
    public TileMap Map { get; internal set; }
}

/// <summary>
/// Mapping the tiles, apart from Bonsai so a test can run it, one camera frame at a time: every tile off, then each tile in
/// turn lit white for SettleFrames frames, its mask (each pixel above Threshold, LitRegion.Above) taken on the last, then every tile off for
/// SettleFrames frames; after the last tile, the map (TileMap: each tile's zone the hull of its lit pixels). A tile with no pixel
/// above Threshold, or more than MaxSharedLitFraction of whose pixels another tile has already taken, or whose zone is under
/// MinZoneMedianFraction of the median tile's, stops the mapping, naming it.
/// </summary>
public class TileMapping
{
    readonly string[] tiles;
    readonly int threshold;
    readonly int settleFrames;
    readonly IDictionary<string, double[]> centresCm;
    LitLabels labels;
    LitRegion background;   // the pixels bright in the all-off frame before the tile lit now
    int width, height;
    int tile = -1;      // the tile lit (or last lit), -1 before the first
    bool lit;
    int frames;         // frames since the last command
    bool done;

    /// <summary>The mapping of <paramref name="tiles"/>; with <paramref name="centresCm"/> (each tile's {x, y} in cm, rig.yml's
    /// xCm, yCm), the finished map is fitted to them (ArenaCoordinates) and a fit that says they disagree stops the mapping.</summary>
    public TileMapping(IList<string> tiles, int threshold, int settleFrames, IDictionary<string, double[]> centresCm = null)
    {
        this.centresCm = centresCm;
        if (tiles == null || tiles.Count == 0) throw new ArgumentException("TileMapping: no tiles to map.");
        if (tiles.Count > 255) throw new ArgumentException("TileMapping: at most 255 tiles.");
        foreach (var t in tiles) if (!TileNames.IsName(t)) throw new ArgumentException("TileMapping: '" + t + "' is not a tile's name.");
        if (tiles.Distinct().Count() != tiles.Count) throw new ArgumentException("TileMapping: a tile is named twice.");
        if (threshold < 0 || threshold > 255) throw new ArgumentException("TileMapping: Threshold " + threshold + " is not 0 to 255.");
        if (settleFrames < 1) throw new ArgumentException("TileMapping: SettleFrames " + settleFrames + " must be 1 or more.");
        this.tiles = tiles.ToArray();
        this.threshold = threshold;
        this.settleFrames = settleFrames;
    }

    /// <summary>Gets whether the map is finished.</summary>
    public bool Done { get { return done; } }

    /// <summary>The step after one 8-bit grey frame (<paramref name="stride"/> bytes a row); the first frame turns every tile off.</summary>
    public TileMapStep Step(byte[] gray, int width, int height, int stride)
    {
        if (done) throw new InvalidOperationException("TileMapping: the map is finished.");
        if (gray == null || width < 1 || height < 1 || stride < width || gray.Length < stride * (height - 1) + width) throw new ArgumentException("TileMapping: the frame's size does not match its pixels.");
        if (labels == null)
        {
            this.width = width;
            this.height = height;
            labels = new LitLabels(width, height);
            frames = 0;
            return new TileMapStep { Light = TileLight.Off };
        }
        if (width != this.width || height != this.height) throw new InvalidOperationException(string.Format("TileMapping: the frame is {0}x{1}, not {2}x{3} as the first.", width, height, this.width, this.height));
        frames++;
        if (frames < settleFrames) return new TileMapStep();
        frames = 0;
        if (lit)
        {
            Capture(gray, stride);
            lit = false;
            return new TileMapStep { Light = TileLight.Off };
        }
        if (tile + 1 < tiles.Length)
        {
            // This frame has every tile off: what is bright in it (a reflection, a status light) is no tile's.
            background = LitRegion.Above(gray, width, height, stride, threshold);
            tile++;
            lit = true;
            return new TileMapStep { Light = new TileLight(tiles[tile], 255, 255, 255) };
        }
        done = true;
        var map = new TileMap(tiles, labels);
        // Before Ready: a patch bright with every tile off across a tile's edge leaves part of it no tile's.
        var small = SmallZones(map);
        if (small != null) throw new InvalidOperationException("TileMapper: " + small + ".");
        if (centresCm != null)
        {
            // Before Ready: swapped tiles map cleanly but put the live cm wrong.
            var fit = ArenaCoordinates.Fit(map, centresCm);
            var problem = fit.Problem();
            if (problem != null) throw new InvalidOperationException("TileMapper: " + problem + ".");
            map.Coordinates = fit;
        }
        return new TileMapStep { Map = map };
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
            "{0} {1} under {2:0%} of the median tile's zone ({3:0.#} pixels): something covered the tile's edge while it was lit (the mouse or a hand), a patch bright with every tile off (a reflection, a status light) across its edge takes part of it from the tile, or the tile is dim. Take the mouse or hand off and launch again, remove the light or reflection, check the tile at the arena preflight, or lower rig.yml's ledArena tileMapping.threshold",
            string.Join(", ", small.Select(r => r.Tile + " (" + r.ZonePixelCount + " zone pixels)")), small.Count == 1 ? "is" : "are", MinZoneMedianFraction, median);
    }

    // The lit tile's pixels above the threshold (LitRegion.Above) take its label (LitLabels.Add), a pixel an earlier tile took
    // staying the earlier's; none lit, or more shared than MaxSharedLitFraction, stops the mapping.
    void Capture(byte[] gray, int stride)
    {
        // A pixel already bright in the all-off frame before this tile is left out, before the hull and the overlap count.
        var own = (byte[])gray.Clone();
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) if (background.IsLit(x, y)) own[y * stride + x] = 0;
        var overlap = labels.Add(LitRegion.Above(own, width, height, stride, threshold), tile + 1);
        var lit = overlap.Taken + overlap.Pixels;
        if (lit == 0) throw new InvalidOperationException(string.Format("TileMapper: lit, {0} lights no pixel above rig.yml's ledArena tileMapping.threshold ({1}) that was not already bright with every tile off: check the tile, the camera, stray light on the floor (the arena preflight), or lower the threshold.", tiles[tile], threshold));
        if (overlap.Pixels > MaxSharedLitFraction * lit) throw new InvalidOperationException(string.Format("TileMapper: lit, {0} lights pixels {1} already took ({2} of its {3}, more than the {4:0%} a shared border may): raise rig.yml's ledArena tileMapping.threshold ({5}) or check the arena's wiring.", tiles[tile], tiles[overlap.MostLabel - 1], overlap.Pixels, lit, MaxSharedLitFraction, threshold));
    }
}

[Combinator]
[Description("Maps where each floor tile is in the overhead camera's image (TileMapping): every tile off, then each tile lit white in turn, its pixels above Threshold taken after SettleFrames frames, then off. Each output is a step: Light (send it to the LED arena; null for none) and, last, Map (to StartZone, and Map.Json() as Settings_TileMap); the sequence ends after the map. Tiles is rig.yml's ledArena tiles, Threshold and SettleFrames its tileMapping; unset, it refuses to run.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class TileMapper
{
    public TileMapper()
    {
        Threshold = -1;
    }

    [Description("The tiles to map, separated by commas, in order (rig.yml's ledArena tiles, mapped from the arena's entry); blank, unset, is refused.")]
    public string Tiles { get; set; }

    [Description("A lit tile's pixel is above this grey level, 0 to 255 (rig.yml ledArena tileMapping.threshold); -1, unset, is refused.")]
    public int Threshold { get; set; }

    [Description("Frames to wait after each command before the frame is read, 1 or more (rig.yml ledArena tileMapping.settleFrames); 0, unset, is refused.")]
    public int SettleFrames { get; set; }

    [Description("Each tile's centre on the floor as name:xCm:yCm, separated by commas (rig.yml's ledArena tiles' xCm and yCm, ArenaLayout's CentreList); the finished map is fitted to them, and a tile the fit puts more than half the smallest tile pitch from its centre stops the mapping. Blank, unset, is refused.")]
    public string TileCentres { get; set; }

    internal TileMapping Create()
    {
        if (Threshold < 0) throw new InvalidOperationException("TileMapper: Threshold is unset: map it from rig.yml's ledArena tileMapping.threshold.");
        if (SettleFrames <= 0) throw new InvalidOperationException("TileMapper: SettleFrames is unset: map it from rig.yml's ledArena tileMapping.settleFrames.");
        var names = TileNames.Split(Tiles);
        if (names.Length == 0) throw new InvalidOperationException("TileMapper: Tiles is unset: map it from rig.yml's ledArena tiles.");
        var centres = ArenaLayout.ParseCentres(TileCentres);
        if (centres.Count == 0) throw new InvalidOperationException("TileMapper: TileCentres is unset: map it from ArenaLayout's CentreList (rig.yml's ledArena tiles' xCm and yCm).");
        return new TileMapping(names, Threshold, SettleFrames, centres);
    }

    public IObservable<TileMapStep> Process(IObservable<Timestamped<VideoDataFrame>> source)
    {
        return Process(source.Select(frame => frame.Value.Image));
    }

    public IObservable<TileMapStep> Process(IObservable<IplImage> source)
    {
        return Observable.Create<TileMapStep>(observer =>
        {
            var mapping = Create();
            // Every step up to and including the one with the map, then the end.
            return source.Subscribe(image =>
            {
                if (mapping.Done) return;
                TileMapStep step;
                try
                {
                    int width, height, stride;
                    var gray = LitRegion.Gray(image, out width, out height, out stride);
                    step = mapping.Step(gray, width, height, stride);
                }
                catch (Exception e)
                {
                    observer.OnError(e);
                    return;
                }
                observer.OnNext(step);
                if (step.Map != null) observer.OnCompleted();
            }, observer.OnError, observer.OnCompleted);
        });
    }
}
