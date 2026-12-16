using Bonsai;
using Bonsai.Harp;
using System;
using System.ComponentModel;
using System.Reactive.Linq;

/// <summary>Where a trial starts: the tile the mouse must be in and for how long (a trial's startZone, TrialRules.CurrentStartZone);
/// a tile empty or null is no start zone (IsOff), the trial starting wherever the mouse is.</summary>
public class StartZoneSpec
{
    public StartZoneSpec(string tile, double dwellSeconds)
    {
        Tile = tile;
        DwellSeconds = dwellSeconds;
    }

    /// <summary>Gets the tile, by its rig.yml name.</summary>
    public string Tile { get; private set; }

    /// <summary>Gets how long the mouse must stay in it, found in every frame, in seconds of Harp time.</summary>
    public double DwellSeconds { get; private set; }

    /// <summary>Gets whether there is no start zone (no tile): the start gate is open whatever the mouse does.</summary>
    public bool IsOff { get { return string.IsNullOrEmpty(Tile); } }

    public bool SameAs(StartZoneSpec other)
    {
        return other != null && (other.Tile ?? "") == (Tile ?? "") && (other.DwellSeconds == DwellSeconds || (double.IsNaN(other.DwellSeconds) && double.IsNaN(DwellSeconds)));
    }
}

/// <summary>
/// The start gate's rule, apart from Bonsai so a test can run it: open once the mouse has been found inside the start tile
/// (TileMap.Contains at its centroid) in every frame for DwellSeconds of Harp time, from the first such frame; closed when a
/// frame finds it outside or not at all, before the map or the first trial, and whenever the start zone changes (a new
/// trial's tile or dwell), until the mouse has dwelt again. With no start zone (IsOff) it stays closed: the mouse is in no
/// start zone, and StartGate opens the trial loop's gate itself.
/// </summary>
public class StartZoneGate
{
    StartZoneSpec spec;
    double insideSince = double.NaN;

    /// <summary>Gets whether the gate is open after the last sample.</summary>
    public bool Open { get; private set; }

    /// <summary>The gate after <paramref name="sample"/>, with the map and start zone as they are now (either null: closed).</summary>
    public bool Update(PositionSample sample, TileMap map, StartZoneSpec zone)
    {
        if (sample == null) throw new ArgumentNullException("sample");
        if (zone == null || !zone.SameAs(spec))
        {
            spec = zone;
            insideSince = double.NaN;
        }
        var inside = zone != null && !zone.IsOff && map != null && sample.Found && map.Contains(zone.Tile, sample.XPixels, sample.YPixels);
        if (!inside)
        {
            insideSince = double.NaN;
            Open = false;
            return Open;
        }
        if (double.IsNaN(insideSince)) insideSince = sample.HarpTime;
        Open = sample.HarpTime - insideSince >= zone.DwellSeconds - 1e-9;
        return Open;
    }
}

/// <summary>One row of WorkflowData_Position (schemas\position-columns.yml), travelling Timestamped at the frame's Harp time,
/// which the lab's CsvWriter writes first as harpTime.</summary>
public class PositionRow
{
    public long frameId;
    public double xPixels;
    public double yPixels;
    public int areaPixels;
    public bool found;
    public bool inStartZone;
}

[Combinator]
[Description("Each camera sample as a WorkflowData_Position row (Timestamped at the frame's Harp time) with inStartZone, the start gate after it (StartZoneGate: the mouse found inside the current trial's start tile for its dwell). Inputs: MouseTracker's positions, TileMapper's map (gate closed until it comes) and the rules (TrialRules.CurrentStartZone, the trial drawn last). StartGate turns the rows into the trial loop's gate.")]
[WorkflowElementCategory(ElementCategory.Combinator)]
public class StartZone
{
    public IObservable<Timestamped<PositionRow>> Process(IObservable<PositionSample> positions, IObservable<TileMap> map, IObservable<TrialRules> rules)
    {
        return Observable.Defer(() =>
        {
            var gate = new StartZoneGate();
            TileMap latestMap = null;
            TrialRules latestRules = null;
            var mapped = map.Do(m => latestMap = m).IgnoreElements().Select(_ => default(Timestamped<PositionRow>));
            var ruled = rules.Do(r => latestRules = r).IgnoreElements().Select(_ => default(Timestamped<PositionRow>));
            var rows = positions.Select(sample =>
            {
                var open = gate.Update(sample, latestMap, latestRules == null ? null : latestRules.CurrentStartZone);
                return Timestamped.Create(new PositionRow
                {
                    frameId = sample.FrameId,
                    xPixels = sample.XPixels,
                    yPixels = sample.YPixels,
                    areaPixels = sample.AreaPixels,
                    found = sample.Found,
                    inStartZone = open,
                }, sample.HarpTime);
            });
            // The map and rules only set the latest; the rows end with the positions.
            return rows.Publish(r => Observable.Merge(r, mapped.TakeUntil(r.LastOrDefaultAsync()), ruled.TakeUntil(r.LastOrDefaultAsync())));
        });
    }
}

[Combinator]
[Description("The trial loop's start gate (RunTrials' startGate): false at once, then each change, open after a row with inStartZone or while the trial drawn last has no start zone (TrialRules.CurrentStartZone.IsOff), each checked at every row. Inputs: StartZone's rows and the rules.")]
[WorkflowElementCategory(ElementCategory.Combinator)]
public class StartGate
{
    public IObservable<bool> Process(IObservable<Timestamped<PositionRow>> source, IObservable<TrialRules> rules)
    {
        return Observable.Defer(() =>
        {
            TrialRules latest = null;
            var ruled = rules.Do(r => latest = r).IgnoreElements().Select(_ => false);
            var open = source.Select(row => row.Value.inStartZone || Off(latest));
            return open.Publish(o => Observable.Merge(o, ruled.TakeUntil(o.LastOrDefaultAsync()))).StartWith(false).DistinctUntilChanged();
        });
    }

    /// <summary>Whether the trial drawn last has no start zone: false before the rules or the first draw.</summary>
    public static bool Off(TrialRules rules)
    {
        var zone = rules == null ? null : rules.CurrentStartZone;
        return zone != null && zone.IsOff;
    }
}
