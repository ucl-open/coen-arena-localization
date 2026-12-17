using Bonsai;
using CoenRigs.Core;
using CoenRigs.Devices;
using CoenRigs.Trials;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using UclOpenCoenArenaLocalizationTask;
using BuiltTrialCondition = CoenRigs.Trials.BuiltTrialCondition<UclOpenCoenArenaLocalizationTask.UclOpenCoenArenaLocalizationTaskParameters>;
using TaskParameters = UclOpenCoenArenaLocalizationTask.UclOpenCoenArenaLocalizationTaskParameters;
using LabEvent = CoenRigs.Trials.TrialEvent<Trial, TileLight, TrialOutcome>;

// The tests build a trial by hand with its combination's values (Trial.values), as every drawn trial has them.
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Extensions.Tests")]

/// <summary>One trial as drawn: the lab's conditioned trial (CoenRigs.Trials ConditionedTrial: trialNumber, trialType,
/// trialConditionId, trialCombinationId, itiSeconds, rewardOfferedUl, autoReward) and this task's own; its fields are named as the trial
/// log's columns. Every other value is its combination's (values), read per trial.</summary>
public class Trial : ConditionedTrial
{
    public string target;                 // left or right (TargetWords), the spout and valve it rewards
    public int repeatCount;               // 0 for a new draw
    public string stimulusTile;           // the tile lit, by its rig.yml name
    public int stimulusRed;               // its colour after brightness, each 0 to 255
    public int stimulusGreen;
    public int stimulusBlue;
    public string startZoneTile;          // the tile the mouse waits in before the trial starts; empty with no start zone
    public double startZoneDwellSeconds;  // how long, without a break; NaN with no start zone
    public double mouseXPixels = double.NaN;  // where the camera last found the mouse at the stimulus, NaN if not found
    public double mouseYPixels = double.NaN;
    internal TaskParameters values;       // its combination's values, which the rules read per trial

    /// <summary>What the arena shows at the stimulus: the trial's tile at its colour.</summary>
    public TileLight Light { get { return new TileLight(stimulusTile, stimulusRed, stimulusGreen, stimulusBlue); } }

    /// <summary>Where the mouse must wait for the trial to start (StartZone reads it from TrialRules.CurrentStartZone).</summary>
    public StartZoneSpec StartZoneSpec { get { return new StartZoneSpec(startZoneTile, startZoneDwellSeconds); } }

    public Trial Clone()
    {
        var copy = (Trial)MemberwiseClone();
        copy.mouseXPixels = double.NaN;
        copy.mouseYPixels = double.NaN;
        return copy;
    }
}

/// <summary>The target column's words, the task file's spelling: the spouts, as rig.yml's reward valves name them.</summary>
public static class TargetWords
{
    public const string Left = "left";
    public const string Right = "right";
}

/// <summary>What the mouse chose (the choice column): the spout of its first lick in the response window, or noResponse
/// when the window closed with none (summarise-experiment's word for a miss).</summary>
public static class Choice
{
    public const string Left = "left";
    public const string Right = "right";
    public const string NoResponse = "noResponse";
}

