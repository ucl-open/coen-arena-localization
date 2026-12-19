using Bonsai;
using Bonsai.Harp;
using CoenRigs.Trials;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;
using LabEvent = CoenRigs.Trials.TrialEvent<Trial, TileLight, TrialOutcome>;

/// <summary>
/// The overhead camera's pixels as arena cm, fitted once from the tile map: each tile's centroid in pixels (TileMap) against
/// its centre in cm (rig.yml's ledArena.main tiles' xCm, yCm). The fit is affine, by least squares: exact for a camera looking
/// straight down with no lens distortion, which takes in its scale, rotation, the image's y running down, and a skew; any
/// perspective or lens distortion is left as error, RmsErrorCm at the tile centres. Refuses fewer than three tiles with a
/// centre, or tiles all in one line. Problem says when the map and rig.yml disagree: a tile out of its place (PlaceErrorsCm),
/// or the whole layout turned or mirrored against the lab's convention (RotationDeg, Mirrored).
/// </summary>
public class ArenaCoordinates
{
    readonly double meanX, meanY, meanXCm, meanYCm;
    readonly double ax, bx, ay, by;   // cm = mean cm + a (x - mean x) + b (y - mean y), for x cm and y cm

    // The fitted tiles, in rig.yml's order: name, centroid in pixels, centre in cm.
    string[] names;
    double[][] pixels;
    double[][] cms;
    bool noFit;   // no fit of more than half the tiles placed them all (PlaceErrorsCm then from the last tried)
    ArenaCoordinates placed;   // the fit of the tiles kept in place (Place): this fit when every tile is in its place

    ArenaCoordinates(double meanX, double meanY, double meanXCm, double meanYCm, double ax, double bx, double ay, double by)
    {
        this.meanX = meanX;
        this.meanY = meanY;
        this.meanXCm = meanXCm;
        this.meanYCm = meanYCm;
        this.ax = ax;
        this.bx = bx;
        this.ay = ay;
        this.by = by;
    }

    /// <summary>
    /// The most a tile's place error may be, as a fraction of the smallest distance between two tile centres: past half of
    /// it, the tile is nearer another tile's centre than its own, as two tiles swapped in rig.yml do. A tile's place error is
    /// its distance from where the other tiles' fit puts it (PlaceErrorsCm), so a wrong tile cannot pull the fit onto itself.
    /// A guess until the arena's real error has been seen.
    /// </summary>
    public const double MaxErrorPitchFraction = 0.5;

    /// <summary>
    /// The most the fitted RotationDeg may be from 0, in degrees, with Mirrored false. The lab numbers the tiles as the overhead
    /// camera sees the floor (xCm to the right, yCm down the image, tile01 top left), however the camera is mounted, so a right
    /// rig.yml always fits about 0 and not mirrored; a turn past this, or any mirror, is rig.yml's tiles or the strip's wiring
    /// disagreeing with the camera. A first guess, to set from real arenas' fits (their lens and the tiles' squareness).
    /// </summary>
    public const double MaxRotationDeg = 10;

    /// <summary>The fewest tiles that may be left when wrong tiles are dropped from the place fit: an affine fit has three
    /// unknowns an axis, so with four left one is still checked against the rest (coen-qc-preflight-rig's MIN_FIT_TILES less one).</summary>
    const int MinPlaceFitTiles = 4;

    /// <summary>The share of MaxErrorCm within which the consensus counts a tile: half, not the whole. Counted within the whole limit,
    /// one map stretched across the floor takes in a row shifted one tile along with its neighbours and wins on count over the
    /// true map when a tile is dark (coen-qc-preflight-rig's led_arena.py CONSENSUS_SHARE, 18 Dec 2026: row 1 one tile right with
    /// tile06 dark was named as tile07 to tile10; of 3000 simulated wrong layouts 167 were misnamed at the whole limit, 6 at half).
    /// The tiles it misses are taken back at the whole limit, so a tile a lens bends at the floor's edge is still judged by it.</summary>
    const double ConsensusShare = 0.5;

