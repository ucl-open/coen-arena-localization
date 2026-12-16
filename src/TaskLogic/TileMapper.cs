using Bonsai;
using Bonsai.Harp;
using CoenRigs.Video;
using Newtonsoft.Json;
using OpenCV.Net;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;

/// <summary>One tile's place in the camera's image: its pixel count, centroid and bounding box (inclusive), in pixels.</summary>
public class TileRegion
{
    public string Tile { get; internal set; }
    public int PixelCount { get; internal set; }
    public double CentroidX { get; internal set; }
    public double CentroidY { get; internal set; }
    public int Left { get; internal set; }
    public int Top { get; internal set; }
    public int Right { get; internal set; }
    public int Bottom { get; internal set; }
}

/// <summary>Where each tile is in the overhead camera's image (TileMapping): a label per pixel, 0 for none, and each tile's
/// region. Contains says whether a point is on a tile's pixels.</summary>
public class TileMap
{
    readonly byte[] labels;
    readonly string[] tiles;
    readonly Dictionary<string, TileRegion> regions = new Dictionary<string, TileRegion>();

    /// <summary>A map of <paramref name="width"/> by <paramref name="height"/> pixels whose labels (row by row) are each 0 or a
    /// 1-based index into <paramref name="tiles"/>; every tile must have a pixel.</summary>
    public TileMap(int width, int height, string[] tiles, byte[] labels)
    {
        if (labels == null || labels.Length != width * height) throw new ArgumentException("TileMap: labels must hold width x height pixels.");
        Width = width;
        Height = height;
        this.tiles = (string[])tiles.Clone();
        this.labels = (byte[])labels.Clone();
        var sumX = new double[tiles.Length];
        var sumY = new double[tiles.Length];
        var found = new TileRegion[tiles.Length];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int label = labels[y * width + x];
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
            }
        }
        for (int i = 0; i < tiles.Length; i++)
        {
            if (found[i] == null) throw new ArgumentException("TileMap: " + tiles[i] + " has no pixel.");
            found[i].CentroidX = sumX[i] / found[i].PixelCount;
            found[i].CentroidY = sumY[i] / found[i].PixelCount;
            regions.Add(tiles[i], found[i]);
        }
    }

    /// <summary>Gets the image's width, in pixels.</summary>
    public int Width { get; private set; }

    /// <summary>Gets the image's height, in pixels.</summary>
    public int Height { get; private set; }

    /// <summary>Gets the tiles mapped, in the order they were lit.</summary>
    public IList<string> Tiles { get { return Array.AsReadOnly(tiles); } }

    /// <summary>The region of <paramref name="tile"/>; throws naming a tile the map does not hold.</summary>
    public TileRegion Region(string tile)
    {
        TileRegion region;
        if (tile == null || !regions.TryGetValue(tile, out region)) throw new ArgumentException("TileMap: " + (tile ?? "null") + " was not mapped; the map holds " + string.Join(", ", tiles) + ".");
        return region;
    }

    /// <summary>Whether the point (<paramref name="x"/>, <paramref name="y"/>), in pixels, rounded to its pixel, is on
    /// <paramref name="tile"/>'s pixels; false outside the image or for NaN. Throws for a tile the map does not hold.</summary>
    public bool Contains(string tile, double x, double y)
    {
        var index = Array.IndexOf(tiles, tile);
        if (index < 0) Region(tile);
        if (double.IsNaN(x) || double.IsNaN(y)) return false;
        int px = (int)Math.Round(x), py = (int)Math.Round(y);
        if (px < 0 || py < 0 || px >= Width || py >= Height) return false;
        return labels[py * Width + px] == index + 1;
    }

    /// <summary>Settings_TileMap's text: the image size and each tile's name, pixel count, centroid and bounding box.</summary>
    public string Json()
    {
        var rows = tiles.Select(t => regions[t]).Select(r => new Dictionary<string, object>
        {
            { "tile", r.Tile },
            { "pixelCount", r.PixelCount },
            { "centroidXPixels", r.CentroidX },
            { "centroidYPixels", r.CentroidY },
            { "boundingBox", new Dictionary<string, int> { { "left", r.Left }, { "top", r.Top }, { "right", r.Right }, { "bottom", r.Bottom } } },
        }).ToList();
        var map = new Dictionary<string, object> { { "imageWidthPixels", Width }, { "imageHeightPixels", Height }, { "tiles", rows } };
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
/// turn lit white for SettleFrames frames, its mask (each pixel above Threshold) taken on the last, then every tile off for
/// SettleFrames frames; after the last tile, the map. A tile with no pixel above Threshold, or whose pixels another tile has
/// already taken, stops the mapping, naming it.
/// </summary>
public class TileMapping
{
    readonly string[] tiles;
    readonly int threshold;
    readonly int settleFrames;
    byte[] labels;
    int width, height;
    int tile = -1;      // the tile lit (or last lit), -1 before the first
    bool lit;
    int frames;         // frames since the last command
    bool done;

    public TileMapping(IList<string> tiles, int threshold, int settleFrames)
    {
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
            labels = new byte[width * height];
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
            tile++;
            lit = true;
            return new TileMapStep { Light = new TileLight(tiles[tile], 255, 255, 255) };
        }
        done = true;
        return new TileMapStep { Map = new TileMap(width, height, tiles, labels) };
    }

    void Capture(byte[] gray, int stride)
    {
        var label = (byte)(tile + 1);
        int count = 0;
        string overlapped = null;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (gray[y * stride + x] <= threshold) continue;
                var at = y * width + x;
                if (labels[at] != 0)
                {
                    overlapped = tiles[labels[at] - 1];
                    continue;
                }
                labels[at] = label;
                count++;
            }
        }
        if (overlapped != null) throw new InvalidOperationException(string.Format("TileMapper: lit, {0} lights pixels {1} already took: raise rig.yml's ledArena tileMapping.threshold ({2}) or check the arena's wiring.", tiles[tile], overlapped, threshold));
        if (count == 0) throw new InvalidOperationException(string.Format("TileMapper: lit, {0} lights no pixel above rig.yml's ledArena tileMapping.threshold ({1}): check the tile, the camera, or lower the threshold.", tiles[tile], threshold));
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

    internal TileMapping Create()
    {
        if (Threshold < 0) throw new InvalidOperationException("TileMapper: Threshold is unset: map it from rig.yml's ledArena tileMapping.threshold.");
        if (SettleFrames <= 0) throw new InvalidOperationException("TileMapper: SettleFrames is unset: map it from rig.yml's ledArena tileMapping.settleFrames.");
        var names = TileNames.Split(Tiles);
        if (names.Length == 0) throw new InvalidOperationException("TileMapper: Tiles is unset: map it from rig.yml's ledArena tiles.");
        return new TileMapping(names, Threshold, SettleFrames);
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
                    var gray = Frames.Gray(image, out width, out height, out stride);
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