[Combinator]
[Description("Reads the task file's text into the task (CoenRigs.Core TaskYaml.Read): as DeserializeFromYaml, but a trial condition's set values keep their YAML types, so Settings_Task logs them as such.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class ReadTask
{
    public IObservable<UclOpenCoenArenaLocalizationTaskLogic> Process(IObservable<string> source)
    {
        return source.Select(text => TaskYaml.Read<UclOpenCoenArenaLocalizationTaskLogic>(text));
    }
}

[Combinator]
[Description("Checks the task at Go and gives the trials' rules (TrialRules, tested C#): curriculum is present and well formed, each trial condition builds, the draw's rules hold for the task and every condition (TrialDraw.CheckTask), and every tile and target is the rig's (Tiles, SpoutValves: rig.yml's ledArena.main, mapped in the workflow). Input: the task file's text. Stops the workflow naming every problem.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class CheckTaskAtGo
{
    [Description("The rig's tiles, comma separated (rig.yml's ledArena.main.tiles, mapped from LedArena-Main); blank, unset, is refused at Go.")]
    public string Tiles { get; set; }

    [Description("The valves rig.yml's ledArena.main.spoutTiles names a tile for, comma separated (left, right; mapped from LedArena-Main); blank, unset, is refused at Go.")]
    public string SpoutValves { get; set; }

    public IObservable<TrialRules> Process(IObservable<string> source)
    {
        return source.Take(1).Select(text => new TrialRules(text, new ArenaLayout(Tiles, SpoutValves)));
    }
}

/// <summary>The draw's state and rules, apart from Bonsai so a test can run them.</summary>
public class TrialDraw
{
    /// <summary>What the draw reads from the task schema (TaskSchema.Generated.cs).</summary>
    public static readonly ConditionsSchema Schema = new ConditionsSchema(TaskSchema.ExperimentFields, TaskSchema.ListFields, TaskSchema.MaxCombinations, TaskSchema.TrialTypes);

    /// <summary>The shortest outcome to next interval a trial can have (CoenRigs.Trials StimulusTiming): 0, as a correct
    /// choice is rewarded with no timeout (task.py's same 0).</summary>
    public const double MinOutcomeToItiSeconds = 0;

    readonly TaskParameters task;
    readonly List<BuiltTrialCondition> conditions;
    readonly Random random;
    Trial last;
    int drawn;

    /// <summary>The seed the random stream started from: the task's rngSeed, or one drawn when it is null.</summary>
    public int Seed { get; private set; }

    /// <summary>The task as the file gives it, before any condition's set.</summary>
    public TaskParameters Task { get { return task; } }

    /// <summary>The conditions as built at Go, in trialConditions' order.</summary>
    public IList<BuiltTrialCondition> Conditions { get { return conditions; } }

    /// <summary>The draw of a task file's text (as rig-control wrote it at launch) on the rig's arena; throws naming every problem.</summary>
    public TrialDraw(string taskText, ArenaLayout arena)
    {
        conditions = CheckTask(taskText, arena, out task);
        Seed = RngSeed.Resolve(task.RngSeed);
        random = new Random(Seed);
    }

    /// <summary>The task the text holds and its conditions as drawn (CoenRigs.Trials TrialConditions.Build); throws unless the
    /// task file's curriculum is present and well formed and the task and every condition can be run on the rig's arena (every
    /// tile one of its tiles, every target a valve its spoutTiles names), naming every problem.</summary>
    public static List<BuiltTrialCondition> CheckTask(string taskText, ArenaLayout arena, out TaskParameters task)
    {
        if (arena == null) throw new ArgumentNullException("arena");
        task = TaskYaml.Read<UclOpenCoenArenaLocalizationTaskLogic>(taskText).TaskParameters;
        var curriculumProblem = CurriculumCheck.Problem(task.Curriculum);
        if (curriculumProblem != null) throw new InvalidOperationException("The task file's curriculum " + curriculumProblem + ": launch it from app-rig-control, which writes the stage's values and fills it.");
        var problems = new List<string>();
        Check(problems, task, arena, true);
        if (task.Target != null) problems.Add("target is each trial condition's (its set's target), not the task's");
        var built = problems.Count == 0 ? TrialConditions.Build(taskText, task, t => TaskYaml.Read<UclOpenCoenArenaLocalizationTaskLogic>(t).TaskParameters, Schema, problems) : null;
        if (built != null)
        {
            BetweenTrials(problems, built.Where(c => c.Weight > 0).SelectMany(c => c.Combinations).Select(m => m.Task).ToList());
            // Built only with no problem, so built[i] is trialConditions[i].
            for (int i = 0; i < built.Count; i++)
            {
                var condition = built[i];
                // What the condition's set fixes for every combination (its target, its tiles) is said once, by the condition.
                var once = new List<string>();
                if (!Sets(task.TrialConditions[i], "visualStimulus.tile")) once.Add(TileWithTarget);
                foreach (var combination in condition.Combinations)
                {
                    var own = new List<string>();
                    Check(own, combination.Task, arena, false);
                    once.AddRange(TileProblems(combination.Task, arena));
                    if (combination.Task.Target == null) once.Add("needs a target in its set");
                    else once.AddRange(new[] { arena.TargetProblem(TargetWord(combination.Task.Target.Value)) }.Where(p => p != null));
                    problems.AddRange(own.Select(p => condition.Where + (combination.Picks.Length == 0 ? "" : " with " + combination.Picks) + ": " + p));
                }
                problems.AddRange(once.Distinct().Select(p => condition.Where + ": " + p));
            }
        }
        if (problems.Count > 0) throw new InvalidOperationException("The task cannot be run: " + string.Join("; ", problems.Distinct()) + ".");
        return built;
    }

    /// <summary>The stimulus-off rules between a trial and the next, each drawn from any weighted combination (task.py
    /// _between_trials, StimulusTiming.BetweenTrialsProblems): the soonest outcome the response window's opening.</summary>
    static void BetweenTrials(List<string> problems, List<TaskParameters> tasks)
    {
        if (tasks.Count == 0) return;
        problems.AddRange(StimulusTiming.BetweenTrialsProblems(tasks.Select(t => t.Stimulus.DurationSeconds[0]), tasks.Select(t => t.TrialStructure.StimulusToResponseWindowSeconds[0]),
            tasks.Select(t => t.Stimulus.ResponseToStimulusOffSeconds[0]), tasks.Select(t => t.TrialStructure.ItiMinSeconds[0]), MinOutcomeToItiSeconds));
    }

    /// <summary>Each list field of the task (TaskSchema.ListFields) by path, with its entries (null when left out).</summary>
    internal static IEnumerable<KeyValuePair<string, System.Collections.IList>> Lists(TaskParameters task)
    {
        foreach (var path in TaskSchema.ListFields)
        {
            object at = task;
            var parts = path.Split('.');
            for (int i = 0; i < parts.Length && at != null; i++)
            {
                var name = char.ToUpperInvariant(parts[i][0]) + parts[i].Substring(1);
                var property = at.GetType().GetProperty(name);
                if (property == null) throw new InvalidOperationException("TaskSchema.ListFields names " + path + ", which the task's class has no " + name + " for");
                if (i == parts.Length - 1) yield return new KeyValuePair<string, System.Collections.IList>(path, (System.Collections.IList)property.GetValue(at, null));
                else at = property.GetValue(at, null);
            }
        }
    }

    // A sound level that must be mute: the arena has no speakers.
    static void Mute(List<string> problems, string path, IEnumerable<object> levels)
    {
        foreach (var entry in levels)
        {
            double level = 0;
            try { level = SoundLevels.Parse(entry); }
            catch (InvalidOperationException e) { problems.Add(path + ": " + e.Message); continue; }
            if (!double.IsNaN(level)) problems.Add(path + " must be mute: the arena has no speakers");
        }
    }

    static void PenaltyCost(List<string> problems, string block, PenaltyCost cost)
    {
        if (cost == null) { problems.Add(block + " must be given: every trial that is not correct is penalised"); return; }
        if (cost.Sound == null) problems.Add(block + ".sound must be given");
        else Mute(problems, block + ".sound.levelDbfs", cost.Sound.LevelDbfs);
        if (cost.Flash == null) problems.Add(block + ".flash must be given");
        else if (cost.Flash.Brightness.Any(b => b != 0)) problems.Add(block + ".flash.brightness must be 0: the arena has no projector");
        if (cost.TimeoutSeconds.Any(t => !(t >= 0) || double.IsInfinity(t))) problems.Add(block + ".timeoutSeconds must each be a finite number, 0 or more");
    }

    /// <summary>Why a condition with no visualStimulus.tile of its own is refused (task.py's same rule): its trials would draw the
    /// task's list, so a tile apart from the target. A condition's tile need not be its spout's (a tile is a cue).</summary>
    internal const string TileWithTarget = "needs visualStimulus.tile in its set, the tile or tiles its target's trials light: one drawn from the task's list would light apart from its target";

    // Whether a condition's set gives the dotted path (a set's keys are dotted paths; CoenRigs.Trials refuses a block).
    static bool Sets(ITrialCondition condition, string path)
    {
        var set = condition.Set as System.Collections.IDictionary;
        return set != null && set.Contains(path);
    }

    // Each tile the task lights or starts in that is not the rig's, naming it and listing the rig's.
    static IEnumerable<string> TileProblems(TaskParameters task, ArenaLayout arena)
    {
        return task.VisualStimulus.Tile.Select(t => arena.TileProblem("visualStimulus.tile", t))
            .Concat(task.StartZone.Tile.Where(t => t != null).Select(t => arena.TileProblem("startZone.tile", t))).Where(p => p != null);
    }

    // Bonsai reads the task file without pydantic, so what the draw needs is checked again here; x-rules are Python's alone
    // (task.py), but the repeats rule is checked here too. Every task value is a list: each entry is checked on its own, and the
    // rules between fields only where every list holds one entry, as in each combination, which CheckTask checks with this
    // same method, its tiles apart (tiles false: CheckTask names a condition's once).
    static void Check(List<string> problems, TaskParameters task, ArenaLayout arena, bool tiles)
    {
        if (task.Repeats == null || task.Stimulus == null || task.VisualStimulus == null || task.TrialStructure == null || task.Reward == null
            || task.Penalty == null || task.StartZone == null)
        {
            problems.Add("repeats, stimulus, visualStimulus, trialStructure, reward, penalty and startZone must be given");
            return;
        }
        var lists = Lists(task).ToList();
        var empty = lists.Where(l => l.Value == null || l.Value.Count == 0).Select(l => l.Key).ToList();
        if (empty.Count > 0)
        {
            problems.AddRange(empty.Select(path => path + " needs at least one entry"));
            return;
        }
        if (task.Repeats.MaxRepeats < 0) problems.Add("repeats.maxRepeats must be 0 or more");
        else if (task.Repeats.RepeatOn == RepeatOn.Never && task.Repeats.MaxRepeats > 0) problems.Add("repeats.repeatOn never needs repeats.maxRepeats 0");
        else if (task.Repeats.RepeatOn != RepeatOn.Never && task.Repeats.MaxRepeats == 0) problems.Add("repeats.maxRepeats 0 needs repeats.repeatOn never");
        var visual = task.VisualStimulus;
        if (tiles) problems.AddRange(TileProblems(task, arena));
        if (visual.Red.Concat(visual.Green).Concat(visual.Blue).Any(c => c < 0 || c > 255)) problems.Add("visualStimulus.red, green and blue must each be 0 to 255");
        if (visual.Brightness.Any(b => !(b >= 0 && b <= 1))) problems.Add("visualStimulus.brightness must each be 0 to 1");
        if (task.StartZone.DwellSeconds.Any(d => !(d >= 0 && d <= 10))) problems.Add("startZone.dwellSeconds must each be 0 to 10");
        Mute(problems, "reward.tone.levelDbfs", task.Reward.Tone == null ? new List<object>() : task.Reward.Tone.LevelDbfs);
        PenaltyCost(problems, "penalty.incorrect", task.Penalty.Incorrect);
        // A miss is penalised unless every trial is auto-rewarded (task.py's same rule), so penalty.noResponse may be null only then.
        if (task.Penalty.NoResponse != null) PenaltyCost(problems, "penalty.noResponse", task.Penalty.NoResponse);
        problems.AddRange(Penalties.Problems(task.AutoRewardProbability.Any(a => a < 1), task.Penalty.NoResponse != null));
        foreach (var probability in task.AutoRewardProbability) problems.AddRange(TaskBlocks.AutoRewardProblems(probability));
        var structure = task.TrialStructure;
        if (structure.StimulusToResponseWindowSeconds.Any(v => !(v >= 0) || double.IsInfinity(v))) problems.Add("trialStructure.stimulusToResponseWindowSeconds must each be a finite number, 0 or more");
        if (structure.ResponseWindowSeconds.Contains(null)) problems.Add("trialStructure.responseWindowSeconds must be given: this task's response window always closes");
        foreach (var window in structure.ResponseWindowSeconds)
        {
            foreach (var p in TaskBlocks.ResponseWindowProblems(window)) problems.Add("trialStructure." + p);
        }
        foreach (var seconds in structure.LickQuietSeconds)
        {
            foreach (var p in QuietWait.LickProblems(seconds)) problems.Add("trialStructure." + p);
        }
        var reward = task.Reward;
        foreach (var size in reward.SizeUl) problems.AddRange(TaskBlocks.RewardSizeProblems(size, LoadRewardLine.DefaultMaxRewardUl).Select(p => "reward." + p));

        // The rules between fields, on one combination's values (each list its one entry).
        if (lists.Any(l => l.Value.Count != 1)) return;
        foreach (var p in TaskBlocks.ItiProblems(structure.ItiMinSeconds[0], structure.ItiMaxSeconds[0])) problems.Add("trialStructure." + p);
        var duration = task.Stimulus.DurationSeconds[0];
        var after = task.Stimulus.ResponseToStimulusOffSeconds[0];
        var opening = structure.StimulusToResponseWindowSeconds[0];
        var window0 = structure.ResponseWindowSeconds[0];
        if (window0 != null)
        {
            // The soonest outcome is the window's opening (a lick there ends the trial); the shortest outcome to next interval 0.
            problems.AddRange(StimulusTiming.Problems(duration, after, structure.ItiMinSeconds[0], opening + window0.Value, opening, MinOutcomeToItiSeconds));
        }
        problems.AddRange(TaskBlocks.LargeRewardProblems(reward.SizeUl[0], reward.LargeMultiplier[0], reward.LargeProbability[0], LoadRewardLine.DefaultMaxRewardUl).Select(p => "reward." + p));
    }

    /// <summary>The next trial, after the last one's row (its outcome; null before the first).</summary>
    public Trial Next(TrialRow lastRow)
    {
        Trial trial;
        if (last != null && lastRow != null && ShouldRepeat(lastRow.outcome))
        {
            trial = last.Clone();
            trial.repeatCount = last.repeatCount + 1;
        }
        else
        {
            trial = New();
        }
        trial.trialNumber = ++drawn;
        // Every trial, a repeat too, draws its own interval.
        var structure = trial.values.TrialStructure;
        trial.itiSeconds = Uniform(structure.ItiMinSeconds[0], structure.ItiMaxSeconds[0]);
        last = trial;
        return trial;
    }

    // The repeat rule is the repeated trial's combination's (repeats.maxRepeats, repeats.repeatOn). An auto trial (an auto-reward
    // trial's miss, rewarded) never repeats: it is neither a noResponse nor a notCorrect.
    bool ShouldRepeat(string outcome)
    {
        var repeats = last.values.Repeats;
        if (last.repeatCount >= repeats.MaxRepeats) return false;
        switch (repeats.RepeatOn)
        {
            case RepeatOn.NotCorrect: return outcome != TrialOutcomes.Correct && outcome != TrialOutcomes.Auto;
            case RepeatOn.NoResponse: return outcome == TrialOutcomes.NoResponse;
            default: return false;
        }
    }

    Trial New()
    {
        // The condition by weight, then one of its combinations (every list pick), whose values the trial draws from.
        int index = WeightedCondition();
        var condition = conditions[index];
        var combination = condition.Combinations[condition.Combinations.Count == 1 ? 0 : random.Next(condition.Combinations.Count)];
        var p = combination.Task;
        var trial = new Trial
        {
            values = p,
            trialCombinationId = combination.Id,
            trialConditionId = index,
            trialType = condition.TrialType,
            target = TargetWord(p.Target.Value),
        };
        trial.autoReward = random.NextDouble() < p.AutoRewardProbability[0];
        var large = random.NextDouble() < p.Reward.LargeProbability[0];
        var size = p.Reward.SizeUl[0];
        trial.rewardOfferedUl = large ? size * p.Reward.LargeMultiplier[0] : size;
        var visual = p.VisualStimulus;
        trial.stimulusTile = visual.Tile[0];
        trial.stimulusRed = Scaled(visual.Red[0], visual.Brightness[0]);
        trial.stimulusGreen = Scaled(visual.Green[0], visual.Brightness[0]);
        trial.stimulusBlue = Scaled(visual.Blue[0], visual.Brightness[0]);
        // A start tile null is no start zone: the row's startZoneTile empty, its dwell NaN (unused, as trial-columns.yml's nanWhen says).
        var startTile = p.StartZone.Tile[0];
        trial.startZoneTile = startTile ?? "";
        trial.startZoneDwellSeconds = startTile == null ? double.NaN : p.StartZone.DwellSeconds[0];
        return trial;
    }

    /// <summary>The target column's word (TargetWords) for the task file's target.</summary>
    static string TargetWord(UclOpenCoenArenaLocalizationTask.Target target)
    {
        return target == UclOpenCoenArenaLocalizationTask.Target.Right ? TargetWords.Right : TargetWords.Left;
    }

    /// <summary>A colour channel after brightness: value times brightness, rounded half away from zero, 0 to 255.</summary>
    public static int Scaled(int value, double brightness)
    {
        return Math.Max(0, Math.Min(255, (int)Math.Round(value * brightness, MidpointRounding.AwayFromZero)));
    }

    /// <summary>The highest penalty level the conditions can draw (NaN: every one is mute here).</summary>
    public MaxSoundLevel MaxPenaltyLevel()
    {
        return MaxSoundLevel.Of(conditions, t => t.Penalty.Incorrect.Sound.LevelDbfs[0], t => t.Penalty.NoResponse == null ? null : t.Penalty.NoResponse.Sound.LevelDbfs[0]);
    }

    /// <summary>The penalty flashes the weighted conditions can draw (CoenRigs.Trials PenaltyFlashRules): none here.</summary>
    public PenaltyFlashRules PenaltyFlashes()
    {
        return PenaltyFlashRules.Of(conditions, t => TrialRow.Cost(PenaltyKind.Incorrect, t), t => t.Penalty.NoResponse == null ? null : TrialRow.Cost(PenaltyKind.NoResponse, t));
    }

    int WeightedCondition()
    {
        int draw = random.Next(conditions.Sum(c => c.Weight));
        for (int i = 0; i < conditions.Count; i++)
        {
            draw -= conditions[i].Weight;
            if (draw < 0) return i;
        }
        throw new InvalidOperationException("No trial condition drawn.");
    }

    double Uniform(double low, double high)
    {
        return low + random.NextDouble() * (high - low);
    }
}

/// <summary>A trial's outcome (lib-coen-rigs' TrialOutcome: its row, the reward at the target's valve, the timeout).</summary>
public class TrialOutcome : CoenRigs.Trials.TrialOutcome<TrialRow>
{
    TrialOutcome(TrialRow row, string instance, double penaltyLevelDbfs, double penaltyFlashRateHz) : base(row, instance, penaltyLevelDbfs, penaltyFlashRateHz) { }

    /// <summary>The outcome of <paramref name="choice"/> (TrialRow.Build): correct, and auto (an auto-reward trial's miss), reward
    /// rewardOfferedUl at the valve rig.yml names as the target (left or right); anything else is penalised at its kind's cost (TrialRow.Cost).</summary>
    public static TrialOutcome At(string choice, Trial trial, TrialTimes times)
    {
        var row = TrialRow.Build(choice, trial, times);
        var cost = row.penalised ? TrialRow.Cost(choice == Choice.NoResponse ? PenaltyKind.NoResponse : PenaltyKind.Incorrect, trial.values) : null;
        return cost == null ? new TrialOutcome(row, trial.target, double.NaN, CoenRigs.Trials.PenaltyFlash.DefaultRateHz) : new TrialOutcome(row, trial.target, cost.LevelDbfs, cost.Flash.RateHz);
    }
}

/// <summary>
/// The arena task's part of each trial, which lib-coen-rigs' TrialLoop runs (the interval, the lick quiet wait, the start
/// gate, the response window and the timeout are the loop's): the draw (TrialDraw), each trial's timing from the task file,
/// and the response rule. The stimulus lights the trial's tile (an Update event carrying its TileLight); the first lick in the
/// response window, stimulusToResponseWindowSeconds after the stimulus for responseWindowSeconds, is the choice (spout 0 left,
/// 1 right) and ends the trial: correct at the target's spout, else incorrect; none by the window's end is noResponse, or auto
/// on an auto-reward trial, rewarded at the target's spout. A lick before the window is not counted.
/// </summary>
public class TrialRules : ITrialRules<Trial, TileLight, TrialOutcome>
{
    readonly TrialDraw draw;
    volatile StartZoneSpec currentStartZone;
    readonly Subject<StartZoneSpec> startZoneDrawn = new Subject<StartZoneSpec>();
    volatile PositionSample position;

    /// <summary>The rules for a task file's text on the rig's arena (its tiles and spout valves); throws naming every problem.</summary>
    public TrialRules(string taskText, ArenaLayout arena)
    {
        draw = new TrialDraw(taskText, arena);
    }

    /// <summary>No laser in this task.</summary>
    public LaserTiming Laser { get { return null; } }

    /// <summary>The seed every draw of the experiment follows from (TrialDraw.Seed), logged once as an RngSeed event.</summary>
    public int Seed { get { return draw.Seed; } }

    /// <summary>The stage as code-version (S03A-k7f2) from the task file's curriculum, which the check has found well formed.</summary>
    public string CurriculumStage { get { return draw.Task.Curriculum.Code + "-" + draw.Task.Curriculum.Version; } }

    /// <summary>The highest penalty level the conditions can draw: NaN, every penalty sound being mute (no speakers).</summary>
    public double MaxPenaltyLevelDbfs { get { return draw.MaxPenaltyLevel().LevelDbfs; } }

    /// <summary>The penalty flashes the conditions can draw: none (no projector).</summary>
    public PenaltyFlashRules PenaltyFlashes { get { return draw.PenaltyFlashes(); } }

    /// <summary>Settings_Combinations' text (CoenRigs.Trials TrialConditions.CombinationsJson): every combination built at Go,
    /// each a row the trial log's trialCombinationId names.</summary>
    public string CombinationsJson { get { return TrialConditions.CombinationsJson(draw.Task, draw.Conditions, TrialDraw.Schema); } }

    /// <summary>The start zone of the trial drawn last (its tile and dwell; IsOff with none), null before the first: StartZone and StartGate read it.</summary>
    public StartZoneSpec CurrentStartZone { get { return currentStartZone; } }

    /// <summary>Each draw's start zone, sent inside the draw (on the trial loop's thread, under its lock), once CurrentStartZone
    /// is the new one and before the loop starts the trial's interval: StartGate closes the gate here for a new start zone, so
    /// the interval never takes the gate the last zone left open.</summary>
    public IObservable<StartZoneSpec> StartZoneDrawn { get { return startZoneDrawn; } }

    /// <summary>The camera's latest sample (RunTrials feeds it): the trial's mouseXPixels and mouseYPixels at its stimulus.</summary>
    public void SetPosition(PositionSample sample)
    {
        position = sample;
    }

    public Trial Draw(TrialOutcome previous)
    {
        var trial = draw.Next(previous == null ? null : previous.Row.Value);
        currentStartZone = trial.StartZoneSpec;
        startZoneDrawn.OnNext(currentStartZone);
        return trial;
    }

    public TrialTiming Timing(Trial trial)
    {
        var structure = trial.values.TrialStructure;
        return new TrialTiming
        {
            ItiSeconds = trial.itiSeconds,
            LickQuietSeconds = structure.LickQuietSeconds[0],
            ResponseDelaySeconds = structure.StimulusToResponseWindowSeconds[0],
            ResponseWindowSeconds = structure.ResponseWindowSeconds[0].Value,   // never null: the Go check refuses it
            StimulusDurationSeconds = trial.values.Stimulus.DurationSeconds[0] ?? double.NaN,
            ResponseToStimulusOffSeconds = trial.values.Stimulus.ResponseToStimulusOffSeconds[0],
        };
    }

    public void Start(Trial trial, TrialTimes times, double wheelCm)
    {
    }

    public void Stimulus(Trial trial, TrialTimes times, ICollection<TileLight> updates)
    {
        var at = position;
        if (at != null && at.Found)
        {
            trial.mouseXPixels = at.XPixels;
            trial.mouseYPixels = at.YPixels;
        }
        updates.Add(trial.Light);
    }

    public TrialOutcome Tick(Trial trial, TrialTimes times, ICollection<TileLight> updates)
    {
        return null;
    }

    public TrialOutcome Lick(Trial trial, int spout, TrialTimes times, ICollection<TileLight> updates)
    {
        if (!times.Responding) return null;
        return TrialOutcome.At(spout == 0 ? Choice.Left : Choice.Right, trial, times);
    }

    public TrialOutcome Wheel(Trial trial, double cm, TrialTimes times, ICollection<TileLight> updates)
    {
        return null;
    }

    public TrialOutcome ResponseEnd(Trial trial, TrialTimes times)
    {
        return TrialOutcome.At(Choice.NoResponse, trial, times);
    }
}

[Combinator]
[Description("Runs the trials (lib-coen-rigs TrialLoop on TrialRules, held by the start gate), quiet from the first Harp clock tick after the controller's stop (as the dome tasks' ZapitDaqOpto.Observe): a lit tile goes off (StimulusOff), then Stopping is the last event. Inputs: the rules, the Harp clock, the left and right lick states, the start gate (StartGate's) and the mouse's positions (MouseTracker's), whose latest at each stimulus the trial row logs.")]
[WorkflowElementCategory(ElementCategory.Combinator)]
public class RunTrials
{
    public IObservable<LabEvent> Process(IObservable<TrialRules> rules, IObservable<double> clock, IObservable<bool> lickLeft, IObservable<bool> lickRight,
        IObservable<bool> startGate, IObservable<PositionSample> positions)
    {
        return Process(rules, clock, lickLeft, lickRight, startGate, positions, StopRequested);
    }

    /// <summary>The trials as above, quiet from the first clock tick on which <paramref name="stopRequested"/> is true (a test's stop).</summary>
    internal IObservable<LabEvent> Process(IObservable<TrialRules> rules, IObservable<double> clock, IObservable<bool> lickLeft, IObservable<bool> lickRight,
        IObservable<bool> startGate, IObservable<PositionSample> positions, Func<bool> stopRequested)
    {
        return rules.Take(1).SelectMany(r =>
        {
            // No opto system, no wheel (null); the stopping input is a double (the clock's tick), as a bool one would be taken
            // for the start gate by overload choice.
            var loop = TrialLoop.Observe<Trial, TileLight, TrialOutcome, double>(Observable.Return<ITrialRules<Trial, TileLight, TrialOutcome>>(r), clock,
                new[] { lickLeft, lickRight }, null, clock.Where(_ => stopRequested()).Take(1), startGate);
            var feed = positions.Do(r.SetPosition).IgnoreElements().Select(_ => (LabEvent)null);
            return loop.Publish(events => events.Merge(feed.TakeUntil(events.LastOrDefaultAsync())));
        });
    }

    /// <summary>Whether the controller has stopped the running experiment (CoenRigs.Control ControlState.StopReason, set as the stop
    /// comes in); false with no ControlServer running (the editor, a test).</summary>
    public static bool StopRequested()
    {
        var state = CoenRigs.Control.ControlState.Current;
        return state != null && state.StopReason != null;
    }
}

[Combinator]
[Description("What the LED arena shows, from the trial events: every tile off at the first event (trial 1's interval, so the arena's log starts with the trials), each Update's TileLight (the stimulus's tile), every tile off at StimulusOff and at Stopping. main.bonsai builds the arena's LedFrame from its Tile, Red, Green and Blue.")]
[WorkflowElementCategory(ElementCategory.Transform)]
public class ArenaLights
{
    public IObservable<TileLight> Process(IObservable<LabEvent> source)
    {
        return source.Publish(events => events.Take(1).Select(_ => TileLight.Off).Concat(
            events.Where(e => e.Kind == TrialEventKind.Update || e.Kind == TrialEventKind.StimulusOff || e.Kind == TrialEventKind.Stopping)
                .Select(e => e.Kind == TrialEventKind.Update ? e.Update : TileLight.Off)));
    }
}
