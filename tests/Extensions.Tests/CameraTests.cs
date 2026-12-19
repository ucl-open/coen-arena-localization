using Microsoft.VisualStudio.TestTools.UnitTesting;
using Bonsai.Harp;
using CoenRigs.Devices;
using CoenRigs.Trials;
using CoenRigs.Video;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Subjects;

static class Frame
{
    /// <summary>A grey frame of width x height (stride width + 3, the padding at 77), every pixel <paramref name="background"/>.</summary>
    public static byte[] Make(int width, int height, byte background, out int stride)
    {
        stride = width + 3;
        var pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (i % stride) >= width ? (byte)77 : background;
        return pixels;
    }

    public static void Fill(byte[] pixels, int stride, int left, int top, int width, int height, byte value)
    {
        for (int y = top; y < top + height; y++) for (int x = left; x < left + width; x++) pixels[y * stride + x] = value;
    }
}

[TestClass]
public class MouseTrackerTests
{
    [TestMethod]
    public void TheLargestDarkBlobIsTheMouseAtItsCentroid()
    {
        int stride;
        var frame = Frame.Make(20, 10, 200, out stride);
        Frame.Fill(frame, stride, 5, 4, 3, 2, 10);   // 6 pixels, centroid (6, 4.5)
        Frame.Fill(frame, stride, 15, 0, 2, 2, 10);  // 4 pixels
        var blob = BlobFinder.Largest(frame, 20, 10, stride, 50, true, 5);
        Assert.IsTrue(blob.Found);
        Assert.AreEqual(6.0, blob.X, 1e-9);
        Assert.AreEqual(4.5, blob.Y, 1e-9);
        Assert.AreEqual(6, blob.Area);
        var small = BlobFinder.Largest(frame, 20, 10, stride, 50, true, 7);
        Assert.IsFalse(small.Found, "the largest is under minAreaPixels");
        Assert.IsTrue(double.IsNaN(small.X) && double.IsNaN(small.Y) && small.Area == 0);
    }

    [TestMethod]
    public void ABrightMouseIsAboveTheThresholdAndDiagonalPixelsAreApart()
    {
        int stride;
        var frame = Frame.Make(10, 10, 20, out stride);
        Frame.Fill(frame, stride, 0, 0, 1, 1, 250);
        Frame.Fill(frame, stride, 1, 1, 1, 1, 250);   // touches the first only at a corner: its own blob
        Frame.Fill(frame, stride, 6, 6, 2, 1, 250);
        var blob = BlobFinder.Largest(frame, 10, 10, stride, 128, false, 1);
        Assert.AreEqual(2, blob.Area);
        Assert.AreEqual(6.5, blob.X, 1e-9);
        Assert.AreEqual(6.0, blob.Y, 1e-9);
        Assert.AreEqual(100 - 4, BlobFinder.Largest(frame, 10, 10, stride, 128, true, 1).Area, "dark: the floor is one big blob");
    }

    [TestMethod]
    public void TheTrackerRefusesUnsetSettingsAndSamplesAFrame()
    {
        var none = Observable.Empty<Timestamped<VideoDataFrame>>();
        foreach (var setup in new Action<MouseTracker>[] { t => t.Threshold = -1, t => t.MouseIsDark = null, t => t.MinAreaPixels = 0 })
        {
            var tracker = new MouseTracker { Threshold = 50, MouseIsDark = true, MinAreaPixels = 5 };
            setup(tracker);
            var e = Assert.ThrowsException<InvalidOperationException>(() => tracker.Process(none).ToList().Wait());
            StringAssert.Contains(e.Message, "rig.yml's ledArena tracking.");
        }
        var set = new MouseTracker { Threshold = 50, MouseIsDark = true, MinAreaPixels = 5 };
        Assert.AreEqual(0, set.Process(none).ToList().Wait().Count);
        Assert.IsNull(new MouseTracker().MouseIsDark, "unset by default");
        Assert.AreEqual(-1, new MouseTracker().Threshold);
        int stride;
        var frame = Frame.Make(20, 10, 200, out stride);
        Frame.Fill(frame, stride, 5, 4, 3, 2, 10);
        var sample = set.Sample(frame, 20, 10, stride, 12.5, 42);
        Assert.AreEqual(12.5, sample.HarpTime);
        Assert.AreEqual(42L, sample.FrameId);
        Assert.AreEqual(6.0, sample.XPixels, 1e-9);
        Assert.AreEqual(6, sample.AreaPixels);
        Assert.IsTrue(sample.Found);
    }

    // Two tiles, 10 pixels square and 10 apart, in a 60 x 30 frame: the arena is their hull (x 10 to 29, y 10 to 19) and half
    // the pitch past it, 5 pixels.
    static TileMap TwoTiles()
    {
        var labels = new LitLabels(60, 30);
        for (int tile = 0; tile < 2; tile++)
        {
            int stride;
            var lit = Frame.Make(60, 30, 0, out stride);
            Frame.Fill(lit, stride, 10 + 10 * tile, 10, 10, 10, 255);
            labels.Add(LitRegion.Above(lit, 60, 30, stride, 128), tile + 1);
        }
        return new TileMap(new[] { "tile01", "tile02" }, labels);
    }

    [TestMethod]
    public void OnceMappedOnlyTheArenaIsSearched()
    {
        var map = TwoTiles();
        Assert.AreEqual(5, map.ArenaMarginPixels, 1e-9, "half the 10 pixel pitch");
        Assert.IsTrue(map.InArena(5, 15) && map.InArena(34, 15) && map.InArena(20, 24) && map.InArena(7, 7) && map.InArena(20, 15));
        Assert.IsFalse(map.InArena(4, 15) || map.InArena(35, 15) || map.InArena(6, 6), "past the margin, and past it at a corner, rounded");
        var tracker = new MouseTracker { Threshold = 50, MouseIsDark = true, MinAreaPixels = 5 };
        int stride;
        var frame = Frame.Make(60, 30, 200, out stride);
        Frame.Fill(frame, stride, 7, 11, 5, 3, 10);    // the mouse at the edge tile, over its left edge: 15 pixels, centroid (9, 12)
        Frame.Fill(frame, stride, 45, 2, 8, 8, 10);    // a larger dark object outside the arena (a spout mount, the bench)
        var before = tracker.Sample(frame, 60, 30, stride, 0, 0);
        Assert.AreEqual(64, before.AreaPixels, "no map yet: the whole frame, as before");
        var after = tracker.Sample(frame, 60, 30, stride, 0, 0, map);
        Assert.AreEqual(15, after.AreaPixels, "the mouse, whole, though it reaches past the tile");
        Assert.AreEqual(9.0, after.XPixels, 1e-9);
        Assert.AreEqual(12.0, after.YPixels, 1e-9);
        Frame.Fill(frame, stride, 7, 11, 5, 3, 200);
        Assert.IsFalse(tracker.Sample(frame, 60, 30, stride, 0, 0, map).Found, "only the object outside: no mouse");
        var small = Frame.Make(50, 30, 200, out stride);
        StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => tracker.Sample(small, 50, 30, stride, 0, 0, map)).Message, "the tile map's is 60x30");
    }
}

[TestClass]
public class TileMapperTests
{
    // Three tiles' places in a 30 x 10 frame; the frame shows the arena's last command, its tile at 250 on a floor of 10.
    static readonly Dictionary<string, int[]> Places = new Dictionary<string, int[]>
    {
        { "tile01", new[] { 1, 1, 8, 8 } }, { "tile02", new[] { 11, 1, 8, 8 } }, { "tile03", new[] { 21, 2, 7, 7 } },
    };

    /// <summary>The LED arena as the mapping sees it, a camera frame at a time (150 a second): each command sent is numbered from
    /// 1, as the LedArena piece numbers frames, shown and confirmed Lag frames later (never with Lag -1); with Stale, each send
    /// is at once followed by a late confirmation of the frame before it.</summary>
    internal sealed class FakeArena
    {
        readonly List<Tuple<int, int, TileLight>> pending = new List<Tuple<int, int, TileLight>>();   // due frame, number, light
        int now;
        public int Sent;    // frames the piece had numbered before the mapping listened (their lines unheard)
        public int Lag;
        public bool Stale;
        public TileLight Displayed = TileLight.Off;

        // The frame's step, then the lines that come before the next frame (each confirmation shows its light).
        public TileMapStep Step(TileMapping mapping, byte[] frame, int width, int height, int stride)
        {
            var step = mapping.Step(frame, width, height, stride, now / 150.0);
            if (step.Light != null)
            {
                Sent++;
                if (Stale && Sent > 1) pending.Add(Tuple.Create(now, Sent - 1, (TileLight)null));
                if (Lag >= 0) pending.Add(Tuple.Create(now + Lag, Sent, step.Light));
            }
            foreach (var due in pending.Where(p => p.Item1 <= now).ToList())
            {
                pending.Remove(due);
                if (due.Item3 != null) Displayed = due.Item3;
                mapping.Shown(due.Item2);
            }
            now++;
            return step;
        }
    }

    static List<TileMapStep> Run(TileMapping mapping, Dictionary<string, int[]> places, List<string> commands, FakeArena arena = null)
    {
        arena = arena ?? new FakeArena();
        var steps = new List<TileMapStep>();
        for (int frames = 0; frames < 2000 && !mapping.Done; frames++)
        {
            int stride;
            var frame = Frame.Make(30, 10, 10, out stride);
            int[] at;
            var shown = arena.Displayed;
            if (!shown.IsOff && places.TryGetValue(shown.Tile, out at)) Frame.Fill(frame, stride, at[0], at[1], at[2], at[3], 250);
            var step = arena.Step(mapping, frame, 30, 10, stride);
            steps.Add(step);
            if (step.Light != null) commands.Add(step.Light.ToString());
        }
        return steps;
    }