    /// <summary>Gets the root mean square distance, in cm, from each tile's centre to where the fit puts its centroid.</summary>
    public double RmsErrorCm { get; private set; }

    /// <summary>Gets how many tiles the fit used: those of the map with a centre.</summary>
    public int TileCount { get; private set; }

    /// <summary>Gets each fitted tile's error, in cm: from its centre to where the fit puts its centroid.</summary>
    public IDictionary<string, double> TileErrorsCm { get; private set; }

    /// <summary>
    /// Gets each fitted tile's place error, in cm: its distance from where the tiles in their place put it. Those are found
    /// first as the most tiles the fit through any three tiles puts within ConsensusShare of MaxErrorCm (and those the fit of them puts within MaxErrorCm), then as coen-qc-preflight-rig's tile
    /// check (led_arena.py places) does: a kept tile's error is its leave-one-out residual (its error over 1 - h, h its
    /// leverage), the worst over MaxErrorCm is dropped and the rest refitted, and a dropped tile's error is its distance from
    /// where the kept tiles' fit puts it. A plain fit's error at a wrong tile is only (1 - h) of how far it is out: h is half or
    /// more at the corner of a small or ragged arena, and a whole row of a 5 x 5 arena one tile out shows only 4 of its 10 cm
    /// (5 left out, just at the limit), so wrong tiles could hide in the fit. With every tile in place this is about TileErrorsCm.
    /// </summary>
    public IDictionary<string, double> PlaceErrorsCm { get; private set; }

    /// <summary>Gets the fitted turn of the camera, as app-rig-control's LED map gives it (led_map.py rotationDeg): the floor's +x
    /// (rig.yml's xCm) as the image sees it, in degrees counterclockwise on screen from the image's right, -180 to 180; about 0
    /// when rig.yml's tiles are numbered as the camera sees the floor, as the lab's are, 90 when the floor's +x points up the
    /// image.</summary>
    public double RotationDeg
    {
        get
        {
            // The floor's +x in pixels is (by, -ay) / det, the image's y down; atan2(-y, x) of it, as led_map.py.
            var det = ax * by - bx * ay;
            return Math.Atan2(ay / det, by / det) * 180 / Math.PI;
        }
    }

    /// <summary>Gets whether the fit mirrors the image, as app-rig-control's LED map gives it (led_map.py mirrored). The floor's cm
    /// are as the overhead camera sees it: xCm grows to the right and yCm down the image (tile01, xCm 5 and yCm 5, top left), so
    /// a right rig.yml keeps the image's handedness and reads false, with RotationDeg about 0. A turn and a mirror are both
    /// fitted with no error: a layout transposed (rows for columns) reads true and about -90 or 90; a whole 5 x 5 arena wired
    /// end to end reversed reads false and about 180. Problem refuses both.</summary>
    public bool Mirrored { get { return ax * by - bx * ay < 0; } }

    /// <summary>Gets the fit as Settings_TileMap's fitPixelToCm: xCm and yCm each as [offset, per x pixel, per y pixel], so
    /// xCm = offset + perX * x + perY * y for a point (x, y) in pixels.</summary>
    public IDictionary<string, double[]> PixelToCm
    {
        get
        {
            return new Dictionary<string, double[]>
            {
                { "xCm", new[] { meanXCm - ax * meanX - bx * meanY, ax, bx } },
                { "yCm", new[] { meanYCm - ay * meanX - by * meanY, ay, by } },
            };
        }
    }

    /// <summary>Gets the smallest distance between two fitted tiles' centres, in cm.</summary>
    public double SmallestPitchCm { get; private set; }

    /// <summary>Gets the most a tile's place error may be, in cm: MaxErrorPitchFraction of SmallestPitchCm.</summary>
    public double MaxErrorCm { get { return MaxErrorPitchFraction * SmallestPitchCm; } }

