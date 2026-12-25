using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Trials;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Subjects;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

static class Fixture
{
    public static string Repo([CallerFilePath] string here = "")
    {
        return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here), "..", ".."));
    }

    /// <summary>config\task-localization.yml as app-rig-control writes it at launch (curriculum filled), rngSeed 1, with each
    /// (pattern, replacement) applied to its text in turn.</summary>
    public static string Text(params string[] replacements)
    {
        var text = File.ReadAllText(Path.Combine(Repo(), "config", "task-localization.yml"));
        text = Regex.Replace(text, @"(?m)^  curriculum:.*$", "  curriculum: { id: 0, code: S00A, version: k7f2, path: A, label: Test, sha256: test }");
        text = Regex.Replace(text, @"(?m)^  rngSeed:.*$", "  rngSeed: 1");
        for (int i = 0; i < replacements.Length; i += 2)
        {
            var changed = Regex.Replace(text, replacements[i], replacements[i + 1]);
            Assert.AreNotEqual(text, changed, "the fixture's pattern " + replacements[i] + " matched nothing");
            text = changed;
        }
        return text;
    }

    /// <summary>A rig's arena as rig.yml's ledArena.main has it: tiles tile01 to tile25 and a spout tile for left and right.</summary>
    public static readonly ArenaLayout Arena = new ArenaLayout(string.Join(",", Enumerable.Range(1, 25).Select(i => string.Format("tile{0:00}", i))), "left, right");

    public static TrialRules Rules(string text)
    {
        return new TrialRules(text, Arena);
    }

    public static string Refusal(string text, ArenaLayout arena = null)
    {
        try
        {
            new TrialRules(text, arena ?? Arena);
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }
        Assert.Fail("the task was not refused");
        return null;
    }

    public static TrialTimes Times(double now, double responseStart)
    {
        return new TrialTimes
        {
            ItiStartTime = 0, ItiSeconds = 3, TrialStartTime = 3, StimulusTime = 3, StimulusOnsetTime = 3, ResponseStartTime = responseStart,
            ResponseEndTime = responseStart + 5, StimulusOffTime = now, LaserTriggerTime = double.NaN, Now = now,
        };
    }
}

[TestClass]
public class TrialRulesTests
{
    [TestMethod]
    public void TheTaskFileChecksAtGo()
    {
        var rules = Fixture.Rules(Fixture.Text());
        Assert.AreEqual(1, rules.Seed);
        Assert.AreEqual("S00A-k7f2", rules.CurriculumStage);
        Assert.IsTrue(double.IsNaN(rules.MaxPenaltyLevelDbfs), "every penalty sound is mute");
        Assert.IsFalse(rules.PenaltyFlashes.Plays);
        Assert.IsTrue(rules.CombinationsJson.Contains("tile22"));
        Assert.IsNull(rules.Laser);
        Assert.IsNull(rules.CurrentStartZone, "no start zone before the first draw");
    }

    [TestMethod]
    public void GoRefusesWhatTheArenaCannotRun()
    {
        StringAssert.Contains(Fixture.Refusal(File.ReadAllText(Path.Combine(Fixture.Repo(), "config", "task-localization.yml"))), "curriculum");
        var cases = new[]
        {
            new[] { @"levelDbfs: \[mute\]      # no speakers.*", "levelDbfs: [-30]", "reward.tone.levelDbfs must be mute" },
            new[] { @"brightness: \[0\]      # no projector.*", "brightness: [0.5]", "penalty.incorrect.flash.brightness must be 0" },
            new[] { @"tile: \[tile17\]", "tile: [tile26]", "startZone.tile tile26 is not a tile of rig.yml's ledArena.main.tiles (tile01, tile02, " },
            new[] { @"responseWindowSeconds: \[5.0\]", "responseWindowSeconds: [null]", "responseWindowSeconds must be given" },
            new[] { @"(?m)^  startZone:", "  target: left\n  startZone:", "target is each trial condition's" },
            new[] { @"set: \{ target: right, ", "set: { ", "needs a target in its set" },
            new[] { @"responseToStimulusOffSeconds: \[0\]", "responseToStimulusOffSeconds: [null]", "are both null" },
            new[] { @"repeatOn: notCorrect ", "repeatOn: never ", "repeats.repeatOn never needs repeats.maxRepeats 0" },
            new[] { @"maxRepeats: 5 ", "maxRepeats: 0 ", "repeats.maxRepeats 0 needs repeats.repeatOn never" },
            new[] { @"lickQuietSeconds: \[1.0\]", "lickQuietSeconds: [10.5]", "lickQuietSeconds is 10.5, not from 0 to 10 s" },
            new[] { @"stimulusToResponseWindowSeconds: \[0.5\]", "stimulusToResponseWindowSeconds: [-0.1]", "stimulusToResponseWindowSeconds must each be a finite number, 0 or more" },
        };
        foreach (var c in cases)
        {
            StringAssert.Contains(Fixture.Refusal(Fixture.Text(c[0], c[1])), c[2], c[0]);
        }
        StringAssert.Contains(Fixture.Refusal(Fixture.Text(@"(?ms)^    noResponse:.*?(?=^  startZone:)", "    noResponse: null\n")), "penalty.noResponse is null, but this task penalises a miss");
    }