    [DataTestMethod]
    [DataRow(0, false, 0)]
    [DataRow(4, false, 0)]   // the arena shows each frame 4 camera frames after the send: settleFrames 2 alone would read it dark
    [DataRow(4, true, 0)]    // and each send is followed at once by a late confirmation of the frame before it, which clears nothing
    [DataRow(4, false, 6)]   // the arena had shown 6 frames before the mapping listened: its first command takes frame 7
    public void EachTileIsLitInTurnAndMappedOnceTheArenaSaysItShowedIt(int lag, bool stale, int before)
    {
        var commands = new List<string>();
        var steps = Run(new TileMapping(new[] { "tile01", "tile02", "tile03" }, 100, 2), Places, commands, new FakeArena { Lag = lag, Stale = stale, Sent = before });
        CollectionAssert.AreEqual(new[] { "off", "tile01 (255, 255, 255) at brightness 100", "off", "tile02 (255, 255, 255) at brightness 100", "off",
            "tile03 (255, 255, 255) at brightness 100", "off", "off at brightness 100" }, commands);
        Assert.AreEqual(1 + 7 * (lag + 2), steps.Count, "the first frame, then each command SettleFrames frames after its confirmation, then the map with every tile off");
        var map = steps.Last().Map;
        Assert.IsNotNull(map);
        Assert.IsTrue(steps.Take(steps.Count - 1).All(s => s.Map == null));
        Assert.IsTrue(map.Contains("tile02", 15, 5));
        Assert.IsFalse(map.Contains("tile01", 15, 5));
        Assert.IsFalse(map.Contains("tile02", 10, 5), "the gap between tiles");
        Assert.IsFalse(map.Contains("tile02", double.NaN, 5));
        Assert.IsFalse(map.Contains("tile02", -3, 5));
        Assert.AreEqual("tile02", map.TileAt(15, 5));
        Assert.AreEqual("tile03", map.TileAt(23.4, 4.6), "rounded to its pixel");
        Assert.AreEqual("", map.TileAt(10, 5), "the gap between tiles: none");
        Assert.AreEqual("", map.TileAt(double.NaN, 5));
        Assert.AreEqual("", map.TileAt(31, 5), "outside the image");
        var region = map.Region("tile03");
        Assert.AreEqual(49, region.PixelCount);
        Assert.AreEqual(24.0, region.CentroidX, 1e-9);
        Assert.AreEqual(5.0, region.CentroidY, 1e-9);
        Assert.AreEqual(21, region.Left);
        Assert.AreEqual(27, region.Right);
        Assert.AreEqual(2, region.Top);
        Assert.AreEqual(8, region.Bottom);
        var json = Newtonsoft.Json.Linq.JObject.Parse(map.Json());
        Assert.AreEqual(30, (int)json["imageWidthPixels"]);
        Assert.AreEqual("tile03", (string)json["tiles"][2]["tile"]);
        Assert.AreEqual(49, (int)json["tiles"][2]["pixelCount"]);
        Assert.AreEqual(27, (int)json["tiles"][2]["boundingBox"]["right"]);
        Assert.ThrowsException<ArgumentException>(() => map.Contains("tile04", 1, 1));
    }

    [TestMethod]
    public void ATileThatLightsNothingOrAnotherTilesPixelsStopsTheMapping()
    {
        var dark = new Dictionary<string, int[]>(Places);
        dark.Remove("tile03");
        var e = Assert.ThrowsException<InvalidOperationException>(() => Run(new TileMapping(new[] { "tile01", "tile02", "tile03" }, 100, 2), dark, new List<string>()));
        StringAssert.Contains(e.Message, "at full brightness (255) the other tiles showed, but tile03 peaked at 0, under 50 or more (the dark level 10 plus PeakMargin 40)");
        var overlapping = new Dictionary<string, int[]>(Places);
        overlapping["tile02"] = new[] { 6, 1, 8, 8 };
        e = Assert.ThrowsException<InvalidOperationException>(() => Run(new TileMapping(new[] { "tile01", "tile02", "tile03" }, 100, 2), overlapping, new List<string>()));
        StringAssert.Contains(e.Message, "tile02 lights pixels tile01 already took");
    }

    [TestMethod]
    public void TwoTilesSwappedInRigYmlStopTheMappingNamingThemAndTheFitIsLogged()
    {
        // A 3 x 3 arena, tiles 10 pixels apart, the camera 2 pixels to the cm: rig.yml's centres 5 cm apart.
        var paint = new Dictionary<string, Action<byte[], int>>();
        var centres = new Dictionary<string, double[]>();
        for (int i = 0; i < 9; i++)
        {
            int left = 2 + 10 * (i % 3), top = 2 + 10 * (i / 3);
            var name = string.Format("tile{0:00}", i + 1);
            paint.Add(name, (f, s) => Frame.Fill(f, s, left, top, 6, 6, 250));
            centres.Add(name, new[] { (left + 2.5) / 2, (top + 2.5) / 2 });   // xCm right, yCm down the image, tile01 top left
        }
        var map = MapWith(34, 34, paint, centres);
        Assert.AreEqual(0, map.Coordinates.RmsErrorCm, 1e-9);
        var json = Newtonsoft.Json.Linq.JObject.Parse(map.Json());
        Assert.AreEqual(0, (double)json["fitRmsErrorCm"], 1e-9);
        Assert.AreEqual(2.5, (double)json["fitMaxErrorAllowedCm"], 1e-9, "half the 5 cm pitch");
        Assert.AreEqual(0, (double)json["tiles"][4]["fitErrorCm"], 1e-9);
        Assert.AreEqual(0, (double)json["cameraRotationDeg"], 1e-9);
        Assert.IsFalse((bool)json["mirrored"], "an upright camera, as app-rig-control's led_map.py reads it");
        // The saved zone hulls and fit rebuild each pixel's tile and each point's cm.
        var hulls = map.Tiles.Select((t, i) => json["tiles"][i]["zoneHullPixels"].ToObject<int[][]>()).ToList();
        for (int y = 0; y < 34; y++)
        {
            for (int x = 0; x < 34; x++)
            {
                var inside = hulls.Select((h, i) => InHull(h, x, y) ? map.Tiles[i] : null).Where(t => t != null).ToList();
                Assert.AreEqual(map.TileAt(x, y), inside.SingleOrDefault() ?? "", "pixel (" + x + ", " + y + ")");
            }
        }
        var fit = json["fitPixelToCm"];
        foreach (var point in new[] { new[] { 0.0, 0.0 }, new[] { 17.3, 5.2 }, new[] { 33.0, 29.5 } })
        {
            double xCm, yCm;
            map.Coordinates.ToCm(point[0], point[1], out xCm, out yCm);
            Assert.AreEqual(xCm, (double)fit["xCm"][0] + (double)fit["xCm"][1] * point[0] + (double)fit["xCm"][2] * point[1], 1e-9);
            Assert.AreEqual(yCm, (double)fit["yCm"][0] + (double)fit["yCm"][1] * point[0] + (double)fit["yCm"][2] * point[1], 1e-9);
        }
        Assert.AreEqual(5, (double)json["arenaMarginPixels"], 1e-9, "half the 10 pixel pitch");
        Assert.IsTrue(json["arenaHullPixels"].ToObject<int[][]>().Length >= 4);
        // tile05 and tile06 swapped in rig.yml: each maps cleanly, but sits a pitch from its centre.
        var swapped = new Dictionary<string, double[]>(centres);
        swapped["tile05"] = centres["tile06"];
        swapped["tile06"] = centres["tile05"];
        var e = Assert.ThrowsException<InvalidOperationException>(() => MapWith(34, 34, paint, swapped));
        StringAssert.Contains(e.Message, "TileMapper: the tile map does not match rig.yml's ledArena.main tile centres");
        StringAssert.Matches(e.Message, new System.Text.RegularExpressions.Regex(@"tile0[56] is \d\.\d cm, tile0[56] is \d\.\d cm from where the camera's fit puts them, more than 2\.5 cm"));
        StringAssert.Contains(e.Message, "Run the arena preflight, whose tile check names swapped tiles");
        StringAssert.Contains(e.Message, "tile05 and tile06 look swapped");
    }

    // rig.yml's tiles numbered as the camera sees the floor (tile01 top left, xCm to the right, yCm down the image), on a 5 x 5
    // arena of 10 cm tiles, 10 pixels apart; each layout lights tile (column c, row r) of rig.yml where the camera sees it.
    static readonly Dictionary<string, Func<int, int, int[]>> Seen = new Dictionary<string, Func<int, int, int[]>>
    {
        { "upright", (c, r) => new[] { c, r } },
        { "transposed", (c, r) => new[] { r, c } },                // rows for columns: PINK-ACUTE's arena on 18 Dec 2026
        { "reversed", (c, r) => new[] { 4 - c, 4 - r } },          // the strip wired end to end reversed, or a camera turned round
        { "rotated90", (c, r) => new[] { r, 4 - c } },             // a camera turned a quarter without rig.yml renumbered
        { "mirroredLeftRight", (c, r) => new[] { 4 - c, r } },
        { "mirroredUpDown", (c, r) => new[] { c, 4 - r } },
        { "swapped", (c, r) => r == 2 && c == 1 ? new[] { 2, 2 } : r == 2 && c == 2 ? new[] { 1, 2 } : new[] { c, r } },   // tile12 and tile13
        { "topRowShifted", (c, r) => new[] { c, r } },              // rig.yml's top row one tile right (its xCm 10 too many)
    };

    [DataTestMethod]
    [DataRow("upright", null, null)]
    [DataRow("transposed", "the tile map is transposed (its rows are the camera's columns)", "tile02 lies below tile01 in the image, not right of it;")]
    [DataRow("reversed", "the tile map is reversed (a half turn, tile01 at the bottom right)", "tile02 lies left of tile01 in the image, not right of it;")]
    [DataRow("rotated90", "the tile map is rotated 90 degrees", "tile02 lies above tile01 in the image, not right of it;")]
    [DataRow("mirroredLeftRight", "the tile map is mirrored left-right (tile01 at the top right)", "tile02 lies left of tile01 in the image, not right of it;")]
    [DataRow("mirroredUpDown", "the tile map is mirrored up-down (tile01 at the bottom left)", "tile06 lies above tile01 in the image, not below it;")]
    [DataRow("swapped", "tile12 is 10.0 cm, tile13 is 10.0 cm from where the camera's fit puts them", "tile12 and tile13 look swapped")]
    [DataRow("topRowShifted", "the tile map does not match rig.yml's ledArena.main tile centres", "tile01 is 10.0 cm, tile02 is 10.0 cm, tile03 is 10.0 cm, tile04 is 10.0 cm and 1 more from where")]
    public void ALayoutTurnedMirroredOrOutOfPlaceAgainstTheCameraStopsTheMappingSayingHow(string layout, string what, string where)
    {
        var paint = new Dictionary<string, Action<byte[], int>>();
        var centres = new Dictionary<string, double[]>();
        for (int i = 0; i < 25; i++)
        {
            var seen = Seen[layout](i % 5, i / 5);
            int left = 2 + 10 * seen[0], top = 2 + 10 * seen[1];
            var name = string.Format("tile{0:00}", i + 1);
            paint.Add(name, (f, s) => Frame.Fill(f, s, left, top, 6, 6, 250));
            centres.Add(name, new[] { 5 + 10.0 * (i % 5) + (layout == "topRowShifted" && i < 5 ? 10 : 0), 5 + 10.0 * (i / 5) });
        }
        if (what == null)
        {
            var map = MapWith(54, 54, paint, centres);
            var json = Newtonsoft.Json.Linq.JObject.Parse(map.Json());
            Assert.AreEqual(0, (double)json["cameraRotationDeg"], 1e-9);
            Assert.AreEqual(10, (double)json["cameraRotationMaxAllowedDeg"], 1e-9);
            Assert.IsFalse((bool)json["mirrored"]);
            Assert.AreEqual(0, (double)json["tiles"][0]["placeErrorCm"], 1e-9);
            return;
        }
        var e = Assert.ThrowsException<InvalidOperationException>(() => MapWith(54, 54, paint, centres));
        StringAssert.StartsWith(e.Message, "TileMapper: ");
        StringAssert.Contains(e.Message, what);
        StringAssert.Contains(e.Message, where);
        if (layout == "swapped" || layout == "topRowShifted")
        {
            // Out of place, but the rest of the arena is the right way round: no word of a turn.
            StringAssert.Contains(e.Message, "Run the arena preflight");
            Assert.IsFalse(e.Message.Contains("Renumber"), e.Message);
        }
        else
        {
            StringAssert.Contains(e.Message, "Renumber rig.yml's ledArena.main tiles (xCm, yCm) as the overhead camera sees the floor");
            StringAssert.Contains(e.Message, "LED map calibration (coen-qc-calibrate-led-map)");
            Assert.IsFalse(e.Message.Contains("does not match"), "every tile fits the turned layout: " + e.Message);
        }
    }

