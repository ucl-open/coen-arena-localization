from enum import StrEnum
from typing import Annotated, Any, Literal

# Integers are int: coen_rigs' Int carries its own range, which drops a Field's ge or gt.
from coen_rigs.core.base import Double, String
from coen_rigs.core.task import (
    MAX_REWARD_UL,
    MUTE,
    Iti,
    LickQuietWait,
    Many,
    Penalty,
    ResponseWindow,
    StimulusTiming,
    Task,
    TaskBlock,
    TaskParameters,
    one,
    single,
)
from coen_rigs.core.task import Reward as CoreReward
from coen_rigs.trials import conditioned_task as ct
from coen_rigs.trials.conditioned_task import MAX_WEIGHT_SUM, if_  # noqa: F401 (the tests' weight cap)
from pydantic import ConfigDict, Field, ValidationInfo, model_validator

from ucl_open_coen_arena_localization import __semver__

# A floor tile by its name in rig.yml's ledArena.main.tiles: the rig's, not the task's, so the schema holds no list of them
# and the workflow refuses a tile the rig lacks at Go (CheckTaskAtGo).
TileName = Annotated[String, Field(min_length=1)]


class TrialStructure(Iti, ResponseWindow, LickQuietWait):
    """Timing of each trial, every wait on the Harp clock. The interval (the lab's Iti block) runs from the last trial's
    outcome (plus its timeout when penalised) to this trial's stimulus; the lick quiet wait (the lab's LickQuietWait) and
    the start zone (startZone: the mouse in its tile for its dwell) can only lengthen it, and the time they hold it is the
    trial log's quietWaitSeconds. A lick first counts stimulusToResponseWindowSeconds after stimulus onset, where the
    response window (the lab's ResponseWindow block) opens; the first lick in it is the choice and ends the trial, else
    the trial is noResponse at the window's end. responseWindowSeconds must be given: no limit is refused."""

    stimulus_to_response_window_seconds: Many[Annotated[Double, Field(ge=0)]] = Field(
        default=[0.0], description="From stimulus onset to the response window opening, in seconds; responseWindowSeconds runs from that opening, and licks before it are not counted"
    )


class VisualStimulus(TaskBlock):
    """The lit tile: which tile, its colour and its brightness, each a list one entry of which each trial draws. The LED
    arena shows red, green and blue, each scaled by brightness and rounded (the trial log's stimulusRed, stimulusGreen and
    stimulusBlue)."""

    tile: Many[TileName] = Field(
        default=["tile02"],
        description=(
            "The floor tile lit at the stimulus, by its name in rig.yml's ledArena.main.tiles (checked at Go). Every trial condition sets its own "
            "with its target (a cue: it need not be the spout's tile), so the task's is a fallback no trial draws"
        ),
    )
    red: Many[Annotated[int, Field(ge=0, le=255)]] = Field(default=[255], description="Red of the tile's colour, 0 to 255, before brightness")
    green: Many[Annotated[int, Field(ge=0, le=255)]] = Field(default=[255], description="Green of the tile's colour, 0 to 255, before brightness")
    blue: Many[Annotated[int, Field(ge=0, le=255)]] = Field(default=[255], description="Blue of the tile's colour, 0 to 255, before brightness")
    brightness: Many[Annotated[Double, Field(ge=0, le=1)]] = Field(default=[1.0], description="Scales red, green and blue, 0 to 1; each is rounded to a whole number after scaling")


class Reward(CoreReward):
    """Reward delivery (the lab's reward block): the reward size and the large-reward trials, given at the target's valve.
    The arena has no speakers, so the reward tone is mute."""


class Target(StrEnum):
    """The spout a trial rewards, named as rig.yml's reward valves (left, right): set by every trial condition."""

    LEFT = "left"
    RIGHT = "right"


class StartZone(TaskBlock):
    """Where a trial starts: after the interval, the trial starts only once the overhead camera has found the mouse inside
    tile for dwellSeconds of Harp time without a break (StartZone in src/TaskLogic, the trial loop's start gate); a tile
    null is no start zone, and the trial starts wherever the mouse is (a training stage's). Each a list one entry of which
    each trial draws, so a condition may set it."""

    tile: Many[TileName | None] = Field(
        default=["tile17"],
        description="The tile the mouse must be in for the trial to start, by its name in rig.yml's ledArena.main.tiles (checked at Go); null: no start zone, the trial starts wherever the mouse is, and dwellSeconds is unused",
    )
    dwell_seconds: Many[Annotated[Double, Field(ge=0, le=10)]] = Field(
        default=[0.2], description="How long the mouse must stay inside tile, found in every frame, before the trial starts, in seconds; 0 starts it on the first frame inside; at most 10 s; unused when tile is null"
    )


