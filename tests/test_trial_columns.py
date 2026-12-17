"""schemas/trial-columns.yml starts with the lab's shared block, its core with the quietWait, conditions and autoReward blocks
(coen_rigs.trials.trials), word for word; its columns are TrialRow's fields in order. schemas/position-columns.yml is
PositionRow's, after harpTime."""

import re
from pathlib import Path

import yaml
from coen_rigs.trials.trials import shared_block_problems

ROOT = Path(__file__).parents[1]
TRIALS = yaml.safe_load((ROOT / "schemas" / "trial-columns.yml").read_text(encoding="utf-8"))
POSITIONS = yaml.safe_load((ROOT / "schemas" / "position-columns.yml").read_text(encoding="utf-8"))


def _fields(path: Path, cls: str) -> list[str]:
    source = path.read_text(encoding="utf-8")
    body = re.search(r"public class " + cls + r"\s*\{(.*?)\n\}", source, re.DOTALL).group(1)
    return re.findall(r"^\s{4}public (?:int|long|double|bool|string) (\w+);", body, re.MULTILINE)


def test_the_trial_columns_start_with_the_shared_block():
    assert shared_block_problems(TRIALS, ("quietWait", "conditions", "autoReward")) == []
    assert TRIALS["outcome"]["values"] == ["correct", "incorrect", "noResponse", "auto"]
    assert TRIALS["choice"]["values"] == ["left", "right", "noResponse"]
    assert TRIALS["target"]["values"] == ["left", "right"]
    assert "start zone" in TRIALS["quietWaitSeconds"]["note"]


def test_the_trial_columns_are_the_row_s_fields():
    assert ["harpTime", *_fields(ROOT / "src" / "TaskLogic" / "TrialRow.cs", "TrialRow")] == list(TRIALS)


def test_the_position_columns_are_the_position_row_s_fields():
    assert list(POSITIONS) == ["harpTime", "frameId", "xPixels", "yPixels", "areaPixels", "found", "inStartZone"]
    assert ["harpTime", *_fields(ROOT / "src" / "TaskLogic" / "StartZone.cs", "PositionRow")] == list(POSITIONS)


def test_every_column_has_a_known_type_and_a_description():
    for columns in (TRIALS, POSITIONS):
        for name, entry in columns.items():
            assert entry["type"] in ("int", "double", "bool", "string"), name
            assert entry.get("description"), name