    [TestMethod]
    public void AWrongTileAtASmallArenasCornerCannotHideInTheFit()
    {
        // 3 x 2 tiles: a corner's leverage is 0.58, so a plain fit leaves it only 0.42 of its 10 cm (4.2 cm, under the 5 cm
        // allowed); from where the other five put it, it is the whole 10 cm.
        var paint = new Dictionary<string, Action<byte[], int>>();
        var centres = new Dictionary<string, double[]>();
        for (int i = 0; i < 6; i++)
        {
            int left = 2 + 10 * (i % 3), top = 2 + 10 * (i / 3);
            var name = string.Format("tile{0:00}", i + 1);
            paint.Add(name, (f, s) => Frame.Fill(f, s, left, top, 6, 6, 250));
            centres.Add(name, new[] { 5 + 10.0 * (i % 3), 5 + 10.0 * (i / 3) });
        }
        centres["tile06"] = new[] { 35.0, 15.0 };   // rig.yml's xCm one tile too far
        var e = Assert.ThrowsException<InvalidOperationException>(() => MapWith(34, 24, paint, centres));
        StringAssert.Contains(e.Message, "tile06 is 10.0 cm from where the camera's fit puts it, more than 5 cm");
    }

    // Whether the pixel is on or inside the convex polygon (vertices in turn, either way round).
    static bool InHull(int[][] hull, int x, int y)
    {
        if (hull.Length < 3) return hull.Any(p => p[0] == x && p[1] == y);
        int below = 0, above = 0;
        for (int k = 0; k < hull.Length; k++)
        {
            int[] a = hull[k], b = hull[(k + 1) % hull.Length];
            long cross = (long)(b[0] - a[0]) * (y - a[1]) - (long)(b[1] - a[1]) * (x - a[0]);
            if (cross < 0) below++;
            if (cross > 0) above++;
        }
        return below == 0 || above == 0;
    }

    // The map of tiles lit in the dictionary's order on a width x height floor of 10, each lit tile drawn by its painter at 250.
    static TileMap MapWith(int width, int height, Dictionary<string, Action<byte[], int>> paint, IDictionary<string, double[]> centresCm = null, Action<byte[], int> always = null)
    {
        var mapping = new TileMapping(paint.Keys.ToList(), 100, 1, centresCm);
        var arena = new FakeArena();
        for (int frames = 0; frames < 1000; frames++)
        {
            int stride;
            var frame = Frame.Make(width, height, 10, out stride);
            if (always != null) always(frame, stride);
            if (!arena.Displayed.IsOff) paint[arena.Displayed.Tile](frame, stride);
            var step = arena.Step(mapping, frame, width, height, stride);
            if (step.Map != null) return step.Map;
        }
        Assert.Fail("the mapping never finished");
        return null;
    }

    [TestMethod]
    public void ATilesZoneIsItsLitPixelsHullSoLedGapsAndAMouseDoNotHoleIt()
    {
        var map = MapWith(116, 40, new Dictionary<string, Action<byte[], int>>
        {
            // LEDs with dark gaps between them: interior rows and columns every 5 pixels unlit.
            { "tile01", (f, s) => { Frame.Fill(f, s, 2, 2, 30, 30, 250); for (int k = 7; k < 32; k += 5) { Frame.Fill(f, s, k, 3, 1, 28, 10); Frame.Fill(f, s, 3, k, 28, 1, 10); } } },
            // A mouse sitting on the tile while it was mapped: a dark ellipse in its middle.
            { "tile02", (f, s) => { Frame.Fill(f, s, 40, 2, 30, 30, 250); for (int y = 0; y < 40; y++) for (int x = 0; x < 116; x++) if ((x - 55) * (x - 55) / 64.0 + (y - 17) * (y - 17) / 16.0 <= 1) f[y * s + x] = 10; } },
            // A camera turned 45 degrees: the tile is a diamond (685 pixels, over 70% of the others' 900).
            { "tile03", (f, s) => { for (int y = 0; y < 40; y++) for (int x = 0; x < 116; x++) if (Math.Abs(x - 96) + Math.Abs(y - 19) <= 18) f[y * s + x] = 250; } },
        });
        Assert.AreEqual("tile01", map.TileAt(12, 12), "an LED gap");
        Assert.AreEqual("tile01", map.TileAt(7, 20));
        Assert.AreEqual(900, map.Region("tile01").ZonePixelCount);
        Assert.IsTrue(map.Region("tile01").PixelCount < 800, "the lit pixels are fewer: " + map.Region("tile01").PixelCount);
        Assert.IsTrue(map.Contains("tile02", 55, 17), "where the mouse sat");
        Assert.AreEqual(900, map.Region("tile02").ZonePixelCount);
        Assert.AreEqual("", map.TileAt(36, 17), "the floor between tiles is no tile's");
        Assert.AreEqual("tile03", map.TileAt(96, 19));
        Assert.AreEqual("", map.TileAt(110, 32), "a turned tile's zone has no bounding box corners");
        Assert.AreEqual(map.Region("tile03").PixelCount, map.Region("tile03").ZonePixelCount, "a convex tile's zone is its lit pixels");
        Assert.AreEqual(900, (int)Newtonsoft.Json.Linq.JObject.Parse(map.Json())["tiles"][1]["zonePixelCount"]);
    }

    [TestMethod]
    public void AnUnlitPixelInTwoZonesGoesToTheNearerLitCentroidAndALitOneStaysItsTiles()
    {
        var map = MapWith(40, 20, new Dictionary<string, Action<byte[], int>>
        {
            // tile01 with a notch in its right side, unlit, which its hull fills.
            { "tile01", (f, s) => { Frame.Fill(f, s, 0, 6, 20, 8, 250); Frame.Fill(f, s, 15, 7, 5, 6, 10); } },
            // tile02 reaching into that notch, one LED dark at (19, 9).
            { "tile02", (f, s) => { Frame.Fill(f, s, 16, 7, 20, 6, 250); Frame.Fill(f, s, 19, 9, 1, 1, 10); } },
        });
        Assert.AreEqual("tile01", map.TileAt(15, 9), "in tile01's hull alone");
        Assert.AreEqual("tile02", map.TileAt(17, 9), "lit by tile02, inside tile01's hull");
        Assert.AreEqual("tile02", map.TileAt(19, 9), "unlit in both hulls, nearer tile02's lit centroid (25.6) than tile01's (7.8)");
    }

    [TestMethod]
    public void ASteadyBrightSpotIsNoTilesPixel()
    {
        // A reflection at 180 in every frame, in the gap between the tiles: the dark level rises to it, so the threshold is above
        // it (215, halfway to the tiles' 250) and neither tile takes it.
        var map = MapWith(64, 30, new Dictionary<string, Action<byte[], int>>
        {
            { "tile01", (f, s) => Frame.Fill(f, s, 0, 0, 30, 30, 250) },
            { "tile02", (f, s) => Frame.Fill(f, s, 34, 0, 30, 30, 250) },
        }, null, (f, s) => Frame.Fill(f, s, 30, 14, 4, 3, 180));
        Assert.AreEqual(180, map.Levels.DarkLevel);
        Assert.AreEqual(215, map.Levels.Threshold);
        Assert.AreEqual(900, map.Region("tile01").ZonePixelCount, "tile01's zone does not stretch to the spot");
        Assert.AreEqual(900, map.Region("tile02").PixelCount);
        Assert.AreEqual("", map.TileAt(31, 15), "the spot is no tile's");
        // One too bright for any tile to show above it stops the mapping before a tile is lit.
        var e = Assert.ThrowsException<InvalidOperationException>(() => MapWith(64, 30, new Dictionary<string, Action<byte[], int>>
        {
            { "tile01", (f, s) => Frame.Fill(f, s, 0, 0, 30, 30, 250) },
        }, null, (f, s) => Frame.Fill(f, s, 30, 14, 4, 3, 230)));
        StringAssert.Contains(e.Message, "with every tile off the overhead camera sees a spot of 3 pixels or more up to grey level 230");
    }

    [TestMethod]
    public void AOnePixelSharedBorderMapsAndARealOverlapIsRefused()
    {
        Func<int, Dictionary<string, Action<byte[], int>>> tiles = second => new Dictionary<string, Action<byte[], int>>
        {
            { "tile01", (f, s) => Frame.Fill(f, s, 0, 0, 30, 30, 250) },
            { "tile02", (f, s) => Frame.Fill(f, s, second, 0, 30, 30, 250) },
        };
        var map = MapWith(60, 30, tiles(29));
        Assert.AreEqual("tile01", map.TileAt(29, 10), "the shared column stays the first tile's");
        Assert.AreEqual("tile02", map.TileAt(30, 10));
        Assert.AreEqual(870, map.Region("tile02").ZonePixelCount);
        var e = Assert.ThrowsException<InvalidOperationException>(() => MapWith(60, 30, tiles(24)));
        StringAssert.Contains(e.Message, "tile02 lights pixels tile01 already took (180 of its 900, more than the 5% a shared border may, at the mapping's threshold 130)");
    }

    [TestMethod]
    public void AHandAcrossATilesEdgeShrinksItsZoneAndStopsTheMapping()
    {
        // Three tiles 30 pixels square; a hand covers tile02's right half while it is lit.
        Func<Action<byte[], int>, Dictionary<string, Action<byte[], int>>> tiles = third => new Dictionary<string, Action<byte[], int>>
        {
            { "tile01", (f, s) => Frame.Fill(f, s, 0, 0, 30, 30, 250) },
            { "tile02", (f, s) => Frame.Fill(f, s, 32, 0, 15, 30, 250) },
            { "tile03", third },
        };
        Action<byte[], int> square = (f, s) => Frame.Fill(f, s, 64, 0, 30, 30, 250);
        var e = Assert.ThrowsException<InvalidOperationException>(() => MapWith(96, 30, tiles(square)));
        StringAssert.Contains(e.Message, "TileMapper: tile02 (450 zone pixels) is under 70% of the median tile's zone (900 pixels): something covered the tile's edge while it was lit (the mouse or a hand)");
        // Slightly unequal tiles (900, 870 with a column covered, and 784 zone pixels) map.
        var map = MapWith(96, 30, new Dictionary<string, Action<byte[], int>>
        {
            { "tile01", (f, s) => Frame.Fill(f, s, 0, 0, 30, 30, 250) },
            { "tile02", (f, s) => Frame.Fill(f, s, 33, 0, 29, 30, 250) },
            { "tile03", (f, s) => Frame.Fill(f, s, 65, 1, 28, 28, 250) },
        });
        Assert.AreEqual(784, map.Region("tile03").ZonePixelCount);
    }


