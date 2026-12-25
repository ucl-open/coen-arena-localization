import json
import re
from pathlib import Path

import pydantic
import pytest
import yaml
from coen_rigs.trials import conditioned_task as ct
from pydantic import ValidationError

from ucl_open_coen_arena_localization.task import (
    EXPERIMENT_FIELDS,
    LIST_FIELDS,
    MAX_WEIGHT_SUM,
    RULES,
    TRIAL_TYPES,
    UclOpenCoenArenaLocalizationTaskLogic,
    UclOpenCoenArenaLocalizationTaskParameters,
)

ROOT = Path(__file__).parent.parent
CONFIG = ROOT / "config"
TASK_FILES = sorted(CONFIG.glob("task*.yml"))
SCHEMA = ROOT / "src" / "DataSchemas" / "ucl_open_coen_arena_localization_task.json"
TASK_LOGIC = ROOT / "src" / "TaskLogic"

# A condition's target with its own tile, as every condition sets both.
LEFT = {"target": "left", "visualStimulus.tile": ["tile02"]}
RIGHT = {"target": "right", "visualStimulus.tile": ["tile10"]}

def _data():
    return yaml.safe_load((CONFIG / "task-localization.yml").read_text(encoding="utf-8"))["taskParameters"]


def _with(**blocks):
    """The localization file with each named block's keys changed (a block None: removed)."""
    data = _data()
    for block, keys in blocks.items():
        if keys is None:
            data.pop(block, None)
        elif isinstance(keys, dict) and isinstance(data.get(block), dict):
            data[block] = {**data[block], **keys}
        else:
            data[block] = keys
    return UclOpenCoenArenaLocalizationTaskParameters.model_validate(data)


@pytest.mark.parametrize("path", TASK_FILES, ids=lambda path: path.name)
def test_committed_task_files_validate_and_read_back_unchanged(path):
    data = yaml.safe_load(path.read_text(encoding="utf-8"))["taskParameters"]
    task = UclOpenCoenArenaLocalizationTaskParameters.model_validate(data)
    assert task.model_dump(by_alias=True, exclude_unset=True, mode="json") == data


def test_the_committed_task_schema_is_the_model_s():
    # app-rig-control checks the form against this file: a model change not regenerated (regenerate-schemas) fails here.
    model = pydantic.RootModel[UclOpenCoenArenaLocalizationTaskLogic].model_json_schema(by_alias=True, mode="serialization", union_format="primitive_type_array")
    assert json.loads(SCHEMA.read_text(encoding="utf-8")) == json.loads(json.dumps(model))


def _property_names(node) -> set[str]:
    if isinstance(node, dict):
        # x-rules and x-trial-types hold subschemas over dotted paths, not fields.
        return set(node.get("properties", {})) | {n for k, v in node.items() if not k.startswith("x-") for n in _property_names(v)}
    return {n for v in node for n in _property_names(v)} if isinstance(node, list) else set()


def test_the_generated_csharp_has_every_schema_field():
    generated = (TASK_LOGIC / "UclOpenCoenArenaLocalizationTask.Generated.cs").read_text(encoding="utf-8")
    assert set(re.findall(r'JsonPropertyAttribute\("([^"]+)"', generated)) == _property_names(json.loads(SCHEMA.read_text(encoding="utf-8")))


def test_the_committed_task_schema_cs_is_the_schema_s():
    assert (TASK_LOGIC / "TaskSchema.Generated.cs").read_text(encoding="utf-8") == ct.task_schema_cs(EXPERIMENT_FIELDS, LIST_FIELDS, TRIAL_TYPES)


def test_the_blocks_come_in_the_lab_s_order():
    assert ct.block_order_problems(UclOpenCoenArenaLocalizationTaskParameters) == []


def test_tracking_and_tile_mapping_are_rig_yml_s_not_the_task_s():
    # rig.yml's ledArena.main tracking and tileMapping; the task file holds neither.
    for name in ("tracking", "tileMapping"):
        assert name not in UclOpenCoenArenaLocalizationTaskParameters.model_fields
        assert name not in _data()
        assert name not in json.loads(SCHEMA.read_text(encoding="utf-8"))["$defs"]["UclOpenCoenArenaLocalizationTaskParameters"]["properties"]


def test_the_schema_names_the_experiment_fields_rules_and_trial_types():
    parameters = json.loads(SCHEMA.read_text(encoding="utf-8"))["$defs"]["UclOpenCoenArenaLocalizationTaskParameters"]
    assert parameters["properties"]["trialConditions"]["x-whole"] is True
    assert parameters["x-experiment-fields"] == list(EXPERIMENT_FIELDS)
    assert not any(field.startswith("optogenetics") for field in EXPERIMENT_FIELDS)
    assert parameters["x-rules"] == list(RULES)
    assert parameters["x-trial-types"] == list(TRIAL_TYPES)


