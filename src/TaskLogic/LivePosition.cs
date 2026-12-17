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
/// centre, or tiles all in one line.
/// </summary>
public class ArenaCoordinates
{
    readonly double meanX, meanY, meanXCm, meanYCm;
    readonly double ax, bx, ay, by;   // cm = mean cm + a (x - mean x) + b (y - mean y), for x cm and y cm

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
    /// The most a tile's error may be, as a fraction of the smallest distance between two tile centres: past half of it, the
    /// fit puts the tile nearer another tile's centre than its own, as two tiles swapped in rig.yml do (a swap of two
    /// neighbours raises the RMS error only to about a quarter of the pitch on a 5 x 5 arena, so the worst tile is checked,
    /// not the RMS). A guess until the arena's real error has been seen.
    /// </summary>
    public const double MaxErrorPitchFraction = 0.5;

    /// <summary>Gets the root mean square distance, in cm, from each tile's centre to where the fit puts its centroid.</summary>
    public double RmsErrorCm { get; private set; }

    /// <summary>Gets how many tiles the fit used: those of the map with a centre.</summary>
    public int TileCount { get; private set; }

    /// <summary>Gets each fitted tile's error, in cm: from its centre to where the fit puts its centroid.</summary>
    public IDictionary<string, double> TileErrorsCm { get; private set; }

    /// <summary>Gets the fitted turn of the camera, as app-rig-control's LED map gives it (led_map.py rotationDeg): the floor's +x
    /// (rig.yml's xCm) as the image sees it, in degrees counterclockwise on screen from the image's right, -180 to 180; 0 for an
    /// upright camera, 90 when the floor's +x points up the image.</summary>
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
    /// an upright camera keeps the image's handedness and reads false, with RotationDeg about 0. A turn and a mirror are both
    /// fitted with no error. A whole 5 x 5 arena wired end to end reversed is a half turn, not a mirror: it reads false here and
    /// RotationDeg about 180, as a camera turned round does, so only the arena preflight tells them apart.</summary>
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

    /// <summary>Gets the most a tile's error may be, in cm: MaxErrorPitchFraction of SmallestPitchCm.</summary>
    public double MaxErrorCm { get { return MaxErrorPitchFraction * SmallestPitchCm; } }

    /// <summary>Why the fit says the map and rig.yml's tile centres disagree (a tile's error over MaxErrorCm), naming the worst
    /// tiles, or null.</summary>
    public string Problem()
    {
        var worst = TileErrorsCm.Where(e => e.Value > MaxErrorCm).OrderByDescending(e => e.Value).ToList();
        if (worst.Count == 0) return null;
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "the tile map does not match rig.yml's ledArena.main tile centres (xCm, yCm): {0} from where the camera's fit puts {1}, more than {2:0.#} cm (half the smallest tile pitch, {3:0.#} cm), as when two tiles are swapped in rig.yml or wired crosswise. Run the arena preflight, whose tile check names swapped tiles",
            string.Join(", ", worst.Take(4).Select(e => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} is {1:0.0} cm", e.Key, e.Value))) + (worst.Count > 4 ? " and " + (worst.Count - 4) + " more" : ""),
            worst.Count == 1 ? "it" : "them", MaxErrorCm, SmallestPitchCm);
    }

    /// <summary>The fit of <paramref name="map"/>'s tile centroids to <paramref name="centresCm"/> (each tile's {x, y} in cm);
    /// throws naming the problem when it cannot be made.</summary>
    public static ArenaCoordinates Fit(TileMap map, IDictionary<string, double[]> centresCm)
    {
        if (map == null) throw new ArgumentNullException("map");
        if (centresCm == null) throw new ArgumentNullException("centresCm");
        var pairs = map.Tiles.Where(centresCm.ContainsKey).Select(t => new { Region = map.Region(t), Cm = centresCm[t] }).ToList();
        if (pairs.Count < 3) throw new InvalidOperationException(string.Format("ArenaCoordinates: {0} mapped tile(s) have a centre in rig.yml's ledArena.main tiles (xCm, yCm); the camera's pixels need three to become cm.", pairs.Count));
        double mx = pairs.Average(p => p.Region.CentroidX), my = pairs.Average(p => p.Region.CentroidY);
        double mu = pairs.Average(p => p.Cm[0]), mv = pairs.Average(p => p.Cm[1]);
        double sxx = 0, sxy = 0, syy = 0, sxu = 0, syu = 0, sxv = 0, syv = 0;
        foreach (var p in pairs)
        {
            double x = p.Region.CentroidX - mx, y = p.Region.CentroidY - my, u = p.Cm[0] - mu, v = p.Cm[1] - mv;
            sxx += x * x; sxy += x * y; syy += y * y;
            sxu += x * u; syu += y * u; sxv += x * v; syv += y * v;
        }
        var det = sxx * syy - sxy * sxy;
        if (!(det > 1e-9 * (sxx + syy) * (sxx + syy))) throw new InvalidOperationException("ArenaCoordinates: the mapped tiles' centroids lie in one line, so the camera's pixels cannot become cm: check the tile map (Settings_TileMap).");
        var fit = new ArenaCoordinates(mx, my, mu, mv, (syy * sxu - sxy * syu) / det, (sxx * syu - sxy * sxu) / det, (syy * sxv - sxy * syv) / det, (sxx * syv - sxy * sxv) / det);
        fit.TileCount = pairs.Count;
        fit.TileErrorsCm = new Dictionary<string, double>();
        double squares = 0;
        foreach (var p in pairs)
        {
            double xCm, yCm;
            fit.ToCm(p.Region.CentroidX, p.Region.CentroidY, out xCm, out yCm);
            var square = (xCm - p.Cm[0]) * (xCm - p.Cm[0]) + (yCm - p.Cm[1]) * (yCm - p.Cm[1]);
            fit.TileErrorsCm.Add(p.Region.Tile, Math.Sqrt(square));
            squares += square;
        }
        fit.RmsErrorCm = Math.Sqrt(squares / pairs.Count);
        fit.SmallestPitchCm = double.PositiveInfinity;
        for (int i = 0; i < pairs.Count; i++)
        {
            for (int j = i + 1; j < pairs.Count; j++)
            {
                var d = Math.Sqrt((pairs[i].Cm[0] - pairs[j].Cm[0]) * (pairs[i].Cm[0] - pairs[j].Cm[0]) + (pairs[i].Cm[1] - pairs[j].Cm[1]) * (pairs[i].Cm[1] - pairs[j].Cm[1]));
                fit.SmallestPitchCm = Math.Min(fit.SmallestPitchCm, d);
            }
        }
        return fit;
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