    // A mapping run on frames of 30 x 10, floor 10, each lit tile painted by paint(frame, stride, the light shown); every light sent
    // goes into lights. Returns the map, or throws as the mapping does.
    static TileMap MapLit(TileMapping mapping, Action<byte[], int, TileLight> paint, List<TileLight> lights)
    {
        var arena = new FakeArena();
        for (int frames = 0; frames < 2000; frames++)
        {
            int stride;
            var frame = Frame.Make(30, 10, 10, out stride);
            if (!arena.Displayed.IsOff) paint(frame, stride, arena.Displayed);
            var step = arena.Step(mapping, frame, 30, 10, stride);
            if (step.Light != null) lights.Add(step.Light);
            if (step.Map != null) return step.Map;
        }
        Assert.Fail("the mapping never finished");
        return null;
    }

    [TestMethod]
    public void TheDarkLevelIgnoresHotPixelsAndAHotPixelIsNoTilesPixel()
    {
        int stride;
        var frame = Frame.Make(30, 10, 10, out stride);
        Frame.Fill(frame, stride, 3, 3, 1, 1, 255);    // a hot pixel
        Frame.Fill(frame, stride, 20, 5, 2, 1, 200);   // two more side by side
        var packed = Enumerable.Range(0, 10).SelectMany(y => frame.Skip(y * stride).Take(30)).ToArray();
        Assert.AreEqual(10, LitSpots.DarkLevel(packed, 30, 10, 3), "spots under 3 pixels do not count");
        Assert.AreEqual(200, LitSpots.DarkLevel(packed, 30, 10, 2));
        Assert.AreEqual(10, LitSpots.DarkLevel(Enumerable.Repeat((byte)10, 300).ToArray(), 30, 10, 3), "a flat floor of 10: nothing above 10");
        Assert.AreEqual(255, LitSpots.DarkLevel(Enumerable.Repeat((byte)255, 300).ToArray(), 30, 10, 3));
        // A hot pixel in the gap between two tiles, bright in every frame: not a lit pixel of the tile lit, so its zone keeps its shape.
        var map = MapWith(64, 30, new Dictionary<string, Action<byte[], int>>
        {
            { "tile01", (f, s) => Frame.Fill(f, s, 0, 0, 30, 30, 250) },
            { "tile02", (f, s) => Frame.Fill(f, s, 34, 0, 30, 30, 250) },
        }, null, (f, s) => Frame.Fill(f, s, 31, 15, 1, 1, 255));
        Assert.AreEqual(10, map.Levels.DarkLevel);
        Assert.AreEqual(130, map.Levels.Threshold, "halfway between 10 and 250");
        Assert.AreEqual(900, map.Region("tile01").ZonePixelCount);
        Assert.AreEqual("", map.TileAt(31, 15));
    }

    [TestMethod]
    public void DimTilesRaiseTheBrightnessForTheMappingOnlyThenRigYmlsIsSetBack()
    {
        // Each tile's grey level grows with the brightness, as the camera sees an LED: 10 + gain x brightness. At rig.yml's 10,
        // tile01 peaks at 40, under 10 + 40; at 16, tile02 at 42; at 32 every tile shows (106, 74, 90).
        var gain = new Dictionary<string, double> { { "tile01", 3 }, { "tile02", 2 }, { "tile03", 2.5 } };
        var lights = new List<TileLight>();
        var map = MapLit(new TileMapping(new[] { "tile01", "tile02", "tile03" }, 10, 2), (f, s, light) =>
        {
            var at = Places[light.Tile];
            Frame.Fill(f, s, at[0], at[1], at[2], at[3], (byte)Math.Min(255, 10 + gain[light.Tile] * light.Brightness));
        }, lights);
        var lit = lights.Where(l => !l.IsOff).Select(l => l.ToString()).ToList();
        CollectionAssert.AreEqual(new[] { "tile01 (255, 255, 255) at brightness 10", "tile01 (255, 255, 255) at brightness 16", "tile02 (255, 255, 255) at brightness 16",
            "tile01 (255, 255, 255) at brightness 32", "tile02 (255, 255, 255) at brightness 32", "tile03 (255, 255, 255) at brightness 32" }, lit);
        Assert.AreEqual("off at brightness 10", lights.Last().ToString(), "rig.yml's brightness set back, the last command before Ready");
        Assert.AreEqual(32, map.Levels.MappingBrightness);
        Assert.AreEqual(10, map.Levels.RigBrightness);
        Assert.AreEqual(10, map.Levels.DarkLevel);
        Assert.AreEqual(74, map.Levels.DimmestPeak);
        Assert.AreEqual(42, map.Levels.Threshold, "halfway between 10 and 74");
        Assert.AreEqual(49, map.Region("tile03").PixelCount);
        var json = Newtonsoft.Json.Linq.JObject.Parse(map.Json());
        Assert.AreEqual(32, (int)json["mappingBrightness"]);
        Assert.AreEqual(10, (int)json["rigBrightness"]);
        Assert.AreEqual(42, (int)json["mappingThreshold"]);
        Assert.AreEqual(74, (int)json["tiles"][1]["peakGrey"]);
        // The arena's frames: the mapping's at its brightness, the last at rig.yml's, a trial's at the brightness in force.
        var arena = new CoenRigs.Rigs.LedArena
        {
            LedCount = 3,
            Tiles = gain.Keys.Select((t, i) => new { t, i }).ToDictionary(p => p.t, p => new CoenRigs.Rigs.LedTile { FirstLed = p.i, LedCount = 1 }),
        };
        Assert.AreEqual(32, ArenaFrame.Frame(lights[lights.Count - 3], arena).Brightness);
        Assert.AreEqual(10, ArenaFrame.Frame(lights.Last(), arena).Brightness);
        Assert.AreEqual(0, ArenaFrame.Frame(new TileLight("tile02", 255, 255, 255), arena).Brightness, "a trial's light keeps rig.yml's");
        // Bright enough at rig.yml's brightness: never changed.
        lights.Clear();
        map = MapLit(new TileMapping(new[] { "tile01", "tile02", "tile03" }, 64, 1), (f, s, light) =>
        {
            var at = Places[light.Tile];
            Frame.Fill(f, s, at[0], at[1], at[2], at[3], (byte)Math.Min(255, 10 + gain[light.Tile] * light.Brightness));
        }, lights);
        Assert.IsTrue(lights.All(l => l.Brightness == 0 || l.Brightness == 64));
        Assert.AreEqual(64, map.Levels.MappingBrightness);
    }

    [TestMethod]
    public void NoTileSeenAtFullBrightnessStopsTheMapping()
    {
        var lights = new List<TileLight>();
        var e = Assert.ThrowsException<InvalidOperationException>(() => MapLit(new TileMapping(new[] { "tile01", "tile02" }, 10, 1), (f, s, light) => { }, lights));
        StringAssert.Contains(e.Message, "TileMapper: the overhead camera sees no LED even at full brightness (255)");
        StringAssert.Contains(e.Message, "tile01 peaked at 0, tile02 peaked at 0. Check the camera's infrared filter, its lens cap and exposure, and that the LEDs light.");
        CollectionAssert.AreEqual(new[] { 10, 16, 32, 64, 128, 255, 255 }, lights.Where(l => !l.IsOff).Select(l => l.Brightness).ToArray(),
            "rig.yml's, then each rung above it, every tile at the last");
        Assert.ThrowsException<ArgumentException>(() => new TileMapping(new[] { "tile01" }, 0, 1), "rig.yml's brightness is 1 to 255");
    }

    [TestMethod]
    public void TheMapperRefusesUnsetSettingsAndMapsTheRigsTiles()
    {
        var none = Observable.Empty<Timestamped<VideoDataFrame>>();
        var e = Assert.ThrowsException<InvalidOperationException>(() => new TileMapper { Tiles = "tile01", SettleFrames = 2 }.Process(none, Observable.Never<string>()).ToList().Wait());
        StringAssert.Contains(e.Message, "Brightness is unset: map it from rig.yml's ledArena brightness");
        e = Assert.ThrowsException<InvalidOperationException>(() => new TileMapper { Tiles = "tile01", Brightness = 100 }.Process(none, Observable.Never<string>()).ToList().Wait());
        StringAssert.Contains(e.Message, "SettleFrames is unset");
        e = Assert.ThrowsException<InvalidOperationException>(() => new TileMapper { Tiles = " , ", Brightness = 100, SettleFrames = 2 }.Process(none, Observable.Never<string>()).ToList().Wait());
        StringAssert.Contains(e.Message, "Tiles is unset: map it from rig.yml's ledArena tiles");
        e = Assert.ThrowsException<InvalidOperationException>(() => new TileMapper { Tiles = "tile01", Brightness = 100, SettleFrames = 2 }.Process(none, Observable.Never<string>()).ToList().Wait());
        StringAssert.Contains(e.Message, "TileCentres is unset");
        Assert.AreEqual(0, new TileMapper { Tiles = "tile01", Brightness = 100, SettleFrames = 2, TileCentres = "tile01:0:0" }.Process(none, Observable.Never<string>()).ToList().Wait().Count);
        // Whatever rig.yml names its tiles, in its order: 30 of them here, none of the old tile01 to tile25 pattern, each 2 pixels
        // square (a spot under MinSpotPixels, 3, is noise).
        var names = Enumerable.Range(0, 30).Select(i => "floor-" + (char)('a' + i % 26) + i).ToArray();
        var commands = new List<string>();
        var pixels = names.Select((t, i) => new { t, i }).ToDictionary(x => x.t, x => new[] { x.i % 15 * 2, x.i / 15 * 2, 2, 2 });
        var centres = new ArenaLayout(string.Join(",", names), "left", pixels.ToDictionary(p => p.Key, p => new double[] { p.Value[0], p.Value[1] })).CentreList;
        var map = Run(new TileMapper { Tiles = string.Join(", ", names), Brightness = 100, SettleFrames = 1, TileCentres = centres }.Create(), pixels, commands).Last().Map;
        Assert.AreEqual(0, map.Coordinates.RmsErrorCm, 1e-9, "fitted to the centres TileCentres gives");
        CollectionAssert.AreEqual(names, map.Tiles.ToArray());
        Assert.IsTrue(commands.Contains(names[29] + " (255, 255, 255) at brightness 100") && commands.Contains(names[0] + " (255, 255, 255) at brightness 100"));
        Assert.ThrowsException<ArgumentException>(() => new TileMapping(new[] { "tile01", "tile01" }, 100, 1));
        Assert.ThrowsException<ArgumentException>(() => new TileMapping(new[] { "tile01", "" }, 100, 1));
    }

