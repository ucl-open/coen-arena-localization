using CoenRigs.Trials;
using UclOpenCoenArenaLocalizationTask;

// One row of WorkflowData_Trials. Each field is a column, named and typed as the Data Dictionary
// (K:\config\data-dictionary.json) allows and as schemas\trial-columns.yml, which says what each
// means, lists it; the order is the file's. The row travels Timestamped at its outcome, which the
// lab's CsvWriter writes first as harpTime. The columns up to autoReward are the lab's shared block (its core with the
// quietWait, conditions and autoReward blocks), in its order and words; this task's own follow. Words (outcome, target, choice) are
// in the task file's camelCase.
public class TrialRow
{
    public int trialNumber;
    public string trialType;
    public string outcome;
    public double itiStartTime;
    public double itiSeconds;
    public double quietWaitSeconds;
    public double trialStartTime;
    public double stimulusOnsetTime;
    public double stimulusOffTime;
    public double outcomeTime;
    public double rewardOfferedUl;
    public bool rewarded;
    public double penaltyTimeoutSeconds;
    public double penaltyFlashBrightness;
    public bool penalised;
    public int trialConditionId;
    public int trialCombinationId;
    public bool autoReward;
    public string target;
    public string choice;
    public double choiceTime;
    public int repeatCount;
    public string stimulusTile;
    public int stimulusRed;
    public int stimulusGreen;
    public int stimulusBlue;
    public string startZoneTile;
    public double startZoneDwellSeconds;
    public double mouseXPixels;
    public double mouseYPixels;

    // correct when the choice is the target, incorrect when it is the other spout; with none, auto on an auto-reward trial (the
    // auto-reward answered it), else noResponse.
    public static string Outcome(string choice, Trial trial)
    {
        if (choice == Choice.NoResponse) return trial.autoReward ? TrialOutcomes.Auto : TrialOutcomes.NoResponse;
        return choice == trial.target ? TrialOutcomes.Correct : TrialOutcomes.Incorrect;
    }

    // What a penalised trial of a kind costs (lib-coen-rigs Penalties.For): a miss penalty.noResponse's, a choice at the other
    // spout penalty.incorrect's, each its timeout, sound level (mute here) and flash (0 here): a combination's, each list field
    // its one entry.
    public static ResolvedPenalty Cost(PenaltyKind kind, UclOpenCoenArenaLocalizationTaskParameters task)
    {
        var p = task.Penalty;
        var miss = p.NoResponse;
        return Penalties.For(kind, p.Incorrect.TimeoutSeconds[0], p.Incorrect.Sound.LevelDbfs[0], p.Incorrect.Flash.Brightness[0], p.Incorrect.Flash.RateHz[0],
            miss == null ? (double?)null : miss.TimeoutSeconds[0], miss == null ? null : miss.Sound.LevelDbfs[0],
            miss == null ? (double?)null : miss.Flash.Brightness[0], miss == null ? (double?)null : miss.Flash.RateHz[0]);
    }

    // The trial's row at its outcome, the choice made now (times.Now: the lick, or the end of the response window). A correct
    // trial, and an auto one (an auto-reward trial's miss), is rewarded at the target's valve; every other is penalised, at its
    // kind's cost. The shared block's times are the trial loop's (TrialTimes).
    public static TrialRow Build(string choice, Trial trial, TrialTimes times)
    {
        var outcome = Outcome(choice, trial);
        var rewarded = outcome == TrialOutcomes.Correct || outcome == TrialOutcomes.Auto;
        var cost = rewarded ? null : Cost(choice == Choice.NoResponse ? PenaltyKind.NoResponse : PenaltyKind.Incorrect, trial.values);
        var row = new TrialRow
        {
            trialType = trial.trialType,
            outcome = outcome,
            trialConditionId = trial.trialConditionId,
            trialCombinationId = trial.trialCombinationId,
            autoReward = trial.autoReward,
            target = trial.target,
            choice = choice,
            choiceTime = choice == Choice.NoResponse ? double.NaN : times.Now,
            repeatCount = trial.repeatCount,
            stimulusTile = trial.stimulusTile,
            stimulusRed = trial.stimulusRed,
            stimulusGreen = trial.stimulusGreen,
            stimulusBlue = trial.stimulusBlue,
            startZoneTile = trial.startZoneTile,
            startZoneDwellSeconds = trial.startZoneDwellSeconds,
            mouseXPixels = trial.mouseXPixels,
            mouseYPixels = trial.mouseYPixels,
        };
        SharedTrialColumns.Fill(row, trial, times, trial.rewardOfferedUl, rewarded, !rewarded,
            rewarded ? 0 : cost.TimeoutSeconds, rewarded ? 0 : cost.Flash.Brightness);
        return row;
    }
}