    [TestMethod]
    public void TheTilesAndTargetsAreTheRigs()
    {
        // rig.yml's tiles, whatever their names: a task file naming them runs, and every tile it lights or starts in is checked
        // against them, a condition's too, naming the tile and listing the rig's.
        var named = new ArenaLayout("centre, north, south", "left,right");
        var text = Fixture.Text(@"tile: \[tile17\]", "tile: [centre]", @"visualStimulus.tile: \[tile06\]", "visualStimulus.tile: [north]",
            @"visualStimulus.tile: \[tile22\]", "visualStimulus.tile: [south]", @"(?m)^    tile: \[tile06\]", "    tile: [north]");
        var trial = new TrialRules(text, named).Draw(null);
        Assert.AreEqual(trial.target == TargetWords.Left ? "north" : "south", trial.stimulusTile);
        Assert.AreEqual("centre", trial.startZoneTile);
        var refusal = Fixture.Refusal(Fixture.Text(), named);
        StringAssert.Contains(refusal, "visualStimulus.tile tile06 is not a tile of rig.yml's ledArena.main.tiles (centre, north, south)");
        StringAssert.Contains(refusal, "startZone.tile tile17 is not a tile of rig.yml's ledArena.main.tiles (centre, north, south)");
        StringAssert.Contains(Fixture.Refusal(Fixture.Text(@"visualStimulus.tile: \[tile22\]", "visualStimulus.tile: [tile99]")), "visualStimulus.tile tile99 is not a tile");
        // A target the rig's spoutTiles has no tile for.
        StringAssert.Contains(Fixture.Refusal(Fixture.Text(), new ArenaLayout(Fixture.Arena.Tiles.Aggregate((a, b) => a + "," + b), "left")),
            "target right has no entry in rig.yml's ledArena.main.spoutTiles (left)");
        // Unset in the workflow: refused, naming the rig.yml key to map.
        StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => new ArenaLayout("", "left")).Message, "ledArena.main.tiles");
        StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => new ArenaLayout("tile01", " ")).Message, "ledArena.main.spoutTiles");
        StringAssert.Contains(Assert.ThrowsException<InvalidOperationException>(() => System.Reactive.Linq.Observable.Wait(new CheckTaskAtGo { SpoutValves = "left" }.Process(System.Reactive.Linq.Observable.Return(Fixture.Text())))).Message, "tiles are unset");
    }

    [TestMethod]
    public void EachConditionSetsItsOwnTileSoNoTileIsDrawnApartFromItsTarget()
    {
        // With the task's list, half a right condition's trials would light tile06 and reward the right spout: refused, once.
        var both = Fixture.Text(@"(?m)^    tile: \[tile06\]", "    tile: [tile06, tile22]");
        var refusal = Fixture.Refusal(Fixture.Text(@"set: \{ target: right, visualStimulus.tile: \[tile22\] \}", "set: { target: right, visualStimulus.red: [0, 255] }"));
        StringAssert.Contains(refusal, "trialConditions[1] (right): " + TrialDraw.TileWithTarget);
        Assert.AreEqual(1, Regex.Matches(refusal, "needs visualStimulus.tile").Count, refusal);
        // A condition's own list is its target's cues, and its tile need not be the spout's: each trial lights one of them.
        var rules = Fixture.Rules(Fixture.Text(@"visualStimulus.tile: \[tile22\]", "visualStimulus.tile: [tile22, tile03]"));
        var tiles = Enumerable.Range(0, 200).Select(_ => rules.Draw(null)).GroupBy(t => t.target).ToDictionary(g => g.Key, g => g.Select(t => t.stimulusTile).Distinct().OrderBy(t => t).ToArray());
        CollectionAssert.AreEqual(new[] { "tile06" }, tiles[TargetWords.Left]);
        CollectionAssert.AreEqual(new[] { "tile03", "tile22" }, tiles[TargetWords.Right]);
        Fixture.Rules(both);
    }

    [TestMethod]
    public void AConditionsBadTileOrTargetIsSaidOnceHoweverManyCombinationsItHas()
    {
        var refusal = Fixture.Refusal(Fixture.Text(@"visualStimulus.tile: \[tile22\]", "visualStimulus.tile: [tile99], visualStimulus.red: [0, 64, 128, 255]"));
        Assert.AreEqual(1, Regex.Matches(refusal, "tile99").Count, refusal);
        StringAssert.Contains(refusal, "trialConditions[1] (right): visualStimulus.tile tile99 is not a tile");
        var noRight = new ArenaLayout(Fixture.Arena.TileList, "left");
        var target = Fixture.Refusal(Fixture.Text(@"visualStimulus.tile: \[tile22\]", "visualStimulus.tile: [tile22], visualStimulus.red: [0, 64, 128, 255]"), noRight);
        Assert.AreEqual(1, Regex.Matches(target, "target right has no entry").Count, target);
    }

    [TestMethod]
    public void EachTrialDrawsItsConditionsTileAndTheSameSeedTheSameTrials()
    {
        var rules = Fixture.Rules(Fixture.Text());
        var again = Fixture.Rules(Fixture.Text());
        var trials = Enumerable.Range(0, 400).Select(_ => rules.Draw(null)).ToList();
        var copies = Enumerable.Range(0, 400).Select(_ => again.Draw(null)).ToList();
        CollectionAssert.AreEqual(trials.Select(t => t.target + t.itiSeconds).ToList(), copies.Select(t => t.target + t.itiSeconds).ToList());
        foreach (var t in trials)
        {
            Assert.AreEqual(t.target == TargetWords.Left ? "tile06" : "tile22", t.stimulusTile);
            Assert.AreEqual(t.target, t.trialType);
            Assert.AreEqual(t.target == TargetWords.Left ? 0 : 1, t.trialConditionId);
            Assert.AreEqual(3.0, t.rewardOfferedUl);
            Assert.IsTrue(t.itiSeconds >= 3.0 && t.itiSeconds <= 3.5);
            Assert.AreEqual(255, t.stimulusRed + t.stimulusGreen + t.stimulusBlue - 510);
            Assert.AreEqual("tile17", t.startZoneTile);
            Assert.AreEqual(0.2, t.startZoneDwellSeconds);
        }
        var left = trials.Count(t => t.target == TargetWords.Left);
        Assert.IsTrue(left > 150 && left < 250, "weights 10 and 10: " + left + " of 400 left");
        CollectionAssert.AreEqual(Enumerable.Range(1, 400).ToList(), trials.Select(t => t.trialNumber).ToList());
        Assert.AreEqual("tile17", rules.CurrentStartZone.Tile, "the start zone of the trial drawn last");
    }

    [TestMethod]
    public void AStartTileNullIsNoStartZoneInTheTaskOrACondition()
    {
        // The task's start tile null: every trial starts wherever the mouse is; its row's startZoneTile empty, dwell NaN.
        var rules = Fixture.Rules(Fixture.Text(@"tile: \[tile17\]", "tile: [null]"));
        var t = rules.Draw(null);
        Assert.AreEqual("", t.startZoneTile);
        Assert.IsTrue(double.IsNaN(t.startZoneDwellSeconds));
        Assert.IsTrue(rules.CurrentStartZone.IsOff);
        var row = rules.ResponseEnd(t, Fixture.Times(8, 3)).Row.Value;
        Assert.AreEqual("", row.startZoneTile);
        Assert.IsTrue(double.IsNaN(row.startZoneDwellSeconds));
        // A condition's own: its trials have none, the other's keep the task's tile17; both are combinations.
        var mixed = Fixture.Rules(Fixture.Text(@"set: \{ target: right, ", "set: { target: right, startZone.tile: [null], "));
        foreach (var trial in Enumerable.Range(0, 50).Select(_ => mixed.Draw(null)))
        {
            Assert.AreEqual(trial.target == TargetWords.Right ? "" : "tile17", trial.startZoneTile);
            Assert.AreEqual(trial.target == TargetWords.Right, double.IsNaN(trial.startZoneDwellSeconds));
        }
        // Only a tile the rig lacks is refused, never null.
        StringAssert.Contains(Fixture.Refusal(Fixture.Text(@"tile: \[tile17\]", "tile: [null, tile26]")), "startZone.tile tile26 is not a tile");
    }

    [TestMethod]
    public void TheColourIsScaledByBrightnessAndRounded()
    {
        Assert.AreEqual(128, TrialDraw.Scaled(255, 0.5));
        Assert.AreEqual(0, TrialDraw.Scaled(200, 0));
        Assert.AreEqual(255, TrialDraw.Scaled(255, 1));
        var rules = Fixture.Rules(Fixture.Text(@"brightness: \[1.0\]", "brightness: [0.5]", @"green: \[255\]", "green: [100]"));
        var t = rules.Draw(null);
        Assert.AreEqual(128, t.stimulusRed);
        Assert.AreEqual(50, t.stimulusGreen);
        Assert.AreEqual(t.stimulusTile, t.Light.Tile);
        Assert.AreEqual(50, t.Light.Green);
    }

    [TestMethod]
    public void TheTimingIsTheTaskFiles()
    {
        // The task file's lick quiet wait and response delay, on by default (the dome task's delay, 0.5 s).
        var rules = Fixture.Rules(Fixture.Text());
        var t = rules.Draw(null);
        var timing = rules.Timing(t);
        Assert.AreEqual(t.itiSeconds, timing.ItiSeconds);
        Assert.AreEqual(1.0, timing.LickQuietSeconds);
        Assert.AreEqual(0.5, timing.ResponseDelaySeconds);
        var off = Fixture.Rules(Fixture.Text(@"lickQuietSeconds: \[1.0\]", "lickQuietSeconds: [0]", @"stimulusToResponseWindowSeconds: \[0.5\]", "stimulusToResponseWindowSeconds: [0.25]"));
        Assert.AreEqual(0.0, off.Timing(off.Draw(null)).LickQuietSeconds);
        Assert.AreEqual(0.25, off.Timing(off.Draw(null)).ResponseDelaySeconds);
        Assert.AreEqual(5.0, timing.ResponseWindowSeconds);
        Assert.IsTrue(double.IsNaN(timing.StimulusDurationSeconds));
        Assert.AreEqual(0.0, timing.ResponseToStimulusOffSeconds);
        Assert.IsFalse(timing.ResponseWindowAlwaysFull, "a choice ends the trial");
        Assert.IsFalse(timing.Laser);
        Assert.AreEqual(0, timing.LaserToStimulusSeconds);
    }

    [TestMethod]
    public void EachOutcomeRewardsOrPenalisesAtTheTargetsValve()
    {
        var rules = Fixture.Rules(Fixture.Text(@"(?ms)^    noResponse:.*?(?=^  startZone:)", "    noResponse:\n      timeoutSeconds: [4.0]\n      sound:\n        levelDbfs: [mute]\n      flash:\n        brightness: [0]\n        rateHz: [10]\n"));
        var t = rules.Draw(null);
        var updates = new List<TileLight>();
        Assert.IsNull(rules.Lick(t, 0, Fixture.Times(3.1, 3.2), updates), "a lick before the window does not count");
        var target = t.target == TargetWords.Left ? 0 : 1;

        var correct = rules.Lick(t, target, Fixture.Times(3.5, 3.0), updates);
        Assert.AreEqual(TrialOutcomes.Correct, correct.Row.Value.outcome);
        Assert.AreEqual(t.target, correct.Row.Value.choice);
        Assert.AreEqual(3.5, correct.Row.Value.choiceTime);
        Assert.AreEqual(t.target, correct.Reward.Item1, "the valve rig.yml names as the target");
        Assert.AreEqual(3.0, correct.Reward.Item2);
        Assert.IsTrue(correct.Rewarded && !correct.Penalised);
        Assert.AreEqual(0.0, correct.PenaltyTimeoutSeconds);

        var incorrect = rules.Lick(t, 1 - target, Fixture.Times(3.5, 3.0), updates);
        Assert.AreEqual(TrialOutcomes.Incorrect, incorrect.Row.Value.outcome);
        Assert.AreEqual(1 - target == 0 ? Choice.Left : Choice.Right, incorrect.Row.Value.choice);
        Assert.IsNull(incorrect.Reward);
        Assert.IsTrue(incorrect.Penalised && !incorrect.Rewarded);
        Assert.AreEqual(2.0, incorrect.PenaltyTimeoutSeconds, "penalty.incorrect's");
        Assert.IsTrue(double.IsNaN(incorrect.PenaltyLevelDbfs), "mute");
        Assert.IsFalse(incorrect.PenaltyFlash.Plays);

        var miss = rules.ResponseEnd(t, Fixture.Times(8.0, 3.0));
        Assert.AreEqual(TrialOutcomes.NoResponse, miss.Row.Value.outcome);
        Assert.AreEqual(Choice.NoResponse, miss.Row.Value.choice);
        Assert.IsTrue(double.IsNaN(miss.Row.Value.choiceTime));
        Assert.AreEqual(4.0, miss.PenaltyTimeoutSeconds, "penalty.noResponse's");
        Assert.AreEqual(8.0, miss.Row.Harp());
    }

    [TestMethod]
    public void AnAutoRewardTrialsMissIsRewardedAtTheTargetsValve()
    {
        // Every trial auto-rewarded: penalty.noResponse may be null, as no miss is penalised.
        var rules = Fixture.Rules(Fixture.Text(@"autoRewardProbability: \[0.0\]", "autoRewardProbability: [1.0]", @"(?ms)^    noResponse:.*?(?=^  startZone:)", "    noResponse: null\n"));
        var t = rules.Draw(null);
        Assert.IsTrue(t.autoReward);
        var miss = rules.ResponseEnd(t, Fixture.Times(8.0, 3.0));
        var row = miss.Row.Value;
        Assert.AreEqual(TrialOutcomes.Auto, row.outcome);
        Assert.AreEqual(Choice.NoResponse, row.choice);
        Assert.IsTrue(row.autoReward && row.rewarded && !row.penalised);
        Assert.AreEqual(0.0, row.penaltyTimeoutSeconds);
        Assert.AreEqual(t.target, miss.Reward.Item1, "at the target's valve");
        Assert.AreEqual(3.0, miss.Reward.Item2);
        Assert.AreEqual(0, rules.Draw(miss).repeatCount, "an auto trial is never repeated, even on notCorrect");
        // A lick keeps its outcome: at the other spout incorrect, penalised.
        var t2 = rules.Draw(null);
        var wrong = rules.Lick(t2, t2.target == TargetWords.Left ? 1 : 0, Fixture.Times(3.5, 3.0), new List<TileLight>());
        Assert.AreEqual(TrialOutcomes.Incorrect, wrong.Row.Value.outcome);
        Assert.IsTrue(wrong.Penalised && !wrong.Rewarded && wrong.Row.Value.autoReward);
        // Drawn per trial with autoRewardProbability; 0, the task file's, never.
        var half = Fixture.Rules(Fixture.Text(@"autoRewardProbability: \[0.0\]", "autoRewardProbability: [0.5]"));
        var auto = Enumerable.Range(0, 400).Count(_ => half.Draw(null).autoReward);
        Assert.IsTrue(auto > 150 && auto < 250, auto + " of 400");
        var never = Fixture.Rules(Fixture.Text());
        Assert.IsFalse(Enumerable.Range(0, 100).Any(_ => never.Draw(null).autoReward));
        Assert.AreEqual(TrialOutcomes.NoResponse, never.ResponseEnd(never.Draw(null), Fixture.Times(8.0, 3.0)).Row.Value.outcome);
        StringAssert.Contains(Fixture.Refusal(Fixture.Text(@"autoRewardProbability: \[0.0\]", "autoRewardProbability: [1.5]")), "autoRewardProbability is 1.5, not from 0 to 1");
    }

    [TestMethod]
    public void ATrialIsRepeatedAfterTheOutcomeRepeatOnNamesAtMostMaxRepeatsTimes()
    {
        var rules = Fixture.Rules(Fixture.Text(@"maxRepeats: 5 ", "maxRepeats: 2 "));
        var first = rules.Draw(null);
        TrialOutcome previous = rules.ResponseEnd(first, Fixture.Times(8, 3));
        var repeat = rules.Draw(previous);
        Assert.AreEqual(1, repeat.repeatCount);
        Assert.AreEqual(first.stimulusTile, repeat.stimulusTile);
        Assert.AreEqual(2, repeat.trialNumber);
        var second = rules.Draw(rules.Lick(repeat, repeat.target == TargetWords.Left ? 1 : 0, Fixture.Times(3.5, 3), new List<TileLight>()));
        Assert.AreEqual(2, second.repeatCount);
        var fresh = rules.Draw(rules.ResponseEnd(second, Fixture.Times(8, 3)));
        Assert.AreEqual(0, fresh.repeatCount, "at most maxRepeats in a row");
        var afterCorrect = rules.Draw(rules.Lick(fresh, fresh.target == TargetWords.Left ? 0 : 1, Fixture.Times(3.5, 3), new List<TileLight>()));
        Assert.AreEqual(0, afterCorrect.repeatCount);
    }

    [TestMethod]
    public void AWholeTrialRunsThroughTheLoopHeldByTheStartGate()
    {
        var rules = Fixture.Rules(Fixture.Text());
        var clock = new Subject<double>();
        var left = new Subject<bool>();
        var right = new Subject<bool>();
        var gate = new Subject<bool>();
        var positions = new Subject<PositionSample>();
        var events = new List<TrialEvent<Trial, TileLight, TrialOutcome>>();
        var lights = new List<TileLight>();
        var run = new RunTrials().Process(new BehaviorSubject<TrialRules>(rules), clock, left, right, gate, positions);
        var published = System.Reactive.Linq.Observable.Publish(run);
        published.Subscribe(events.Add, e => { throw e; });
        new ArenaLights().Process(published).Subscribe(lights.Add);
        published.Connect();

        Func<double, double, double> tick = (from, to) =>
        {
            for (var ms = (int)Math.Round(from * 1000); ms <= (int)Math.Round(to * 1000); ms++) clock.OnNext(ms / 1000.0);
            return to;
        };
        gate.OnNext(false);
        tick(0, 5);
        var iti = events.Single(e => e.Kind == TrialEventKind.Iti);
        Assert.IsFalse(events.Any(e => e.Kind == TrialEventKind.Start), "the gate holds the trial");
        positions.OnNext(new PositionSample(5.0, 1, 120.5, 64.25, 300, true));
        gate.OnNext(true);
        tick(5.001, 5.01);
        var start = events.Single(e => e.Kind == TrialEventKind.Start);
        Assert.IsTrue(start.Seconds >= 5.0 && start.Seconds <= 5.002, "starts once the gate opens: " + start.Seconds);
        var light = events.Single(e => e.Kind == TrialEventKind.Update).Update;
        Assert.AreEqual(iti.Trial.stimulusTile, light.Tile);
        Assert.AreEqual(2, lights.Count);
        Assert.IsTrue(lights[0].IsOff, "every tile off at the first event");
        Assert.AreSame(light, lights[1]);

        // The response window opens stimulusToResponseWindowSeconds (0.5 s) after the stimulus.
        tick(5.011, 5.55);
        (iti.Trial.target == TargetWords.Left ? left : right).OnNext(true);
        tick(5.551, 5.56);
        var outcome = events.Single(e => e.Kind == TrialEventKind.Outcome).Outcome;
        var row = outcome.Row.Value;
        Assert.AreEqual(TrialOutcomes.Correct, row.outcome);
        Assert.AreEqual(1, row.trialNumber);
        Assert.AreEqual(iti.Seconds, row.itiStartTime);
        Assert.AreEqual(iti.Trial.itiSeconds, row.itiSeconds);
        Assert.AreEqual(start.Seconds - (row.itiStartTime + row.itiSeconds), row.quietWaitSeconds, 1e-9, "the gate's hold is quiet wait");
        Assert.IsTrue(row.quietWaitSeconds > 1.4, "held from about 3.5 s to 5 s: " + row.quietWaitSeconds);
        Assert.AreEqual(120.5, row.mouseXPixels);
        Assert.AreEqual(64.25, row.mouseYPixels);
        Assert.AreEqual(row.outcomeTime, row.stimulusOffTime, "off at the response (responseToStimulusOffSeconds 0)");
        Assert.IsTrue(events.Any(e => e.Kind == TrialEventKind.StimulusOff));
        Assert.AreEqual(3, lights.Count);
        Assert.IsTrue(lights[2].IsOff, "every tile off at StimulusOff");
        Assert.AreEqual(2, events.Count(e => e.Kind == TrialEventKind.Iti), "the next trial's interval began at the outcome");
    }

    [TestMethod]
    public void AStopRequestEndsTheTrialsWithEveryTileOff()
    {
        var rules = Fixture.Rules(Fixture.Text());
        var clock = new Subject<double>();
        var gate = new BehaviorSubject<bool>(true);
        var stop = false;
        var events = new List<TrialEvent<Trial, TileLight, TrialOutcome>>();
        var lights = new List<TileLight>();
        var completed = false;
        var run = new RunTrials().Process(new BehaviorSubject<TrialRules>(rules), clock, new Subject<bool>(), new Subject<bool>(),
            gate, new Subject<PositionSample>(), () => stop);
        var published = System.Reactive.Linq.Observable.Publish(run);
        published.Subscribe(events.Add, e => { throw e; }, () => completed = true);
        new ArenaLights().Process(published).Subscribe(lights.Add);
        published.Connect();

        for (var ms = 0; ms <= 4000; ms++) clock.OnNext(ms / 1000.0);
        Assert.IsTrue(events.Any(e => e.Kind == TrialEventKind.Start), "a trial is running");
        stop = true;
        for (var ms = 4001; ms <= 6000 && !completed; ms++) clock.OnNext(ms / 1000.0);
        Assert.IsTrue(events.Any(e => e.Kind == TrialEventKind.Stopping), "the stop request reaches the loop");
        Assert.IsTrue(lights.Last().IsOff, "every tile off at the stop");
    }

    // A loop on the rules with the start gate open, driven a 1 ms tick at a time, every event in Events.
    sealed class Loop
    {
        public readonly List<TrialEvent<Trial, TileLight, TrialOutcome>> Events = new List<TrialEvent<Trial, TileLight, TrialOutcome>>();
        public readonly Subject<bool> Left = new Subject<bool>();
        public readonly Subject<bool> Right = new Subject<bool>();
        readonly Subject<double> clock = new Subject<double>();
        int next;

        public Loop(TrialRules rules)
        {
            new RunTrials().Process(new BehaviorSubject<TrialRules>(rules), clock, Left, Right, new BehaviorSubject<bool>(true), new Subject<PositionSample>(), () => false)
                .Subscribe(Events.Add, e => { throw e; });
        }

        /// <summary>Every tick up to and including <paramref name="seconds"/>.</summary>
        public void To(double seconds)
        {
            for (; next <= (int)Math.Round(seconds * 1000); next++) clock.OnNext(next / 1000.0);
        }

        /// <summary>A touch and release of a spout at the last tick given.</summary>
        public void Lick(Subject<bool> spout)
        {
            spout.OnNext(true);
            spout.OnNext(false);
        }

        public TrialEvent<Trial, TileLight, TrialOutcome> First(TrialEventKind kind)
        {
            return Events.FirstOrDefault(e => e.Kind == kind);
        }
    }

    // The interval fixed at 3 s, so a test can time a lick against its end.
    static readonly string[] FixedIti = { @"itiMaxSeconds: \[3.5\]", "itiMaxSeconds: [3.0]" };

    [TestMethod]
    public void TheLickQuietWaitHoldsTheStartUntilBothSpoutsHaveRestedItsLength()
    {
        // lickQuietSeconds 1.0, the interval 0 to 3 s: a lick released at 2.000 s holds nothing, one at 2.001 s holds the
        // start to 3.001 s, and the hold is the row's quietWaitSeconds.
        foreach (var lick in new[] { 2.0, 2.001, 2.5 })
        {
            var loop = new Loop(Fixture.Rules(Fixture.Text(FixedIti)));
            loop.To(lick);
            loop.Lick(loop.Left);
            loop.To(4);
            var start = loop.First(TrialEventKind.Start);
            Assert.IsNotNull(start, "a trial starts once the spouts have rested 1 s");
            Assert.AreEqual(Math.Max(3.0, lick + 1.0), start.Seconds, 1e-9, "a lick at " + lick);
            loop.To(start.Seconds + 0.5);
            loop.Lick(start.Trial.target == TargetWords.Left ? loop.Left : loop.Right);
            loop.To(start.Seconds + 0.6);
            var row = loop.First(TrialEventKind.Outcome).Outcome.Row.Value;
            Assert.AreEqual(Math.Max(0, lick - 2.0), row.quietWaitSeconds, 1e-9);
        }
        // Licking on through the interval holds the start for as long.
        var drinking = new Loop(Fixture.Rules(Fixture.Text(FixedIti)));
        for (var s = 0.1; s < 5.0; s += 0.15)
        {
            drinking.To(s);
            drinking.Lick(drinking.Right);
        }
        drinking.To(5.8);
        Assert.IsNull(drinking.First(TrialEventKind.Start), "no trial while the mouse keeps licking");
    }

    [TestMethod]
    public void LicksCountOnlyFromTheResponseDelaysEnd()
    {
        // stimulusToResponseWindowSeconds 0.5: the stimulus at 3 s, a lick at 3.499 s is no choice, the next at 3.500 s is.
        var loop = new Loop(Fixture.Rules(Fixture.Text(FixedIti)));
        loop.To(3.0);
        var stimulus = loop.First(TrialEventKind.Stimulus);
        Assert.AreEqual(3.0, stimulus.Seconds, 1e-9);
        var trial = loop.First(TrialEventKind.Start).Trial;
        var wrong = trial.target == TargetWords.Left ? loop.Right : loop.Left;
        loop.To(3.499);
        loop.Lick(wrong);
        Assert.IsNull(loop.First(TrialEventKind.Outcome), "a lick in the response delay is not counted");
        loop.To(3.5);
        loop.Lick(trial.target == TargetWords.Left ? loop.Left : loop.Right);
        var row = loop.First(TrialEventKind.Outcome).Outcome.Row.Value;
        Assert.AreEqual(TrialOutcomes.Correct, row.outcome, "the first lick in the window decides, not the one in the delay");
        Assert.AreEqual(3.5, row.choiceTime, 1e-9);
    }

    [TestMethod]
    public void AWrongOrMissedTrialRepeatsUpToTheTaskFilesFiveTimes()
    {
        // repeatOn notCorrect, maxRepeats 5: a trial answered wrong or missed is drawn again, the same target and tile,
        // repeatCount 1 to 5, then a new draw; correct ends the run.
        var rules = Fixture.Rules(Fixture.Text());
        var trial = rules.Draw(null);
        var wrong = trial.target == TargetWords.Left ? 1 : 0;
        for (var n = 1; n <= 5; n++)
        {
            var outcome = n % 2 == 0 ? rules.ResponseEnd(trial, Fixture.Times(8, 3.5)) : rules.Lick(trial, wrong, Fixture.Times(4, 3.5), new List<TileLight>());
            var repeat = rules.Draw(outcome);
            Assert.AreEqual(n, repeat.repeatCount);
            Assert.AreEqual(trial.target, repeat.target);
            Assert.AreEqual(trial.stimulusTile, repeat.stimulusTile);
            Assert.AreEqual(trial.trialCombinationId, repeat.trialCombinationId);
            Assert.AreEqual(n, outcome.Row.Value.repeatCount + 1, "the row's repeatCount is the trial's own");
            trial = repeat;
        }
        Assert.AreEqual(0, rules.Draw(rules.Lick(trial, wrong, Fixture.Times(4, 3.5), new List<TileLight>())).repeatCount, "after the fifth repeat, a new draw");
        var fresh = rules.Draw(null);
        Assert.AreEqual(0, rules.Draw(rules.Lick(fresh, fresh.target == TargetWords.Left ? 0 : 1, Fixture.Times(4, 3.5), new List<TileLight>())).repeatCount);
    }

    // The curriculum's correctRate as app-rig-control works it out (curriculum._value), with this task's words (its view:
    // correct is outcome correct, auto is outcome auto) and leaveOut [repeats, autoRewarded]: correct over the trials left.
    static double CorrectRate(IEnumerable<TrialRow> rows, bool leaveOut)
    {
        var kept = rows.Where(r => !leaveOut || (r.repeatCount == 0 && r.outcome != TrialOutcomes.Auto)).ToList();
        return kept.Count(r => r.outcome == TrialOutcomes.Correct) / (double)kept.Count;
    }

    // Stage 0's values (the starter curriculum's Spout Association): no start zone, half the trials auto-rewarded, a 30 s window.
    static readonly string[] StageZero = { @"tile: \[tile17\]", "tile: [null]", @"autoRewardProbability: \[0.0\]", "autoRewardProbability: [0.5]",
        @"responseWindowSeconds: \[5.0\]", "responseWindowSeconds: [30]" };

    // A mouse's choice on each trial: the spout (0 left, 1 right), -1 for none; given the trial and the last outcome's row.
    static List<TrialRow> Run(Func<Trial, TrialRow, int> choose, int trials)
    {
        var rules = Fixture.Rules(Fixture.Text(StageZero));
        var rows = new List<TrialRow>();
        TrialOutcome last = null;
        for (var i = 0; i < trials; i++)
        {
            var trial = rules.Draw(last);
            var spout = choose(trial, last == null ? null : last.Row.Value);
            last = spout < 0 ? rules.ResponseEnd(trial, Fixture.Times(33.5, 3.5)) : rules.Lick(trial, spout, Fixture.Times(4, 3.5), new List<TileLight>());
            rows.Add(last.Row.Value);
        }
        return rows;
    }

    [TestMethod]
    public void AMouseParkedAtOneSpoutNoLongerPassesStageZero()
    {
        const double Criterion = 0.7;   // stage 0's correctRate in the starter curriculum, as the dome's stages 1 to 4
        // Parked at the left spout, licking every trial: a new draw is right half the time, its repeats all wrong.
        var parked = Run((t, last) => 0, 2000);
        var rate = CorrectRate(parked, true);
        Assert.IsTrue(rate > 0.45 && rate < 0.55 && rate < Criterion, "parked: " + rate);
        Assert.IsTrue(parked.Count(r => r.repeatCount > 0) > 500, "every right trial repeats");
        // Win-stay, lose-shift: a repeat answers right once the side is known, so counting repeats would lift it to about 2/3.
        var shifter = Run((t, last) => last == null ? 0 : (last.outcome == TrialOutcomes.Correct) == (last.choice == Choice.Left) ? 0 : 1, 2000);
        Assert.IsTrue(CorrectRate(shifter, false) > 0.6, "with repeats counted: " + CorrectRate(shifter, false));
        Assert.IsTrue(CorrectRate(shifter, true) < 0.55, "repeats left out: " + CorrectRate(shifter, true));
        // An auto trial (a miss, rewarded) is left out: a mouse that never licks scores 0 on the misses that were not auto.
        var idle = Run((t, last) => -1, 200);
        Assert.IsTrue(idle.Any(r => r.outcome == TrialOutcomes.Auto) && idle.All(r => r.outcome != TrialOutcomes.Correct));
        Assert.AreEqual(0.0, CorrectRate(idle, true));
        // A mouse that follows the lit tile passes.
        Assert.AreEqual(1.0, CorrectRate(Run((t, last) => t.target == TargetWords.Left ? 0 : 1, 200), true));
    }
}

static class TimestampedHarp
{
    public static double Harp(this Bonsai.Harp.Timestamped<TrialRow> row)
    {
        return row.Seconds;
    }
}