    [TestMethod]
    public void ACommandTheArenaNeverSaysItShowedStopsTheMappingAfterShownSeconds()
    {
        // No confirmation at all: LedArena-Main.Data not given to TileMapper.
        var mapping = new TileMapping(new[] { "tile01", "tile02", "tile03" }, 100, 2);
        var commands = new List<string>();
        var e = Assert.ThrowsException<InvalidOperationException>(() => Run(mapping, Places, commands, new FakeArena { Lag = -1 }));
        StringAssert.Contains(e.Message, "TileMapper: the LED arena did not say it showed the first frame, sent at camera time 0.000 s, within 3 s (at 3.007 s)");
        StringAssert.Contains(e.Message, "Check that the workflow gives TileMapper LedArena-Main.Data");
        CollectionAssert.AreEqual(new[] { "off" }, commands, "nothing more is sent while the first command waits");
        Assert.IsTrue(mapping.Awaiting);
        // A confirmation of another frame, heard while waiting, is named.
        mapping = new TileMapping(new[] { "tile01" }, 100, 2);
        int stride;
        var frame = Frame.Make(30, 10, 10, out stride);
        mapping.Shown(2);   // heard before the first command, so it must name frame 3
        mapping.Step(frame, 30, 10, stride, 0);
        Assert.AreEqual(3, mapping.ExpectedFrame);
        mapping.Shown(7);
        Assert.IsTrue(mapping.Awaiting, "frame 7 is not frame 3");
        e = Assert.ThrowsException<InvalidOperationException>(() => mapping.Step(frame, 30, 10, stride, 3.5));
        StringAssert.Contains(e.Message, "did not say it showed frame 3");
        StringAssert.Contains(e.Message, "it said it showed frame 7 instead");
        // With nothing heard before it, the first command takes whatever frame comes first.
        mapping = new TileMapping(new[] { "tile01" }, 100, 2);
        mapping.Step(frame, 30, 10, stride, 0);
        Assert.AreEqual(-1, mapping.ExpectedFrame);
        mapping.Shown(41);
        Assert.IsFalse(mapping.Awaiting, "the first line heard confirms the first command");
        // The frame after the last confirmed, wrapping at 16 bits as the arena echoes it.
        mapping = new TileMapping(new[] { "tile01" }, 100, 1);
        mapping.Shown(65535);
        mapping.Step(frame, 30, 10, stride, 0);
        Assert.AreEqual(0, mapping.ExpectedFrame);
    }

    [TestMethod]
    public void TheMapperTakesTheArenasLinesBeforeEachFrameAndOnlyBitmaskShownOnes()
    {
        Assert.AreEqual(12, TileMapper.ShownFrame("ARDUINO :: MSG - Bitmask shown, frame 12"));
        foreach (var other in new[] { "ARDUINO :: MSG - Brightness 100", "ARDUINO :: MSG - Bitmask shown, frame ", "ARDUINO :: MSG - Bitmask shown, frame 1x",
            "ARDUINO :: MSG - Bitmask shown, frame 70000", "ARDUINO :: ERR - Bad checksum on a 0xFE packet, nothing shown", "LedArena ready", null })
            Assert.AreEqual(-1, TileMapper.ShownFrame(other), other ?? "null");
        // Through Process: each confirmation comes as a line between camera frames, 3 frames after its send, among other lines.
        const int lag = 3, settle = 2;
        var frames = new Subject<Tuple<OpenCV.Net.IplImage, double>>();
        var lines = new Subject<string>();
        var steps = new List<TileMapStep>();
        var due = new List<Tuple<int, int, TileLight>>();
        int now = 0, sent = 0;
        var displayed = TileLight.Off;
        Exception failed = null;
        var mapper = new TileMapper { Tiles = "tile01,tile02,tile03", Brightness = 100, SettleFrames = settle, TileCentres = "tile01:4.5:4.5,tile02:14.5:4.5,tile03:24:5" };
        mapper.Process(frames, lines).Subscribe(step =>
        {
            steps.Add(step);
            if (step.Light != null) due.Add(Tuple.Create(now + lag + 1, ++sent, step.Light));   // lag frames go by unshown
        }, error => failed = error);
        for (; now < 500 && failed == null && (steps.Count == 0 || steps.Last().Map == null); now++)
        {
            foreach (var line in due.Where(d => d.Item1 == now).ToList())
            {
                displayed = line.Item3;
                lines.OnNext("ARDUINO :: MSG - Brightness 100");
                lines.OnNext("ARDUINO :: MSG - Bitmask shown, frame " + line.Item2);
                lines.OnNext("ARDUINO :: MSG - Bitmask (immediate)");
            }
            int stride;
            var pixels = Frame.Make(30, 10, 10, out stride);
            if (!displayed.IsOff) Frame.Fill(pixels, stride, Places[displayed.Tile][0], Places[displayed.Tile][1], Places[displayed.Tile][2], Places[displayed.Tile][3], 250);
            var image = new OpenCV.Net.IplImage(new OpenCV.Net.Size(30, 10), OpenCV.Net.IplDepth.U8, 1);
            for (int y = 0; y < 10; y++) System.Runtime.InteropServices.Marshal.Copy(pixels, y * stride, image.ImageData + y * image.WidthStep, 30);
            frames.OnNext(Tuple.Create(image, now / 150.0));
        }
        Assert.IsNull(failed, failed == null ? "" : failed.Message);
        Assert.IsNotNull(steps.Last().Map);
        Assert.AreEqual(1 + 7 * (lag + settle), steps.Count, "each line handed before the frame it came before: settleFrames from that frame");
    }

    [TestMethod]
    public void TheArenasNamesAndFramesComeFromItsRigEntry()
    {
        var arena = new CoenRigs.Rigs.LedArena
        {
            LedCount = 6,
            Tiles = new Dictionary<string, CoenRigs.Rigs.LedTile>
            {
                { "north", new CoenRigs.Rigs.LedTile { FirstLed = 0, LedCount = 2, XCm = 10, YCm = 30 } },
                { "south", new CoenRigs.Rigs.LedTile { FirstLed = 2, LedCount = 4, XCm = 10, YCm = 5 } },
            },
            SpoutTiles = new Dictionary<string, string> { { "left", "north" }, { "right", "south" } },
        };
        var layout = new ArenaNames().Process(Observable.Return(new CoenRigs.Core.NamedDevice<CoenRigs.Rigs.LedArena>("LedArena-Main", arena))).Wait();
        Assert.AreEqual("north,south", layout.TileList);
        Assert.AreEqual("left,right", layout.SpoutValveList);
        CollectionAssert.AreEqual(new[] { 10.0, 5.0 }, layout.CentresCm["south"], "each tile's centre, rig.yml's xCm and yCm");
        var frame = ArenaFrame.Frame(new TileLight("south", 10, 20, 30), arena);
        CollectionAssert.AreEqual(new[] { false, false, true, true, true, true }, frame.On.ToArray());
        Assert.AreEqual(20, frame.Green);
        Assert.IsFalse(ArenaFrame.Frame(TileLight.Off, arena).On.Any(on => on), "off: every LED off");
        Assert.ThrowsException<ArgumentException>(() => ArenaFrame.Frame(new TileLight("east", 1, 1, 1), arena));
        arena.SpoutTiles = null;
        StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => ArenaNames.Layout(arena)).Message, "spoutTiles");
    }
}

[TestClass]
public class StartZoneTests
{
    // tile01 at x 0 to 9, tile02 at x 10 to 19, rows 0 to 9.
    internal static TileMap Map()
    {
        var labels = new LitLabels(20, 10);
        for (int tile = 0; tile < 2; tile++)
        {
            int stride;
            var frame = Frame.Make(20, 10, 0, out stride);
            Frame.Fill(frame, stride, tile * 10, 0, 10, 10, 255);
            labels.Add(LitRegion.Above(frame, 20, 10, stride, 128), tile + 1);
        }
        return new TileMap(new[] { "tile01", "tile02" }, labels);
    }

    static PositionSample At(double t, double x, bool found = true)
    {
        return new PositionSample(t, (long)(t * 100), found ? x : double.NaN, found ? 5 : double.NaN, found ? 50 : 0, found);
    }

    [TestMethod]
    public void TheGateOpensAfterTheDwellAndClosesOnLeavingOrLosingTheMouse()
    {
        var gate = new StartZoneGate();
        var map = Map();
        var zone = new StartZoneSpec("tile02", 0.2);
        Assert.IsFalse(gate.Update(At(0.0, 5), map, zone), "outside");
        Assert.IsFalse(gate.Update(At(0.1, 15), map, zone), "inside from 0.1");
        Assert.IsFalse(gate.Update(At(0.2, 15), map, zone));
        Assert.IsTrue(gate.Update(At(0.3, 15), map, zone), "0.2 s inside");
        Assert.IsTrue(gate.Update(At(0.4, 16), map, zone));
        Assert.IsFalse(gate.Update(At(0.5, 15, false), map, zone), "lost");
        Assert.IsFalse(gate.Update(At(0.6, 15), map, zone), "the dwell starts again");
        Assert.IsTrue(gate.Update(At(0.8, 15), map, zone));
        Assert.IsFalse(gate.Update(At(0.9, 15), map, new StartZoneSpec("tile02", 0.5)), "a new trial's start zone starts the dwell again");
        Assert.IsTrue(gate.Update(At(1.4, 15), map, new StartZoneSpec("tile02", 0.5)));
        Assert.IsFalse(gate.Update(At(1.5, 15), null, zone), "no map");
        Assert.IsFalse(gate.Update(At(1.6, 15), map, null), "no trial yet");
        Assert.IsTrue(new StartZoneGate().Update(At(2.0, 3), map, new StartZoneSpec("tile01", 0)), "dwell 0 opens on the first frame inside");
    }