    /// <summary>Why the fit says the map and rig.yml's tile centres disagree, or null: tiles out of their place (a place error
    /// over MaxErrorCm), naming the worst and any two that look swapped, or no fit placing more than half the tiles; and the
    /// whole layout mirrored, or turned more than MaxRotationDeg, against the camera, saying how.</summary>
    public string Problem()
    {
        var problems = new List<string>();
        var place = PlaceProblem();
        if (place != null) problems.Add(place);
        // With no fit of over half the tiles, the turn says nothing: the layout is checked row by row first.
        if (!noFit)
        {
            var layout = LayoutProblem();
            if (layout != null) problems.Add(layout);
        }
        return problems.Count == 0 ? null : string.Join("; and ", problems);
    }

    string PlaceProblem()
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        if (noFit)
            return string.Format(invariant,
                "the tile map does not match rig.yml's ledArena.main tile centres (xCm, yCm): no fit of the camera's view places more than half the tiles within {0:0.#} cm (half the smallest tile pitch, {1:0.#} cm) of their centres, as when the strip is wired in another order than rig.yml's tiles. Check the layout row by row with the LED map calibration (coen-qc-calibrate-led-map) and the arena preflight",
                MaxErrorCm, SmallestPitchCm);
        var worst = PlaceErrorsCm.Where(e => e.Value > MaxErrorCm).OrderByDescending(e => e.Value).ToList();
        if (worst.Count == 0) return null;
        var swapped = Swapped(worst.Select(e => e.Key).ToList());
        return string.Format(invariant,
            "the tile map does not match rig.yml's ledArena.main tile centres (xCm, yCm): {0} from where the camera's fit puts {1}, more than {2:0.#} cm (half the smallest tile pitch, {3:0.#} cm){4}, as when two tiles are swapped in rig.yml or wired crosswise. Run the arena preflight, whose tile check names swapped tiles",
            string.Join(", ", worst.Take(4).Select(e => string.Format(invariant, "{0} is {1:0.0} cm", e.Key, e.Value))) + (worst.Count > 4 ? " and " + (worst.Count - 4) + " more" : ""),
            worst.Count == 1 ? "it" : "them", MaxErrorCm, SmallestPitchCm,
            swapped.Count == 0 ? "" : ": " + string.Join(", ", swapped.Select(p => p[0] + " and " + p[1])) + " look swapped");
    }

    // Pairs of the wrong tiles each seen within MaxErrorCm of the other's centre.
    List<string[]> Swapped(List<string> wrong)
    {
        var pairs = new List<string[]>();
        var paired = new HashSet<string>();
        foreach (var a in wrong)
        {
            foreach (var b in wrong)
            {
                if (string.CompareOrdinal(a, b) >= 0 || paired.Contains(a) || paired.Contains(b)) continue;
                if (PutNear(a, b) && PutNear(b, a))
                {
                    pairs.Add(new[] { a, b });
                    paired.Add(a);
                    paired.Add(b);
                }
            }
        }
        return pairs;
    }

    // Whether the fit puts tile a's centroid within MaxErrorCm of tile b's centre.
    bool PutNear(string a, string b)
    {
        int i = Array.IndexOf(names, a), j = Array.IndexOf(names, b);
        double xCm, yCm;
        placed.ToCm(pixels[i][0], pixels[i][1], out xCm, out yCm);
        return Math.Sqrt((xCm - cms[j][0]) * (xCm - cms[j][0]) + (yCm - cms[j][1]) * (yCm - cms[j][1])) <= MaxErrorCm;
    }

    // The layout turned or mirrored against the camera, saying how, or null.
    string LayoutProblem()
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        // Turned as the tiles kept in place see it, so a wrong tile or two do not turn it.
        var turn = placed.RotationDeg;
        var mirrored = placed.Mirrored;
        if (!mirrored && Math.Abs(turn) <= MaxRotationDeg) return null;
        bool quarter = Math.Abs(Math.Abs(turn) - 90) <= MaxRotationDeg, half = Math.Abs(turn) >= 180 - MaxRotationDeg, none = Math.Abs(turn) <= MaxRotationDeg;
        string how;
        if (mirrored)
        {
            if (quarter) how = "transposed (its rows are the camera's columns)";
            else if (none) how = "mirrored up-down (tile01 at the bottom left)";
            else if (half) how = "mirrored left-right (tile01 at the top right)";
            else how = string.Format(invariant, "mirrored and rotated {0:0} degrees", turn);
        }
        else if (half) how = "reversed (a half turn, tile01 at the bottom right)";
        else how = string.Format(invariant, "rotated {0:0} degrees", turn);
        // Where rig.yml's first tile's neighbours lie in the image, said in tiles a person can find: the one along xCm, or,
        // when that one is right of it, the one along yCm.
        var first = 0;
        for (int i = 1; i < names.Length; i++) if (cms[i][1] < cms[first][1] - 1e-6 || (Math.Abs(cms[i][1] - cms[first][1]) <= 1e-6 && cms[i][0] < cms[first][0])) first = i;
        var next = Neighbour(first, 0, "right of") ?? Neighbour(first, 1, "below") ?? "";
        var det = placed.ax * placed.by - placed.bx * placed.ay;
        return string.Format(invariant,
            "the tile map is {0} against rig.yml's ledArena.main tiles: in the camera's image rig.yml's xCm runs {1} and yCm runs {2} (cameraRotationDeg {3:0.0}, mirrored {4}), not to the right and down the image as the lab numbers the tiles, so a tile the task lights would not be where it thinks.{5} rig.yml's tiles or the strip's wiring disagree with the camera (a reversed strip, a transposed or mirrored layout, or a camera turned without rig.yml renumbered). Renumber rig.yml's ledArena.main tiles (xCm, yCm) as the overhead camera sees the floor, tile01 (5, 5) top left, xCm to the right and yCm down the image, and check them with the LED map calibration (coen-qc-calibrate-led-map), which must read mirrored false and rotation within {6:0} degrees of 0",
            how, Way(placed.by / det, -placed.ay / det), Way(-placed.bx / det, placed.ax / det), turn, mirrored ? "true" : "false", next, MaxRotationDeg);
    }

    // " tile02 lies below tile01 in the image, not right of it;" for the nearest tile to tile first along the cm axis (0 xCm,
    // 1 yCm) at its other cm, or null when there is none or it lies where it should (want).
    string Neighbour(int first, int axis, string want)
    {
        int other = 1 - axis, near = -1;
        for (int i = 0; i < names.Length; i++)
        {
            if (Math.Abs(cms[i][other] - cms[first][other]) > 1e-6 || !(cms[i][axis] > cms[first][axis])) continue;
            if (near < 0 || cms[i][axis] < cms[near][axis]) near = i;
        }
        if (near < 0) return null;
        var lies = Direction(pixels[near][0] - pixels[first][0], pixels[near][1] - pixels[first][1]);
        if (lies == want) return null;
        return " " + names[near] + " lies " + lies + " " + names[first] + " in the image, not " + want + " it;";
    }

    // The way a direction in pixels (the image's y down) runs: "to the right", "down the image", ..., or its angle.
    static string Way(double x, double y)
    {
        var deg = Math.Atan2(-y, x) * 180 / Math.PI;
        if (Math.Abs(deg) <= 45) return "to the right";
        if (Math.Abs(deg) >= 135) return "to the left";
        return deg > 0 ? "up the image" : "down the image";
    }

    // Where a step in pixels goes from a tile: "right of", "left of", "above", "below".
    static string Direction(double x, double y)
    {
        var deg = Math.Atan2(-y, x) * 180 / Math.PI;
        if (Math.Abs(deg) <= 45) return "right of";
        if (Math.Abs(deg) >= 135) return "left of";
        return deg > 0 ? "above" : "below";
    }

    /// <summary>The fit of <paramref name="map"/>'s tile centroids to <paramref name="centresCm"/> (each tile's {x, y} in cm);
    /// throws naming the problem when it cannot be made.</summary>
    public static ArenaCoordinates Fit(TileMap map, IDictionary<string, double[]> centresCm)
    {
        if (map == null) throw new ArgumentNullException("map");
        if (centresCm == null) throw new ArgumentNullException("centresCm");
        var tiles = map.Tiles.Where(centresCm.ContainsKey).ToArray();
        if (tiles.Length < 3) throw new InvalidOperationException(string.Format("ArenaCoordinates: {0} mapped tile(s) have a centre in rig.yml's ledArena.main tiles (xCm, yCm); the camera's pixels need three to become cm.", tiles.Length));
        var pixels = tiles.Select(t => new[] { map.Region(t).CentroidX, map.Region(t).CentroidY }).ToArray();
        var cms = tiles.Select(t => new[] { centresCm[t][0], centresCm[t][1] }).ToArray();
        var all = Enumerable.Range(0, tiles.Length).ToList();
        var fit = Solve(pixels, cms, all);
        if (fit == null) throw new InvalidOperationException("ArenaCoordinates: the mapped tiles' centroids lie in one line, so the camera's pixels cannot become cm: check the tile map (Settings_TileMap).");
        fit.names = tiles;
        fit.pixels = pixels;
        fit.cms = cms;
        fit.TileCount = tiles.Length;
        fit.TileErrorsCm = new Dictionary<string, double>();
        double squares = 0;
        for (int i = 0; i < tiles.Length; i++)
        {
            var error = fit.ErrorCm(pixels[i], cms[i]);
            fit.TileErrorsCm.Add(tiles[i], error);
            squares += error * error;
        }
        fit.RmsErrorCm = Math.Sqrt(squares / tiles.Length);
        fit.SmallestPitchCm = double.PositiveInfinity;
        for (int i = 0; i < cms.Length; i++)
            for (int j = i + 1; j < cms.Length; j++)
                fit.SmallestPitchCm = Math.Min(fit.SmallestPitchCm, Math.Sqrt((cms[i][0] - cms[j][0]) * (cms[i][0] - cms[j][0]) + (cms[i][1] - cms[j][1]) * (cms[i][1] - cms[j][1])));
        fit.Place();
        return fit;
    }

    // PlaceErrorsCm. The tiles kept in place start as those the best fit through any three tiles puts within MaxErrorCm (the
    // most of them, then the least squared error), so a few wrong tiles cannot set the fit however they lie; then, as
    // coen-qc-preflight-rig's led_arena.py places does, a kept tile whose leave-one-out error is over MaxErrorCm is dropped,
    // the worst first, and a dropped one the kept tiles' fit puts within it taken back, until neither changes.
    void Place()
    {
        var keep = Consensus();
        var kept = Solve(pixels, cms, keep);
        for (int round = 0; round < 4 * names.Length; round++)
        {
            var leftOut = kept.LeftOut(pixels, cms, keep);
            int worst = 0;
            for (int k = 1; k < keep.Count; k++) if (leftOut[k] > leftOut[worst]) worst = k;
            List<int> next;
            if (leftOut[worst] > MaxErrorCm && keep.Count > MinPlaceFitTiles) next = keep.Where((i, k) => k != worst).ToList();
            else
            {
                var back = Enumerable.Range(0, names.Length).Where(i => !keep.Contains(i) && kept.ErrorCm(pixels[i], cms[i]) <= MaxErrorCm).ToList();
                if (back.Count == 0) break;
                next = keep.Concat(back).OrderBy(i => i).ToList();
            }
            var fit = OnALine(cms, next) ? null : Solve(pixels, cms, next);
            if (fit == null) break;
            keep = next;
            kept = fit;
        }
        var errors = kept.LeftOut(pixels, cms, keep);
        placed = kept;
        noFit = 2 * keep.Count <= names.Length;
        PlaceErrorsCm = new Dictionary<string, double>();
        for (int i = 0; i < names.Length; i++)
        {
            var k = keep.IndexOf(i);
            PlaceErrorsCm.Add(names[i], k >= 0 ? errors[k] : kept.ErrorCm(pixels[i], cms[i]));
        }
    }

    // The tiles the best fit through three tiles puts within ConsensusShare of MaxErrorCm of their centres, then those the fit
    // of them puts within MaxErrorCm: every three of up to 30 tiles (4060),
    // else 4000 drawn at random (a fixed seed, so a map is always judged the same); every tile when no three fix a fit.
    List<int> Consensus()
    {
        int n = names.Length;
        var all = Enumerable.Range(0, n).ToList();
        if (n <= 3) return all;
        var triples = new List<int[]>();
        if (n <= 30)
        {
            for (int i = 0; i < n; i++) for (int j = i + 1; j < n; j++) for (int k = j + 1; k < n; k++) triples.Add(new[] { i, j, k });
        }
        else
        {
            var random = new Random(1);
            while (triples.Count < 4000)
            {
                int i = random.Next(n), j = random.Next(n), k = random.Next(n);
                if (i != j && j != k && i != k) triples.Add(new[] { i, j, k });
            }
        }
        List<int> best = null;
        double bestSquares = 0;
        foreach (var triple in triples)
        {
            var three = triple.ToList();
            if (OnALine(cms, three)) continue;
            var fit = Solve(pixels, cms, three);
            if (fit == null) continue;
            var inside = new List<int>();
            double squares = 0;
            for (int i = 0; i < n; i++)
            {
                var error = fit.ErrorCm(pixels[i], cms[i]);
                if (error > ConsensusShare * MaxErrorCm) continue;
                inside.Add(i);
                squares += error * error;
            }
            if (best == null || inside.Count > best.Count || (inside.Count == best.Count && squares < bestSquares))
            {
                best = inside;
                bestSquares = squares;
            }
        }
        if (best == null || best.Count < 3 || OnALine(cms, best) || Solve(pixels, cms, best) == null) return all;
        // Then every tile the fit of those places within the whole limit, until they settle (led_arena.py places does the same).
        for (int round = 0; round < 3; round++)
        {
            var kept = Solve(pixels, cms, best);
            var near = Enumerable.Range(0, n).Where(i => kept.ErrorCm(pixels[i], cms[i]) <= MaxErrorCm).ToList();
            if (near.SequenceEqual(best) || near.Count < 3 || OnALine(cms, near) || Solve(pixels, cms, near) == null) break;
            best = near;
        }
        return best;
    }

    // Each kept tile's leave-one-out residual, in cm: its error over 1 - h, h its leverage in this fit of the kept tiles.
    double[] LeftOut(double[][] pixels, double[][] cms, List<int> keep)
    {
        double sxx = 0, sxy = 0, syy = 0;
        foreach (var i in keep)
        {
            double x = pixels[i][0] - meanX, y = pixels[i][1] - meanY;
            sxx += x * x; sxy += x * y; syy += y * y;
        }
        var det = sxx * syy - sxy * sxy;
        var errors = new double[keep.Count];
        for (int k = 0; k < keep.Count; k++)
        {
            int i = keep[k];
            double x = pixels[i][0] - meanX, y = pixels[i][1] - meanY;
            var leverage = 1.0 / keep.Count + (syy * x * x - 2 * sxy * x * y + sxx * y * y) / det;
            errors[k] = ErrorCm(pixels[i], cms[i]) / Math.Max(1 - leverage, 1e-9);
        }
        return errors;
    }

    double ErrorCm(double[] pixel, double[] cm)
    {
        double xCm, yCm;
        ToCm(pixel[0], pixel[1], out xCm, out yCm);
        return Math.Sqrt((xCm - cm[0]) * (xCm - cm[0]) + (yCm - cm[1]) * (yCm - cm[1]));
    }

    // Whether the tiles' centres in cm lie in one line.
    static bool OnALine(double[][] cms, List<int> keep)
    {
        double mu = keep.Average(i => cms[i][0]), mv = keep.Average(i => cms[i][1]), suu = 0, suv = 0, svv = 0;
        foreach (var i in keep)
        {
            double u = cms[i][0] - mu, v = cms[i][1] - mv;
            suu += u * u; suv += u * v; svv += v * v;
        }
        return !(suu * svv - suv * suv > 1e-9 * (suu + svv) * (suu + svv));
    }

    // The least-squares affine fit of the tiles in keep, or null when their centroids lie in one line.
    static ArenaCoordinates Solve(double[][] pixels, double[][] cms, List<int> keep)
    {
        double mx = keep.Average(i => pixels[i][0]), my = keep.Average(i => pixels[i][1]);
        double mu = keep.Average(i => cms[i][0]), mv = keep.Average(i => cms[i][1]);
        double sxx = 0, sxy = 0, syy = 0, sxu = 0, syu = 0, sxv = 0, syv = 0;
        foreach (var i in keep)
        {
            double x = pixels[i][0] - mx, y = pixels[i][1] - my, u = cms[i][0] - mu, v = cms[i][1] - mv;
            sxx += x * x; sxy += x * y; syy += y * y;
            sxu += x * u; syu += y * u; sxv += x * v; syv += y * v;
        }
        var det = sxx * syy - sxy * sxy;
        if (!(det > 1e-9 * (sxx + syy) * (sxx + syy))) return null;
        return new ArenaCoordinates(mx, my, mu, mv, (syy * sxu - sxy * syu) / det, (sxx * syu - sxy * sxu) / det, (syy * sxv - sxy * syv) / det, (sxx * syv - sxy * sxv) / det);
    }

    /// <summary>The point (<paramref name="x"/>, <paramref name="y"/>) in the camera's pixels as arena cm; NaN for NaN.</summary>
    public void ToCm(double x, double y, out double xCm, out double yCm)
    {
        xCm = meanXCm + ax * (x - meanX) + bx * (y - meanY);
        yCm = meanYCm + ay * (x - meanX) + by * (y - meanY);
    }
}