class Stimulus(StimulusTiming):
    """When the lit tile goes off (the lab's StimulusTiming): durationSeconds after onset, or responseToStimulusOffSeconds
    after the response (the choice, or the response window's end on a miss), whichever comes first."""

    response_to_stimulus_off_seconds: Many[Annotated[Double, Field(ge=0)] | None] = Field(
        default=[0.0], description=StimulusTiming.model_fields["response_to_stimulus_off_seconds"].description
    )


class TaskType(StrEnum):
    """What the mouse answers, as coen-dome-decision-making's taskType names its tasks: the analysis on the share (summaries.py)
    picks a session's figures by it. arenaLocalization: one floor tile lights, the answer is the target's spout."""

    ARENA_LOCALIZATION = "arenaLocalization"


class RepeatOn(StrEnum):
    """When a trial is repeated: never, noResponse (after noResponse) or notCorrect (after incorrect or noResponse)."""

    NEVER = "never"
    NO_RESPONSE = "noResponse"
    NOT_CORRECT = "notCorrect"


class Repeats(TaskBlock):
    """Trial repetition policy, condition fields both: a trial is repeated after the outcome repeatOn names, at most maxRepeats times in a row."""

    max_repeats: int = Field(default=0, ge=0, description="Maximum number of consecutive repeats of the same trial; 0 exactly when repeatOn is never (x-rules)")
    repeat_on: RepeatOn = Field(default=RepeatOn.NEVER, description="never (maxRepeats 0); noResponse: after noResponse; notCorrect: after incorrect or noResponse")


# The experiment fields (the schema's x-experiment-fields; TaskSchema.ExperimentFields): what cannot change per trial, so a
# condition may not set it (the path or any path under it). The lab's, without optogenetics (this task has none).
EXPERIMENT_FIELDS = {
    **{k: v for k, v in ct.COMMON_EXPERIMENT_FIELDS.items() if not k.startswith("optogenetics.")},
    "taskType": "the task the file and its curriculum train",
}
# Where one setting limits another (the schema's x-rules, JSON Schema over dotted paths), checked on the task and on every
# combination of every condition.
RULES = (
    {"if": if_({"repeats.maxRepeats": {"const": 0}}), "then": ct.props({"repeats.repeatOn": {"const": "never"}}),
     "message": "repeats.maxRepeats 0 needs repeats.repeatOn never"},
    {"if": if_({"repeats.repeatOn": {"const": "never"}}), "then": ct.props({"repeats.maxRepeats": {"const": 0}}),
     "message": "repeats.repeatOn never needs repeats.maxRepeats 0"},
)
# How a condition is named (the schema's x-trial-types; derive_trial_type): by its target, the spout it rewards (the last
# entry takes no if: a target that is not left is right).
TRIAL_TYPES = ({"trialType": "left", "if": if_({"target": {"items": {"const": "left"}}})}, {"trialType": "right"})
REQUIRED_CONDITIONS: tuple = ()


class TrialCondition(ct.TrialCondition):
    """One kind of trial in the mix: its relative weight, its condition-level values (set) by dotted path and the lists it
    pairs; its trialType is derived from its target (x-trial-types), never stored. Every task value is a list, one entry
    picked per trial."""


class Curriculum(ct.Curriculum):
    r"""The Mouse Curriculum stage these values are, and the task file's only record of the stage: app-rig-control fills it at
    launch from the share's curriculum file (K:\config\curricula\<repo>\<task file stem>.conditions.yml), its stage's values written over the task
    file's; empty in the repo's task files. Bonsai only records it."""