    [TestMethod]
    public void TheOperatorLogsEveryFrameAndTheGateFollowsEachRow()
    {
        var positions = new Subject<PositionSample>();
        var map = new BehaviorSubject<TileMap>(Map());
        var rules = Fixture.Rules(Fixture.Text(@"tile: \[tile17\]", "tile: [tile02]"));
        rules.Draw(null);
        var rows = new List<Timestamped<PositionRow>>();
        var gate = new List<bool>();
        var ruled = new BehaviorSubject<TrialRules>(rules);
        var published = new StartZone().Process(positions, map, ruled).Publish();
        published.Subscribe(rows.Add);
        new StartGate().Process(published, ruled).Subscribe(gate.Add);
        published.Connect();
        foreach (var sample in new[] { At(0, 5), At(0.1, 15), At(0.2, 15), At(0.3, 15), At(0.4, 15), At(0.5, 5) }) positions.OnNext(sample);
        Assert.AreEqual(6, rows.Count);
        CollectionAssert.AreEqual(new[] { false, false, false, true, true, false }, rows.Select(r => r.Value.inStartZone).ToArray());
        Assert.AreEqual(0.3, rows[3].Seconds);
        Assert.AreEqual(30L, rows[3].Value.frameId);
        Assert.AreEqual(15.0, rows[3].Value.xPixels);
        CollectionAssert.AreEqual(new[] { false, false, false, false, true, true, false }, gate.ToArray(), "false at once, then after each row");
    }

    [TestMethod]
    public void WithNoStartZoneTheGateIsOpenWhereverTheMouseIsAndItIsInNoStartZone()
    {
        // A condition with startZone.tile null: its trials start wherever the mouse is, found or not, and no frame is inStartZone.
        var rules = Fixture.Rules(Fixture.Text(@"set: \{ target: left, ", "set: { target: left, startZone.tile: [null], ", @"tile: \[tile17\]", "tile: [tile02]"));
        Trial trial;
        do trial = rules.Draw(null); while (trial.target != TargetWords.Left);
        Assert.IsTrue(rules.CurrentStartZone.IsOff);
        Assert.IsFalse(new StartZoneGate().Update(At(0.0, 15), Map(), rules.CurrentStartZone), "in no start zone");
        var positions = new Subject<PositionSample>();
        var ruled = new BehaviorSubject<TrialRules>(rules);
        var rows = new List<Timestamped<PositionRow>>();
        var gate = new List<bool>();
        var published = new StartZone().Process(positions, new BehaviorSubject<TileMap>(Map()), ruled).Publish();
        published.Subscribe(rows.Add);
        new StartGate().Process(published, ruled).Subscribe(gate.Add);
        published.Connect();
        foreach (var sample in new[] { At(0, 5), At(0.1, 15, false), At(0.2, 15) }) positions.OnNext(sample);
        Assert.IsTrue(rows.All(r => !r.Value.inStartZone));
        CollectionAssert.AreEqual(new[] { false, true, true, true }, gate.ToArray(), "open from the first frame");
        // Each draw with no start zone opens it at the draw; the next with the task's start tile closes it at its draw, and
        // it stays closed until the mouse has dwelt there.
        var before = gate.Count;
        do trial = rules.Draw(null); while (trial.target != TargetWords.Right);
        Assert.IsTrue(gate.Skip(before).Take(gate.Count - before - 1).All(open => open), "open at each draw with no start zone");
        Assert.IsFalse(gate.Last(), "closed at the draw of a start zone");
        positions.OnNext(At(0.3, 15));
        Assert.IsFalse(gate.Last(), "inside, but not yet for the dwell");
        positions.OnNext(At(0.5, 15));
        Assert.IsTrue(gate.Last(), "0.2 s inside");
    }

    // The start as the workflow wires it: the camera's samples through StartZone and StartGate into the trial loop on the rules,
    // a 1 ms Harp tick at a time, a camera frame every FrameMs with the mouse at MouseX (tile01 below x 10, tile02 from 10; NaN
    // not found), each frame before the tick of its ms. Rows and Events carry what the workflow's PositionRows and TrialEvents do.
    internal sealed class GatedLoop
    {
        public const int FrameMs = 30;
        public readonly List<TrialEvent<Trial, TileLight, TrialOutcome>> Events = new List<TrialEvent<Trial, TileLight, TrialOutcome>>();
        public readonly Subject<bool> Left = new Subject<bool>();
        public readonly Subject<bool> Right = new Subject<bool>();
        public readonly IConnectableObservable<Timestamped<PositionRow>> Rows;
        public readonly IConnectableObservable<TrialEvent<Trial, TileLight, TrialOutcome>> Trials;
        public double MouseX = 15;
        readonly Subject<double> clock = new Subject<double>();
        readonly Subject<PositionSample> positions = new Subject<PositionSample>();
        int next;

        public GatedLoop(TrialRules rules)
        {
            var ruled = new BehaviorSubject<TrialRules>(rules);
            Rows = new StartZone().Process(positions, new BehaviorSubject<TileMap>(Map()), ruled).Publish();
            Trials = new RunTrials().Process(ruled, clock, Left, Right, new StartGate().Process(Rows, ruled), positions, () => false).Publish();
            Trials.Subscribe(Events.Add, e => { throw e; });
        }

        public void Connect()
        {
            Rows.Connect();
            Trials.Connect();
        }

        /// <summary>The Harp time of the last tick given.</summary>
        public double Now { get { return (next - 1) / 1000.0; } }

        /// <summary>The next ms: its frame if one is due, then its tick.</summary>
        public void Step()
        {
            if (next % FrameMs == 0) positions.OnNext(At(next / 1000.0, MouseX, !double.IsNaN(MouseX)));
            clock.OnNext(next++ / 1000.0);
        }

        public void To(double seconds)
        {
            while (next <= (int)Math.Round(seconds * 1000)) Step();
        }

        public List<TrialEvent<Trial, TileLight, TrialOutcome>> Of(TrialEventKind kind)
        {
            return Events.Where(e => e.Kind == kind).ToList();
        }
    }

    // Left trials start in tile02, right ones in tile01, each after 0.2 s there; the interval 5 ms, under one camera frame; no
    // lick quiet wait.
    static readonly string[] TwoZones =
    {
        @"set: \{ target: left, ", "set: { target: left, startZone.tile: [tile02], ",
        @"set: \{ target: right, ", "set: { target: right, startZone.tile: [tile01], ",
        @"itiMinSeconds: \[3.0\]", "itiMinSeconds: [0.005]", @"itiMaxSeconds: \[3.5\]", "itiMaxSeconds: [0.005]",
        @"lickQuietSeconds: \[1.0\]", "lickQuietSeconds: [0.0]",
    };

    static double ZoneX(Trial trial)
    {
        return trial.startZoneTile == "tile01" ? 5 : 15;
    }

    [TestMethod]
    public void ANewStartZoneHoldsItsTrialUntilTheMouseHasDwelt()
    {
        // Each trial answered at its target just after a camera frame, so the next trial, 5 ms later, comes before the next frame.
        // A trial whose start zone differs from the last one's must wait for the mouse to dwell in its own, not start on the gate
        // the last zone left open (audit 2026-12-17, task finding 10).
        var loop = new GatedLoop(Fixture.Rules(Fixture.Text(TwoZones)));
        loop.Connect();
        loop.Step();
        Trial changed = null;
        while (changed == null && loop.Now < 60)
        {
            var draws = loop.Of(TrialEventKind.Iti);
            var current = draws.Last().Trial;
            if (draws.Count > 1 && draws[draws.Count - 2].Trial.startZoneTile != current.startZoneTile)
            {
                changed = current;
                break;
            }
            loop.MouseX = ZoneX(current);
            var start = loop.Of(TrialEventKind.Start).LastOrDefault();
            if (start != null && start.Trial == current && loop.Now >= start.Seconds + 0.5 && (int)Math.Round(loop.Now * 1000) % GatedLoop.FrameMs == 1)
            {
                var spout = current.target == TargetWords.Left ? loop.Left : loop.Right;
                spout.OnNext(true);
                spout.OnNext(false);
                continue;
            }
            loop.Step();
        }
        Assert.IsNotNull(changed, "a trial with the other start zone was drawn");
        var drawnAt = loop.Now;
        loop.To(drawnAt + 1);
        Assert.IsFalse(loop.Of(TrialEventKind.Start).Any(e => e.Trial == changed), "no start with the mouse still in the last trial's zone");
        loop.MouseX = ZoneX(changed);
        var firstInside = Math.Ceiling((Math.Round(loop.Now * 1000) + 1) / GatedLoop.FrameMs) * GatedLoop.FrameMs / 1000.0;
        loop.To(drawnAt + 2);
        var started = loop.Of(TrialEventKind.Start).Single(e => e.Trial == changed);
        Assert.IsTrue(started.Seconds >= firstInside + changed.startZoneDwellSeconds - 1e-9, "started at " + started.Seconds + ", in its zone from " + firstInside);
    }

    [TestMethod]
    public void EveryTrialOfAStageWithNoStartZoneStartsWithoutWaiting()
    {
        // Every trial at the end of its interval, the first and each after it, with the mouse nowhere to be found.
        var loop = new GatedLoop(Fixture.Rules(Fixture.Text(@"tile: \[tile17\]", "tile: [null]", @"itiMinSeconds: \[3.0\]", "itiMinSeconds: [0.005]",
            @"itiMaxSeconds: \[3.5\]", "itiMaxSeconds: [0.005]", @"lickQuietSeconds: \[1.0\]", "lickQuietSeconds: [0.0]")));
        loop.MouseX = double.NaN;
        loop.Connect();
        while (loop.Of(TrialEventKind.Outcome).Count < 4 && loop.Now < 30)
        {
            var start = loop.Of(TrialEventKind.Start).LastOrDefault();
            if (start != null && loop.Of(TrialEventKind.Outcome).All(o => o.Trial != start.Trial) && loop.Now >= start.Seconds + 0.5)
            {
                var spout = start.Trial.target == TargetWords.Left ? loop.Left : loop.Right;
                spout.OnNext(true);
                spout.OnNext(false);
            }
            loop.Step();
        }
        var rows = loop.Of(TrialEventKind.Outcome).Select(o => o.Outcome.Row.Value).ToList();
        Assert.AreEqual(4, rows.Count);
        foreach (var row in rows) Assert.AreEqual(0, row.quietWaitSeconds, 1e-9, "trial " + row.trialNumber + " waited");
    }
}

[TestClass]
public class LivePositionTests
{
    // The mapper's three tiles (TileMapperTests.Places), centroids (4.5, 4.5), (14.5, 4.5), (24, 5).
    static TileMap Mapped()
    {
        var labels = new LitLabels(30, 10);
        var places = new[] { new[] { 1, 1, 8, 8 }, new[] { 11, 1, 8, 8 }, new[] { 21, 2, 7, 7 } };
        for (int i = 0; i < places.Length; i++)
        {
            int stride;
            var frame = Frame.Make(30, 10, 10, out stride);
            Frame.Fill(frame, stride, places[i][0], places[i][1], places[i][2], places[i][3], 250);
            labels.Add(LitRegion.Above(frame, 30, 10, stride, 100), i + 1);
        }
        return new TileMap(new[] { "tile01", "tile02", "tile03" }, labels);
    }

    // An upright camera 2 px to the cm, the image's top left at 3 cm, 4 cm: xCm grows to the right and yCm down the image.
    static double[] Cm(double x, double y)
    {
        return new[] { 3 + x / 2, 4 + y / 2 };
    }