def test_each_condition_s_trial_type_is_its_target():
    task = _with()
    assert [task.derive_trial_type(c) for c in task.trial_conditions] == ["left", "right"]
    assert all("trialType" not in c for c in _data()["trialConditions"])


def test_target_is_each_condition_s_and_never_the_task_s():
    with pytest.raises(ValidationError, match="target is each trial condition's"):
        _with(target="left")
    with pytest.raises(ValidationError, match=r"trial_conditions\[1\] needs a target"):
        _with(trialConditions=[{"weight": 1, "set": {**LEFT}}, {"weight": 1, "set": {"visualStimulus.tile": ["tile03"]}}])


def test_each_condition_sets_its_own_tile_so_none_is_drawn_apart_from_its_target():
    # The task's list would light either tile on a right trial; a condition's own tiles are its target's cues, the spout's or not.
    with pytest.raises(ValidationError, match=r"trial_conditions\[1\] needs visualStimulus.tile in its set"):
        _with(trialConditions=[{"weight": 1, "set": LEFT}, {"weight": 1, "set": {"target": "right"}}], visualStimulus={"tile": ["tile02", "tile10"]})
    _with(trialConditions=[{"weight": 1, "set": LEFT}, {"weight": 1, "set": {**RIGHT, "visualStimulus.tile": ["tile10", "tile03"]}}])


def test_the_tiles_are_the_rig_s_not_the_schema_s():
    # rig.yml's ledArena.main.tiles names the tiles; the workflow refuses one the rig lacks at Go (CheckTaskAtGo), so the
    # schema holds no list or pattern of them and refuses only a blank name.
    _with(visualStimulus={"tile": ["centre"]}, startZone={"tile": ["tile26"]})
    tile = json.loads(SCHEMA.read_text(encoding="utf-8"))["$defs"]["StartZone"]["properties"]["tile"]["items"]
    assert "pattern" not in tile and "enum" not in tile
    with pytest.raises(ValidationError):
        _with(visualStimulus={"tile": [""]})
    with pytest.raises(ValidationError):
        _with(startZone={"tile": [""]})


@pytest.mark.parametrize("block, keys", [
    ("visualStimulus", {"red": [256]}), ("visualStimulus", {"blue": [-1]}), ("visualStimulus", {"brightness": [1.5]}),
    ("startZone", {"dwellSeconds": [-0.1]}), ("startZone", {"dwellSeconds": [10.5]}), ("repeats", {"maxRepeats": -1}),
    ("reward", {"sizeUl": [0]})])
def test_the_bounds_hold(block, keys):
    with pytest.raises(ValidationError):
        _with(**{block: keys})


def test_no_speakers_and_no_projector():
    with pytest.raises(ValidationError, match="reward.tone.level_dbfs must be mute"):
        _with(reward={"tone": {"levelDbfs": [-30]}})
    with pytest.raises(ValidationError, match="penalty.incorrect.sound.level_dbfs must be mute"):
        _with(penalty={**_data()["penalty"], "incorrect": {"timeoutSeconds": [2.0], "sound": {"levelDbfs": [-20]}}})
    with pytest.raises(ValidationError, match="penalty.no_response.flash.brightness must be 0"):
        _with(penalty={**_data()["penalty"], "noResponse": {"timeoutSeconds": [2.0], "sound": {"levelDbfs": ["mute"]}, "flash": {"brightness": [0.5]}}})


def test_every_miss_is_penalised_so_it_needs_its_cost_unless_every_trial_is_auto_rewarded():
    with pytest.raises(ValidationError, match="noResponse|no_response"):
        _with(penalty={**_data()["penalty"], "noResponse": None})
    with pytest.raises(ValidationError, match="no_response"):
        _with(penalty={**_data()["penalty"], "noResponse": None}, autoRewardProbability=[1.0, 0.5])
    _with(penalty={**_data()["penalty"], "noResponse": None}, autoRewardProbability=[1.0])


@pytest.mark.parametrize("probability", [[-0.1], [1.5], []])
def test_auto_reward_probability_is_a_list_from_0_to_1(probability):
    with pytest.raises(ValidationError):
        _with(autoRewardProbability=probability)


def test_the_response_window_always_closes():
    with pytest.raises(ValidationError, match="response_window_seconds must be given"):
        _with(trialStructure={"responseWindowSeconds": [None]})


def test_the_lit_tile_always_goes_off_and_never_outlasts_the_interval():
    with pytest.raises(ValidationError, match="both null"):
        _with(stimulus={"durationSeconds": [None], "responseToStimulusOffSeconds": [None]})
    _with(stimulus={"durationSeconds": [1.0], "responseToStimulusOffSeconds": [None]})
    with pytest.raises(ValidationError):
        _with(stimulus={"durationSeconds": [None], "responseToStimulusOffSeconds": [5.0]})   # past itiMinSeconds 3 s