/// <summary>Where the mouse is now, for Rig Control's live panel: each public field is a metric of the same name
/// (main.bonsai's Status reports them by name with ReportTrialMetrics), so a new metric is a field here and its name there.</summary>
public class LivePosition
{
    public string mouseTile = "";            // the tile the mouse is on; empty on none, before the map, or not found
    public double mouseXCm = double.NaN;     // in cm, growing to the right of the overhead camera's image (rig.yml's xCm); NaN when not found
    public double mouseYCm = double.NaN;     // in cm, growing down the overhead camera's image (rig.yml's yCm); NaN when not found
    public bool inStartZone;                 // the row's inStartZone: the mouse has dwelt in the trial's start tile
    public double startWaitSeconds = double.NaN;  // seconds on the Harp clock the trial drawn last has waited to start since its interval ended (StartWait); NaN when none waits

    /// <summary>The members main.bonsai's Status reports, in order: every public field.</summary>
    public const string Metrics = "mouseTile,mouseXCm,mouseYCm,inStartZone,startWaitSeconds";

    /// <summary>The live position of one position row, with the map and fit as they are now (either null: no tile, no cm) and the
    /// start wait at the row's time.</summary>
    public static LivePosition Of(PositionRow row, TileMap map, ArenaCoordinates coordinates, double startWaitSeconds)
    {
        var live = new LivePosition { inStartZone = row.inStartZone, startWaitSeconds = startWaitSeconds };
        if (!row.found) return live;
        if (map != null) live.mouseTile = map.TileAt(row.xPixels, row.yPixels);
        if (coordinates != null) coordinates.ToCm(row.xPixels, row.yPixels, out live.mouseXCm, out live.mouseYCm);
        return live;
    }
}