    // rig.yml's centres seen by a camera 2 px to the cm, turned deg counterclockwise on screen (the image's y down), the floor
    // flipped left to right first when flipped: pixel offset = R F (cm offset), R = [[c, s], [-s, c]], so cm offset = F R^-1 (pixel offset).
    static Dictionary<string, double[]> Seen(TileMap map, double deg, bool flipped)
    {
        double c = Math.Cos(deg * Math.PI / 180), s = Math.Sin(deg * Math.PI / 180);
        return map.Tiles.ToDictionary(t => t, t =>
        {
            double dx = (map.Region(t).CentroidX - 15) / 2, dy = (map.Region(t).CentroidY - 5) / 2;
            double u = c * dx - s * dy, v = s * dx + c * dy;
            return new[] { 25 + (flipped ? -u : u), 25 + v };
        });
    }

    static Dictionary<string, double[]> Centres(TileMap map)
    {
        return map.Tiles.ToDictionary(t => t, t => Cm(map.Region(t).CentroidX, map.Region(t).CentroidY));
    }

    [TestMethod]
    public void TheFitTurnsTheCamerasPixelsIntoArenaCm()
    {
        var map = Mapped();
        var fit = ArenaCoordinates.Fit(map, Centres(map));
        Assert.AreEqual(3, fit.TileCount);
        Assert.AreEqual(0, fit.RmsErrorCm, 1e-9, "an affine camera is fitted exactly");
        double x, y;
        fit.ToCm(17, 9, out x, out y);
        Assert.AreEqual(Cm(17, 9)[0], x, 1e-9);
        Assert.AreEqual(Cm(17, 9)[1], y, 1e-9, "yCm down the image");
        Assert.AreEqual(0, fit.RotationDeg, 1e-9, "upright: the image's right is the floor's +x");
        Assert.IsFalse(fit.Mirrored, "upright: not mirrored, as app-rig-control's led_map.py reads it");
        // Each camera against app-rig-control's led_map.py, worked by hand: floor_x = J^-1 (1, 0), the floor's +x in pixels,
        // rotationDeg = atan2(-floor_x.y, floor_x.x), mirrored = det J < 0. Turned 30, J = R^-1 / 2, floor_x = 2 (cos 30, -sin 30):
        // atan2(sin 30, cos 30) = 30, det 1/4. Flipped then turned 30, J = F R^-1 / 2, floor_x = 2 (-cos 30, sin 30):
        // atan2(-sin 30, -cos 30) = -150, det -1/4.
        foreach (var camera in new[] { new { Deg = 0.0, Flipped = false, Rotation = 0.0, Mirrored = false }, new { Deg = 30.0, Flipped = false, Rotation = 30.0, Mirrored = false },
            new { Deg = 90.0, Flipped = false, Rotation = 90.0, Mirrored = false }, new { Deg = -90.0, Flipped = false, Rotation = -90.0, Mirrored = false },
            new { Deg = 180.0, Flipped = false, Rotation = 180.0, Mirrored = false }, new { Deg = 0.0, Flipped = true, Rotation = 180.0, Mirrored = true },
            new { Deg = 30.0, Flipped = true, Rotation = -150.0, Mirrored = true } })
        {
            var seen = ArenaCoordinates.Fit(map, Seen(map, camera.Deg, camera.Flipped));
            var what = (camera.Flipped ? "flipped, " : "") + "turned " + camera.Deg;
            Assert.AreEqual(0, seen.RmsErrorCm, 1e-9, what);
            Assert.AreEqual(0, Math.IEEERemainder(seen.RotationDeg - camera.Rotation, 360), 1e-6, what + ": " + seen.RotationDeg);
            Assert.AreEqual(camera.Mirrored, seen.Mirrored, what);
        }
        // An image flipped top to bottom (yCm up the image, tile01 bottom left) is mirrored, with no turn.
        var flipped = ArenaCoordinates.Fit(map, map.Tiles.ToDictionary(t => t, t => new[] { 3 + map.Region(t).CentroidX / 2, 40 - map.Region(t).CentroidY / 2 }));
        Assert.AreEqual(0, flipped.RmsErrorCm, 1e-9);
        Assert.IsTrue(flipped.Mirrored);
        Assert.AreEqual(0, flipped.RotationDeg, 1e-9);
        // An arena wired end to end reversed (each tile where the tile opposite it through the arena's centre is, a half turn
        // on a 5 x 5 arena) fits with no error as a camera turned round.
        var reversed = ArenaCoordinates.Fit(map, map.Tiles.ToDictionary(t => t, t => new[] { 50 - Cm(map.Region(t).CentroidX, map.Region(t).CentroidY)[0], 50 - Cm(map.Region(t).CentroidX, map.Region(t).CentroidY)[1] }));
        Assert.AreEqual(0, reversed.RmsErrorCm, 1e-9);
        Assert.AreEqual(180, Math.Abs(reversed.RotationDeg), 1e-6, "a half turn, as a camera turned round reads");
        Assert.IsFalse(reversed.Mirrored, "a reversed arena is no mirror");
        fit.ToCm(double.NaN, 9, out x, out y);
        Assert.IsTrue(double.IsNaN(x) && double.IsNaN(y));
        // Too few tiles with a centre, or all in one line, are refused.
        var off = Centres(map);
        off.Remove("tile03");
        StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => ArenaCoordinates.Fit(map, off)).Message, "2 mapped tile(s) have a centre");
        var line = new LitLabels(30, 10);
        for (int i = 0; i < 3; i++)
        {
            int stride;
            var frame = Frame.Make(30, 10, 10, out stride);
            Frame.Fill(frame, stride, 1 + 10 * i, 4, 8, 1, 250);
            line.Add(LitRegion.Above(frame, 30, 10, stride, 100), i + 1);
        }
        var flat = new TileMap(new[] { "a", "b", "c" }, line);
        StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => ArenaCoordinates.Fit(flat, Centres(flat))).Message, "in one line");
    }

    [DataTestMethod]
    [DataRow(0.0, false, null)]
    [DataRow(9.0, false, null)]
    [DataRow(-9.0, false, null)]
    [DataRow(15.0, false, "the tile map is rotated 15 degrees")]
    [DataRow(-90.0, false, "the tile map is rotated -90 degrees")]
    [DataRow(180.0, false, "the tile map is reversed")]
    [DataRow(0.0, true, "the tile map is mirrored left-right")]
    [DataRow(30.0, true, "the tile map is mirrored and rotated -150 degrees")]
    public void OnlyALayoutWithinTheAllowedTurnOfTheCameraAndUnmirroredPasses(double deg, bool flipped, string problem)
    {
        var map = Mapped();
        var fit = ArenaCoordinates.Fit(map, Seen(map, deg, flipped));
        if (problem == null) Assert.IsNull(fit.Problem());
        else StringAssert.StartsWith(fit.Problem(), problem);
    }

    [DataTestMethod]
    [DataRow(null, 0.0)]
    [DataRow(null, 7.0)]
    [DataRow("tile06", 0.0)]
    [DataRow("tile06", 7.0)]
    public void ARowShiftedOneTileIsNamedNotTheRowsAcrossTheFloorEvenWithATileDark(string dark, double deg)
    {
        // A 5 x 5 arena of 10 cm tiles, 4 pixels to the cm, the camera turned deg: row 1 (tile01 to tile05) lit one tile to the
        // right of where rig.yml puts it, tile06 (at the start of row 2) dark when named. One map stretched across the floor
        // places the shifted row and its neighbours within the whole limit, more tiles than the true map does with a tile
        // dark; the consensus counts within ConsensusShare of the limit so the true map wins (coen-qc-preflight-rig's led_arena
        // places, 18 Dec 2026: named row 2, tile07 to tile10, instead of row 1).
        double c = Math.Cos(deg * Math.PI / 180), s = Math.Sin(deg * Math.PI / 180);
        var names = Enumerable.Range(1, 25).Select(n => string.Format("tile{0:00}", n)).Where(n => n != dark).ToArray();
        var labels = new LitLabels(300, 300);
        var centres = new Dictionary<string, double[]>();
        for (int k = 0; k < names.Length; k++)
        {
            int i = int.Parse(names[k].Substring(4)) - 1;
            double xCm = 5 + 10.0 * (i % 5), yCm = 5 + 10.0 * (i / 5), seenXCm = xCm + (i < 5 ? 10 : 0);
            double dx = 4 * (seenXCm - 25), dy = 4 * (yCm - 25);
            int x = (int)Math.Round(150 + c * dx + s * dy), y = (int)Math.Round(150 - s * dx + c * dy), stride;
            var frame = Frame.Make(300, 300, 10, out stride);
            Frame.Fill(frame, stride, x - 4, y - 4, 9, 9, 250);
            labels.Add(LitRegion.Above(frame, 300, 300, stride, 100), k + 1);
            centres.Add(names[k], new[] { xCm, yCm });
        }
        var fit = ArenaCoordinates.Fit(new TileMap(names, labels), centres);
        for (int i = 1; i <= 5; i++) Assert.AreEqual(10.0, fit.PlaceErrorsCm["tile0" + i], 0.5, "tile0" + i);
        foreach (var tile in names.Skip(5).Where(n => n != "tile06")) Assert.AreEqual(0.0, fit.PlaceErrorsCm[tile], 0.5, tile);
        var problem = fit.Problem();
        StringAssert.Contains(problem, "and 1 more from where the camera's fit puts them");
        foreach (var right in new[] { "tile07", "tile08", "tile09", "tile10" }) Assert.IsFalse(problem.Contains(right), right + " named: " + problem);
    }

    [TestMethod]
    public void PinkAcutesTransposedArenaIsRefusedAsTransposed()
    {
        // PINK-ACUTE's LED map calibration of 18 Dec 2026 (LedArena-Main-Map.json): each rig.yml tile, its xCm and yCm and its
        // centroid in the camera's 1440 x 1080 image, which the calibration read as mirrored, rotation -87.6.
        var tiles = new object[][]
        {
            new object[] { "tile01", 5, 5, 393, 214 }, new object[] { "tile02", 15, 5, 385, 359 }, new object[] { "tile03", 25, 5, 389, 509 }, new object[] { "tile04", 35, 5, 399, 665 }, new object[] { "tile05", 45, 5, 413, 807 },
            new object[] { "tile10", 45, 15, 556, 808 }, new object[] { "tile09", 35, 15, 544, 661 }, new object[] { "tile08", 25, 15, 534, 498 }, new object[] { "tile07", 15, 15, 531, 343 }, new object[] { "tile06", 5, 15, 530, 199 },
            new object[] { "tile11", 5, 25, 685, 186 }, new object[] { "tile12", 15, 25, 690, 333 }, new object[] { "tile13", 25, 25, 697, 496 }, new object[] { "tile14", 35, 25, 703, 658 }, new object[] { "tile15", 45, 25, 710, 809 },
            new object[] { "tile20", 45, 35, 871, 799 }, new object[] { "tile19", 35, 35, 865, 650 }, new object[] { "tile18", 25, 35, 860, 489 }, new object[] { "tile17", 15, 35, 848, 326 }, new object[] { "tile16", 5, 35, 842, 179 },
            new object[] { "tile21", 5, 45, 992, 182 }, new object[] { "tile22", 15, 45, 1007, 325 }, new object[] { "tile23", 25, 45, 1016, 485 }, new object[] { "tile24", 35, 45, 1021, 647 }, new object[] { "tile25", 45, 45, 1019, 791 },
        };
        // Each tile a 9 x 9 square at its centroid, a quarter the size (so 360 x 270).
        var labels = new LitLabels(360, 270);
        for (int i = 0; i < tiles.Length; i++)
        {
            int stride;
            var frame = Frame.Make(360, 270, 10, out stride);
            Frame.Fill(frame, stride, (int)tiles[i][3] / 4 - 4, (int)tiles[i][4] / 4 - 4, 9, 9, 250);
            labels.Add(LitRegion.Above(frame, 360, 270, stride, 100), i + 1);
        }
        var map = new TileMap(tiles.Select(t => (string)t[0]).ToArray(), labels);
        var fit = ArenaCoordinates.Fit(map, tiles.ToDictionary(t => (string)t[0], t => new[] { (double)(int)t[1], (double)(int)t[2] }));
        Assert.IsTrue(fit.Mirrored);
        Assert.AreEqual(-88, fit.RotationDeg, 3, "as the calibration read it");
        var problem = fit.Problem();
        StringAssert.StartsWith(problem, "the tile map is transposed (its rows are the camera's columns) against rig.yml's ledArena.main tiles: in the camera's image rig.yml's xCm runs down the image and yCm runs to the right");
        StringAssert.Contains(problem, "mirrored true), not to the right and down the image as the lab numbers the tiles");
        StringAssert.Contains(problem, "tile02 lies below tile01 in the image, not right of it;");
    }

    [TestMethod]
    public void WithFourTilesOffTheAffineTheErrorIsReported()
    {
        var labels = new LitLabels(30, 30);
        var places = new[] { new[] { 0, 0 }, new[] { 20, 0 }, new[] { 0, 20 }, new[] { 20, 20 } };
        for (int i = 0; i < 4; i++)
        {
            int stride;
            var frame = Frame.Make(30, 30, 10, out stride);
            Frame.Fill(frame, stride, places[i][0], places[i][1], 9, 9, 250);
            labels.Add(LitRegion.Above(frame, 30, 30, stride, 100), i + 1);
        }
        var map = new TileMap(new[] { "a", "b", "c", "d" }, labels);
        var centres = Centres(map);
        centres["d"] = new[] { centres["d"][0] + 2, centres["d"][1] };   // 2 cm off the plane the others make
        var fit = ArenaCoordinates.Fit(map, centres);
        Assert.AreEqual(0.5, fit.RmsErrorCm, 1e-9, "least squares spreads the 2 cm: 0.5 cm at each of the four");
    }

    [TestMethod]
    public void TheLivePositionComesAFewTimesASecondWithItsTileAndCm()
    {
        var rows = new Subject<Timestamped<PositionRow>>();
        var map = new Subject<TileMap>();
        var layout = new Subject<ArenaLayout>();
        var live = new List<LivePosition>();
        var trials = new Subject<TrialEvent<Trial, TileLight, TrialOutcome>>();
        new LivePositions().Process(rows, map, layout, trials).Subscribe(live.Add);
        Func<double, double, bool, bool, Timestamped<PositionRow>> row = (t, x, found, inZone) => Timestamped.Create(new PositionRow
        {
            xPixels = found ? x : double.NaN, yPixels = found ? 5 : double.NaN, found = found, inStartZone = inZone,
        }, t);
        rows.OnNext(row(0.0, 15, true, false));
        Assert.AreEqual("", live[0].mouseTile, "no map yet: no tile");
        Assert.IsTrue(double.IsNaN(live[0].mouseXCm));
        Assert.IsTrue(double.IsNaN(live[0].startWaitSeconds), "no trial: no start wait");
        var mapped = Mapped();
        map.OnNext(mapped);
        layout.OnNext(new ArenaLayout("tile01,tile02,tile03", "left,right", Centres(mapped)));
        // A 50 Hz camera for 1 s: four a second of Harp time, each the first row at or after its quarter.
        for (int frame = 1; frame <= 50; frame++) rows.OnNext(row(frame * 0.02, 15, true, frame > 25));
        Assert.AreEqual(4, live.Count, "0, then 0.26, 0.52 and 0.78 s");
        Assert.AreEqual("tile02", live[1].mouseTile);
        Assert.AreEqual(Cm(15, 5)[0], live[1].mouseXCm, 1e-9);
        Assert.AreEqual(Cm(15, 5)[1], live[1].mouseYCm, 1e-9);
        Assert.IsFalse(live[1].inStartZone);
        Assert.IsTrue(live[3].inStartZone);
        rows.OnNext(row(1.3, 10, true, false));
        Assert.AreEqual("", live[4].mouseTile, "on no tile: empty, its place still in cm");
        Assert.AreEqual(Cm(10, 5)[0], live[4].mouseXCm, 1e-9);
        rows.OnNext(row(1.6, 0, false, false));
        Assert.AreEqual("", live[5].mouseTile);
        Assert.IsTrue(double.IsNaN(live[5].mouseXCm) && double.IsNaN(live[5].mouseYCm), "not found: NaN");
        CollectionAssert.AreEqual(LivePosition.Metrics.Split(','), typeof(LivePosition).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).Select(f => f.Name).ToArray(), "every public field is a metric");
        Assert.ThrowsException<InvalidOperationException>(() => new LivePositions { IntervalSeconds = 0 }.Process(rows, map, layout, trials).Subscribe());
    }

    [TestMethod]
    public void TheStartWaitCountsFromTheIntervalsEndUntilTheTrialStarts()
    {
        // tile02 the start tile, dwell 0.2 s; the interval fixed at 1 s; a lick quiet wait of 0.5 s, held only where a test licks.
        // The mouse waits in tile01 to 2 s, then goes into tile02; right trials have no start zone.
        var rules = Fixture.Rules(Fixture.Text(@"tile: \[tile17\]", "tile: [tile02]", @"itiMinSeconds: \[3.0\]", "itiMinSeconds: [1.0]",
            @"itiMaxSeconds: \[3.5\]", "itiMaxSeconds: [1.0]", @"lickQuietSeconds: \[1.0\]", "lickQuietSeconds: [0.5]",
            @"set: \{ target: right, ", "set: { target: right, startZone.tile: [null], "));
        var loop = new StartZoneTests.GatedLoop(rules);
        var live = new List<LivePosition>();
        new LivePositions { IntervalSeconds = 0.001 }.Process(loop.Rows, new BehaviorSubject<TileMap>(StartZoneTests.Map()), new Subject<ArenaLayout>(), loop.Trials).Subscribe(live.Add);
        loop.MouseX = 5;
        loop.Connect();
        Func<double, LivePosition> at = t => { loop.To(t); return live.Last(); };
        Assert.IsTrue(double.IsNaN(at(0.99).startWaitSeconds), "in the interval: no wait");
        var trial = loop.Of(TrialEventKind.Iti).Single().Trial;
        Assert.AreEqual("tile02", trial.startZoneTile, "rngSeed 1 draws a left trial first");
        Assert.AreEqual(0.5, at(1.5).startWaitSeconds, 1e-9, "0.5 s past the interval's end, the mouse out of its start zone");
        Assert.AreEqual(0.98, at(1.98).startWaitSeconds, 1e-9);
        loop.MouseX = 15;
        var waited = at(2.19).startWaitSeconds;
        Assert.AreEqual(1.19, waited, 1e-9, "dwelling, not yet started");
        var start = loop.Of(TrialEventKind.Start).SingleOrDefault();
        Assert.IsNull(start);
        Assert.IsTrue(double.IsNaN(at(2.25).startWaitSeconds), "started: no wait");
        start = loop.Of(TrialEventKind.Start).Single();
        Assert.AreEqual(2.219, start.Seconds, 1e-9, "0.2 s inside from the 2.01 s frame: the 2.22 s frame, which comes at the loop's 2.219 s tick");
        loop.To(start.Seconds + 0.6);
        (trial.target == TargetWords.Left ? loop.Left : loop.Right).OnNext(true);
        loop.To(start.Seconds + 0.61);
        var row = loop.Of(TrialEventKind.Outcome).Single().Outcome.Row.Value;
        Assert.AreEqual(1.219, row.quietWaitSeconds, 1e-9, "the recorded wait is the live one at the start");
        // The next trials: NaN in each interval, and for one with no start zone; its startZoneTile, the metric's, empty.
        var noZoneSeen = false;
        while (loop.Now < 60 && !noZoneSeen)
        {
            var draw = loop.Of(TrialEventKind.Iti).Last();
            loop.MouseX = 15;
            loop.To(draw.Seconds + 0.9);
            Assert.IsTrue(double.IsNaN(live.Last().startWaitSeconds), "in trial " + draw.Trial.trialNumber + "'s interval");
            if (draw.Trial.startZoneTile == "")
            {
                loop.Left.OnNext(true);
                loop.Left.OnNext(false);
                Assert.IsTrue(double.IsNaN(at(draw.Seconds + 1.2).startWaitSeconds), "no start zone: no start wait");
            }
            loop.To(draw.Seconds + 1.5);
            var started = loop.Of(TrialEventKind.Start).Last();
            Assert.AreSame(draw.Trial, started.Trial, "started once the interval ended with the mouse in tile02");
            if (draw.Trial.startZoneTile == "")
            {
                // Held 0.4 s past its interval by a lick 0.1 s before its end: a wait, but none for a start zone.
                noZoneSeen = true;
                Assert.AreEqual(draw.Seconds + 1.4, started.Seconds, 1e-9, "no start zone: once the spouts have rested 0.5 s");
            }
            loop.To(started.Seconds + 0.6);
            var spout = draw.Trial.target == TargetWords.Left ? loop.Left : loop.Right;
            spout.OnNext(true);
            spout.OnNext(false);
            loop.Step();
        }
        Assert.IsTrue(noZoneSeen, "a trial with no start zone was drawn");
        // The startZoneTile metric is each Iti event's trial's (main.bonsai's Status): its start tile, empty with none.
        Assert.IsTrue(loop.Of(TrialEventKind.Iti).All(e => e.Trial.startZoneTile == (e.Trial.target == TargetWords.Left ? "tile02" : "")));
        Assert.IsTrue(live.Where(l => !double.IsNaN(l.startWaitSeconds)).All(l => l.startWaitSeconds >= 0));
    }
}