def test_between_trials_the_off_fits_every_combination_s_interval():
    conditions = [{"weight": 1, "set": {**LEFT, "stimulus.responseToStimulusOffSeconds": [2.5]}},
                  {"weight": 1, "set": {**RIGHT, "trialStructure.itiMinSeconds": [2.0], "trialStructure.itiMaxSeconds": [2.0]}}]
    with pytest.raises(ValidationError, match="responseToStimulusOffSeconds 2.5 s is longer than itiMinSeconds"):
        _with(trialConditions=conditions)


@pytest.mark.parametrize("max_repeats, repeat_on, ok", [(0, "never", True), (2, "notCorrect", True), (2, "never", False), (0, "noResponse", False)])
def test_never_is_exactly_max_repeats_zero(max_repeats, repeat_on, ok):
    def run():
        _with(repeats={"maxRepeats": max_repeats, "repeatOn": repeat_on})
    if ok:
        run()
    else:
        with pytest.raises(ValidationError):
            run()


def test_a_large_reward_over_the_cap_is_refused():
    with pytest.raises(ValidationError, match="more than"):
        _with(reward={"sizeUl": [15], "largeMultiplier": [2], "largeProbability": [0.5]})


def test_a_condition_may_set_any_field_but_an_experiment_field():
    _with(trialConditions=[{"weight": 1, "set": {**LEFT, "startZone.tile": ["tile05"], "visualStimulus.red": [0, 255]}}])
    with pytest.raises(ValidationError, match="an experiment field"):
        _with(trialConditions=[{"weight": 1, "set": {**LEFT, "rngSeed": 4}}])


def test_the_task_type_is_arena_localization_given_once_for_the_experiment():
    # The share's analysis (summaries.py) picks a session's figures by Settings_Task's taskType, as for the dome tasks.
    assert _with().task_type == "arenaLocalization"
    for wrong in (None, "localization"):
        with pytest.raises(ValidationError, match="task_type|taskType"):
            _with(taskType=wrong)
    with pytest.raises(ValidationError, match="an experiment field"):
        _with(trialConditions=[{"weight": 1, "set": {**LEFT, "taskType": "arenaLocalization"}}])


def test_the_task_file_starts_with_the_anti_bias_measures_on():
    # Repeat on error as the dome curriculum's (notCorrect, 5), a lick quiet wait and the dome task's 0.5 s response delay.
    task = _with()
    assert (task.repeats.repeat_on, task.repeats.max_repeats) == ("notCorrect", 5)
    assert task.trial_structure.lick_quiet_seconds == [1.0]
    assert task.trial_structure.stimulus_to_response_window_seconds == [0.5]


def test_weights_may_add_to_the_draw_s_int_and_no_more():
    full = [{"weight": 1000000, "set": {**LEFT}}] * 2147
    _with(trialConditions=[*full, {"weight": 483647, "set": {**RIGHT}}])
    with pytest.raises(ValidationError, match=f"weights add to more than {MAX_WEIGHT_SUM}"):
        _with(trialConditions=[*full, {"weight": 483648, "set": {**RIGHT}}])


def test_the_quiet_wait_note_says_it_holds_the_start_zone_wait():
    assert "start zone" in UclOpenCoenArenaLocalizationTaskParameters.model_fields["trial_structure"].annotation.__doc__


def test_a_start_tile_null_is_no_start_zone_in_the_task_or_a_condition():
    # startZone.tile null, written [null] as every absent list value: the trial starts wherever the mouse is.
    assert _with(startZone={"tile": [None]}).start_zone.tile == [None]
    _with(trialConditions=[{"weight": 1, "set": {**LEFT, "startZone.tile": [None]}}, {"weight": 1, "set": {**RIGHT}}])
    assert {"type": "null"} in json.loads(SCHEMA.read_text(encoding="utf-8"))["$defs"]["StartZone"]["properties"]["tile"]["items"]["anyOf"]
    with pytest.raises(ValidationError):
        _with(visualStimulus={"tile": [None]})   # the lit tile is always one


def test_the_dwell_column_is_nan_where_there_is_no_start_tile():
    # The lab's convention for an unused value: NaN, checked by coen_rigs.trial_log from nanWhen.
    columns = yaml.safe_load((ROOT / "schemas" / "trial-columns.yml").read_text(encoding="utf-8"))
    assert columns["startZoneDwellSeconds"]["nanWhen"] == {"column": "startZoneTile", "equals": None}


def test_the_readme_names_the_tiles_the_task_file_lights():
    # The README says which tiles the starter stages light (they must be the rig's spoutTiles); the shipped task file's conditions must say the same.
    readme = (ROOT / "README.md").read_text(encoding="utf-8")
    named = {side: tile for tile, side in re.findall(r"(tile\d+) (left|right)", readme)}
    for condition in _data()["trialConditions"]:
        assert named[condition["set"]["target"]] == condition["set"]["visualStimulus.tile"][0]