class UclOpenCoenArenaLocalizationTaskParameters(TaskParameters, ct.ConditionedTask):
    """Task parameters for the arena localization task: one floor tile lights, and the mouse answers at the target spout."""

    model_config = ConfigDict(json_schema_extra=ct.schema_extra(EXPERIMENT_FIELDS, RULES, TRIAL_TYPES, REQUIRED_CONDITIONS))
    EXPERIMENT_FIELDS = EXPERIMENT_FIELDS
    RULES = RULES
    TRIAL_TYPES = TRIAL_TYPES
    REQUIRED_CONDITIONS = REQUIRED_CONDITIONS

    curriculum: Curriculum | None = Field(
        default=None,
        description="The Mouse Curriculum stage these values are, the only record of the stage, filled by app-rig-control at launch; empty or malformed stops the workflow at Go",
    )
    trial_conditions: list[TrialCondition] = Field(
        min_length=1,
        description=(
            "The trial mix: each new trial picks one condition at random with the weights as relative chances, independently of every other "
            "trial (repeats copy the trial they repeat), then draws as the task's values with the condition's set over them. One whole value: a curriculum "
            "stage's conditions replace it; the trialConditionId column is its 0-based index"
        ),
        json_schema_extra={"x-whole": True},
    )
    trial_structure: TrialStructure = Field(description="Timing of each trial")
    visual_stimulus: VisualStimulus = Field(description="The lit tile")
    reward: Reward = Field(description="Reward delivery")
    auto_reward_probability: Many[Annotated[Double, Field(ge=0, le=1)]] = Field(
        default=[0.0],
        description=(
            "Probability that a trial is an auto-reward trial (logged as autoReward; the lab's AutoReward block): its miss is rewarded at "
            "the target's spout (outcome auto) instead of penalised, and is never repeated; a lick at either spout keeps its outcome; 0: never, 1: every trial"
        ),
    )
    penalty: Penalty = Field(
        description=(
            "What a penalised trial costs, by its kind (coen_rigs.core.task Penalty): penalty.incorrect after a lick at the other spout, "
            "penalty.noResponse after a miss (a miss on an auto-reward trial is rewarded instead, so with autoRewardProbability 1 it may be null). "
            "The arena has no speakers and no projector: each sound is mute and each flash 0"
        )
    )
    target: Target | None = Field(default=None, description="The spout a trial rewards, left or right, set by every trial condition and never by the task")
    start_zone: StartZone = Field(description="Where the mouse must wait for the trial to start")
    stimulus: Stimulus = Field(description="When the lit tile goes off")
    repeats: Repeats = Field(description="Trial repetition policy")
    task_type: TaskType = Field(
        description="arenaLocalization: one floor tile lights and the answer is the target's spout (the only value); the share's analysis picks a session's figures by it"
    )

    @model_validator(mode="after")
    def _target_per_condition(self, info: ValidationInfo) -> "UclOpenCoenArenaLocalizationTaskParameters":
        # TrialDraw.CheckTask's same rule. A combination (validated with context condition) has its condition's target.
        if (info.context or {}).get("condition"):
            return self
        if self.target is not None:
            raise ValueError("target is each trial condition's (its set's target), not the task's")
        for i, condition in enumerate(self.trial_conditions):
            if "target" not in condition.set:
                raise ValueError(f"trial_conditions[{i}] needs a target in its set")
            # TrialDraw.TileWithTarget: a tile from the task's list would be drawn apart from the target. The condition's own
            # tiles need not be its spout's (a tile is a cue).
            if "visualStimulus.tile" not in condition.set:
                raise ValueError(f"trial_conditions[{i}] needs visualStimulus.tile in its set, the tile or tiles its target's trials light: one drawn from the task's list would light apart from its target")
        return self

    @model_validator(mode="after")
    def _no_speakers_or_projector(self) -> "UclOpenCoenArenaLocalizationTaskParameters":
        # TrialDraw.CheckTask's same rules: the arena has no speakers to play a sound on and no projector to flash.
        if any(level != MUTE for level in self.reward.tone.level_dbfs):
            raise ValueError("reward.tone.level_dbfs must be mute: the arena has no speakers")
        for name, cost in (("incorrect", self.penalty.incorrect), ("no_response", self.penalty.no_response)):
            if cost is None:
                continue
            if any(level != MUTE for level in cost.sound.level_dbfs):
                raise ValueError(f"penalty.{name}.sound.level_dbfs must be mute: the arena has no speakers")
            if any(brightness != 0 for brightness in cost.flash.brightness):
                raise ValueError(f"penalty.{name}.flash.brightness must be 0: the arena has no projector")
        return self

    @model_validator(mode="after")
    def _timing_fits(self) -> "UclOpenCoenArenaLocalizationTaskParameters":
        # TrialDraw.CheckTask's same rules, per combination (one entry each): with several entries, each combination is
        # checked on its own (_conditions_run).
        s, stimulus = self.trial_structure, self.stimulus
        if None in s.response_window_seconds:
            raise ValueError("trial_structure.response_window_seconds must be given: this task's response window always closes")
        # A miss is penalised (penalty.noResponse) unless every trial is auto-rewarded (TrialDraw.Check's same rule).
        self.penalty.check_misses(min(self.auto_reward_probability) < 1)
        if not single(s.iti_min_seconds, s.stimulus_to_response_window_seconds, s.response_window_seconds, stimulus.duration_seconds,
                      stimulus.response_to_stimulus_off_seconds):
            return self
        opening = s.stimulus_to_response_window_seconds[0]
        # The soonest outcome is the window's opening (a choice there ends the trial), and the shortest outcome to next
        # interval 0 (a correct choice).
        stimulus.check_fits(s.iti_min_seconds[0], opening + s.response_window_seconds[0], stimulus_to_earliest_outcome_seconds=opening, min_outcome_to_iti_seconds=0.0)
        return self

    @model_validator(mode="after")
    def _large_reward_fits(self) -> "UclOpenCoenArenaLocalizationTaskParameters":
        # A RewardValve piece refuses a reward over MaxRewardUl when it plans it, mid-experiment; refuse it here instead.
        reward = self.reward
        if not single(reward.large_probability, reward.size_ul, reward.large_multiplier):
            return self
        size, multiplier = reward.size_ul[0], reward.large_multiplier[0]
        if reward.large_probability[0] > 0 and size * multiplier > MAX_REWARD_UL + 1e-9:
            raise ValueError(f"reward.size_ul ({size} ul) x reward.large_multiplier ({multiplier}) is more than {MAX_REWARD_UL} ul, the most one reward may ask for")
        return self

    @classmethod
    def between_trials(cls, tasks: list[dict], context: dict | None = None) -> None:
        _between_trials(tasks)