/// <summary>
/// How long the trial drawn last has waited to start, for Rig Control's live panel: from its interval's end (the Iti event's time
/// plus its itiSeconds, QuietWait.Earliest: this task's trials have no lead, no laser and no cue before the stimulus) to now, while
/// it has not started: the row's quietWaitSeconds as it grows, the wait for the lick quiet period and the start zone. NaN in the
/// interval, from the trial's start, after the stop and for a trial with no start zone. Thread-safe: the trial events and the
/// camera's rows come on their own threads.
/// </summary>
public class StartWait
{
    readonly object sync = new object();
    double intervalEnd = double.NaN;   // the waiting trial's interval end; NaN when no trial with a start zone waits

    /// <summary>The wait after a trial event: its Iti sets the interval's end, its Start and the Stopping end the wait.</summary>
    public void Add(LabEvent e)
    {
        lock (sync)
        {
            if (e.Kind == TrialEventKind.Iti) intervalEnd = string.IsNullOrEmpty(e.Trial.startZoneTile) ? double.NaN : e.Seconds + e.Trial.itiSeconds;
            else if (e.Kind == TrialEventKind.Start || e.Kind == TrialEventKind.Stopping) intervalEnd = double.NaN;
        }
    }

    /// <summary>The wait at Harp time <paramref name="now"/>, in seconds; NaN when no trial waits or its interval has not ended.</summary>
    public double At(double now)
    {
        lock (sync) return now >= intervalEnd ? now - intervalEnd : double.NaN;
    }
}