# The list fields one entry of which each trial draws (coen_rigs.core.conditions.pick_lists).
LIST_FIELDS = UclOpenCoenArenaLocalizationTaskParameters.list_fields()


def _entry(block: dict, key: str, name: str) -> Any:
    """A combination's value (by alias, as JSON): its list field's one entry."""
    return one(block[key], name)


def _between_trials(tasks: list[dict]) -> None:
    """The stimulus-off rules between a trial and the next, each drawn from any weighted combination (TrialDraw.BetweenTrials,
    CoenRigs.Trials StimulusTiming.BetweenTrialsProblems): every stimulus.durationSeconds past its soonest outcome (the
    response window's opening) and every stimulus.responseToStimulusOffSeconds within the shortest itiMinSeconds (the shortest
    outcome to next interval is 0, after a reward)."""
    if not tasks:
        return
    gap = min(_entry(t["trialStructure"], "itiMinSeconds", "trialStructure.itiMinSeconds") for t in tasks)
    past = [d - _entry(t["trialStructure"], "stimulusToResponseWindowSeconds", "trialStructure.stimulusToResponseWindowSeconds")
            for t in tasks if (d := _entry(t["stimulus"], "durationSeconds", "stimulus.durationSeconds")) is not None]
    if past and max(past) > gap + 1e-9:
        raise ValueError(f"stimulus.durationSeconds runs {max(past):g} s past the soonest outcome, longer than itiMinSeconds ({gap:g} s) of a combination that may come next")
    after = [a for t in tasks if (a := _entry(t["stimulus"], "responseToStimulusOffSeconds", "stimulus.responseToStimulusOffSeconds")) is not None]
    if after and max(after) > gap + 1e-9:
        raise ValueError(f"stimulus.responseToStimulusOffSeconds {max(after):g} s is longer than itiMinSeconds ({gap:g} s) of a combination that may come next")


class UclOpenCoenArenaLocalizationTaskLogic(Task):
    """Task logic definition for the coen-arena-localization experiment."""

    version: Literal[__semver__] = __semver__
    name: Literal["UclOpenCoenArenaLocalization"] = Field(default="UclOpenCoenArenaLocalization", description="Name of the task logic", frozen=True)
    task_parameters: UclOpenCoenArenaLocalizationTaskParameters = Field(description="Parameters of the task logic")