[Combinator]
[Description("Where the mouse is now, a few times a second for Rig Control's live panel (not every frame): the first position row at or after each IntervalSeconds of Harp time, as a LivePosition (its tile by the tile map, its place in arena cm by ArenaCoordinates, fitted once the map and the arena's tile centres are in, inStartZone, and startWaitSeconds by StartWait). Inputs: StartZone's rows, the tile map, the arena's layout (ArenaNames, with each tile's centre) and the trial events (RunTrials'). A tile map that cannot give cm stops the workflow, naming why.")]
[WorkflowElementCategory(ElementCategory.Combinator)]
public class LivePositions
{
    public LivePositions()
    {
        IntervalSeconds = 0.25;
    }

    [Description("The Harp time between two live positions, in seconds, above 0 (0.25: four a second).")]
    public double IntervalSeconds { get; set; }

    public IObservable<LivePosition> Process(IObservable<Timestamped<PositionRow>> rows, IObservable<TileMap> map, IObservable<ArenaLayout> layout, IObservable<LabEvent> trials)
    {
        return Observable.Defer(() =>
        {
            if (!(IntervalSeconds > 0) || double.IsInfinity(IntervalSeconds)) throw new InvalidOperationException("LivePositions: IntervalSeconds " + IntervalSeconds + " must be a number above 0.");
            var interval = IntervalSeconds;
            TileMap latestMap = null;
            ArenaLayout latestLayout = null;
            ArenaCoordinates coordinates = null;
            var next = double.NegativeInfinity;
            Action fit = () =>
            {
                if (latestMap != null && latestLayout != null && coordinates == null) coordinates = ArenaCoordinates.Fit(latestMap, latestLayout.CentresCm);
            };
            var mapped = map.Do(m => { latestMap = m; coordinates = null; fit(); }).IgnoreElements().Select(_ => default(LivePosition));
            var laid = layout.Do(l => { latestLayout = l; coordinates = null; fit(); }).IgnoreElements().Select(_ => default(LivePosition));
            var wait = new StartWait();
            var waited = trials.Do(wait.Add).IgnoreElements().Select(_ => default(LivePosition));
            var live = rows.Where(row =>
            {
                if (row.Seconds < next) return false;
                next = row.Seconds + interval;
                return true;
            }).Select(row => LivePosition.Of(row.Value, latestMap, coordinates, wait.At(row.Seconds)));
            // The map, layout and trial events only set the latest; the live positions end with the rows.
            return live.Publish(l => Observable.Merge(l, mapped.TakeUntil(l.LastOrDefaultAsync()), laid.TakeUntil(l.LastOrDefaultAsync()),
                waited.TakeUntil(l.LastOrDefaultAsync())));
        });
    }
}
