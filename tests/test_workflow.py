"""What src\\main.bonsai must keep: the lab's shared checks, the arena's pieces, the tiles mapped before Ready and the trials on the Harp clock."""

import re
import xml.etree.ElementTree as ET
from pathlib import Path

from coen_rigs.rigs import workflow_checks
from coen_rigs.rigs import workflow_lint as lint

ROOT = Path(__file__).parents[1]
W = "{https://bonsai-rx.org/2018/workflow}"
XSI = "{http://www.w3.org/2001/XMLSchema-instance}type"
SCR = "{clr-namespace:Bonsai.Scripting.Expressions;assembly=Bonsai.Scripting.Expressions}"
CONTROL = "{clr-namespace:CoenRigs.Control;assembly=CoenRigs.Control}"
TRIALS = "{clr-namespace:CoenRigs.Trials;assembly=CoenRigs.Trials}"
TEXT = (ROOT / "src" / "main.bonsai").read_text(encoding="utf-8-sig")
MAIN = ET.fromstring(TEXT.encode("utf-8"))


def _kind(node):
    combinator = node.find(W + "Combinator")
    return combinator.get(XSI) if combinator is not None else node.get(XSI)


def _named(name):
    return next(e for e in MAIN.iter(W + "Expression") if e.findtext(W + "Name") == name)


def _scope(name):
    workflow = _named(name).find(W + "Workflow")
    nodes = list(workflow.find(W + "Nodes"))
    edges = [(int(e.get("From")), int(e.get("To")), e.get("Label")) for e in workflow.find(W + "Edges")]
    return nodes, edges


def _into(nodes, edges, at):
    """What feeds node `at`, by label: each SubscribeSubject's name, else the node's kind."""
    return {label: nodes[a].findtext(W + "Name") if nodes[a].get(XSI) == "SubscribeSubject" else _kind(nodes[a])
            for a, b, label in edges if b == at}


def test_the_top_level_is_in_data_flow_order():
    top = [n.findtext(W + "Name") or n.get("Path") or n.get(XSI) for n in MAIN.find(W + "Workflow").find(W + "Nodes")]
    assert [t for t in top if t != "ExternalizedMapping"] == [
        "CoenRigs.Rigs:ReadLabRig.bonsai", "Initialization", "CoenRigs.Blocks:ExperimentLogs.bonsai", "Hardware",
        lint.REWARDS, "RewardValve-Left", "RewardValve-Right", "TaskLogic", lint.EXPERIMENT_RECORDS, "LiveView"]


def test_the_launch_properties():
    top = list(MAIN.find(W + "Workflow").find(W + "Nodes"))
    exposed = {p.get("Name") for n in top if n.get(XSI) == "ExternalizedMapping" for p in n.iter(W + "Property")}
    assert exposed == {"SubjectId", "SessionId", "ConfigRoot", "TaskPath", "LaunchId"}
    assert lint.launch_id_problems(WORKFLOW) == []
    # No parameter or command of the task's own (the task file's settings, the pieces' commands), as the dome.
    control = next(e for e in MAIN.iter(W + "Expression") if e.get("Path") == lint.EXPERIMENT_CONTROL)
    assert list(control.find(W + "Parameters")) == [] and list(control.find(W + "Commands")) == []
    assert [_kind(n) for n in _scope("Initialization")[0]].count("orcl:EndAfterStop") == 1


def test_the_tiles_are_mapped_before_ready_once_the_arena_is_up():
    # TileMapper on the overhead camera's frames from the LED arena's Ready stage on, its tiles and settings rig.yml's.
    nodes, edges = _scope("TileMapping")
    (mapper,) = [i for i, n in enumerate(nodes) if _kind(n) == "ext:TileMapper"]
    (when,) = [a for a, b, label in edges if b == mapper and label == "Source1"]
    assert _kind(nodes[when]) == "rx:SubscribeWhen"
    assert _into(nodes, edges, when)["Source1"] == "Camera-Overhead.Data"
    (take,) = [a for a, b, label in edges if b == when and label == "Source2"]
    (arena_up,) = [a for a, b, _ in edges if b == take]
    assert nodes[arena_up].findtext(SCR + "Expression") == 'it == "LedArena-Main"'
    assert _into(nodes, edges, arena_up) == {"Source1": "ReadyStages"}
    # Each command read settleFrames from the arena's Bitmask shown line for it, not from the send: its lines are the
    # mapper's other input (TileMapper has no one-input Process, so a workflow without them does not build).
    inputs = {label: name for label, name in _into(nodes, edges, mapper).items() if name not in ("rx:SubscribeWhen", "PropertyMapping")}
    assert inputs == {"Source4": "LedArena-Main.Data"}
    mapped = {p.get("Name"): p.get("Selector") for a, b, _ in edges if b == mapper and nodes[a].get(XSI) == "PropertyMapping"
              for p in nodes[a].iter(W + "Property")}
    assert mapped == {"Brightness": "Settings.Brightness", "SettleFrames": "Settings.TileMapping.SettleFrames", "Tiles": "TileList",
                      "TileCentres": "CentreList"}
    # The map, once, announced as TilesMapped, the stage ArenaHardware's ReadyGate waits for with LabClockChecked.
    stages = [c.findtext("{clr-namespace:CoenRigs.Core;assembly=CoenRigs.Core}Stage") for c in MAIN.iter(W + "Combinator") if c.get(XSI) == "core:AnnounceStage"]
    assert stages == ["TilesMapped"]
    hardware = next(e for e in MAIN.iter(W + "Expression") if e.get("Path") == "CoenRigs.Blocks:ArenaHardware.bonsai")
    assert hardware.findtext(W + "WorkflowStages") == "TilesMapped,LabClockChecked"
    assert "<Name>Settings_TileMap</Name>" in TEXT


def test_the_task_is_checked_at_go_against_the_rig_s_tiles():
    nodes, edges = _scope("TaskRules")
    (check,) = [i for i, n in enumerate(nodes) if _kind(n) == "ext:CheckTaskAtGo"]
    assert _into(nodes, edges, check) == {"Source1": "TaskText", "Source2": "PropertyMapping"}
    (mapping,) = [a for a, b, label in edges if b == check and label == "Source2"]
    assert {p.get("Name"): p.get("Selector") for p in nodes[mapping].iter(W + "Property")} == {"Tiles": "TileList", "SpoutValves": "SpoutValveList"}
    assert _into(nodes, edges, mapping) == {"Source1": "ArenaLayout"}
    assert [(nodes[b].get(XSI), nodes[b].findtext(W + "Name")) for a, b, _ in edges if a == check] == [("rx:AsyncSubject", "TrialRules")]


def test_task_logic_runs_the_trial_loop_on_the_harp_clock():
    nodes, edges = _scope("Trials")
    (run,) = [i for i, n in enumerate(nodes) if _kind(n) == "ext:RunTrials"]
    into = _into(nodes, edges, run)
    assert into == {"Source1": "MemberSelector", "Source2": "Timestamp", "Source3": "LickStateLeft", "Source4": "LickStateRight",
                    "Source5": "StartGateOpen", "Source6": "Positions"}
    (value,) = [a for a, b, label in edges if b == run and label == "Source1"]
    (tick,) = [a for a, b, _ in edges if b == value]
    assert _kind(nodes[tick]) == "core:OnNextTick" and _into(nodes, edges, tick)["Source2"] == "Timestamp"
    assert [nodes[b].findtext(W + "Name") for a, b, _ in edges if a == run] == ["TrialEvents"]
    assert not [n for n in _named("TaskLogic").iter(W + "Expression") if n.get(XSI) in lint.PER_ELEMENT]


def test_the_start_gate_and_positions_come_from_the_tracker():
    nodes, edges = _scope("StartGate")
    (zone,) = [i for i, n in enumerate(nodes) if _kind(n) == "ext:StartZone"]
    assert _into(nodes, edges, zone) == {"Source1": "Positions", "Source2": "TileMap", "Source3": "TrialRules"}
    (gate,) = [i for i, n in enumerate(nodes) if _kind(n) == "ext:StartGate"]
    assert _into(nodes, edges, gate) == {"Source1": "PositionRows", "Source2": "TrialRules"}
    assert [nodes[b].findtext(W + "Name") for a, b, _ in edges if a == gate] == ["StartGateOpen"]
    log = next(n for n in nodes if n.get("Path") == "CoenRigs.Logging:LogWorkflowData.bonsai")
    assert log.findtext(W + "LogName") == "WorkflowData_Position"
    records = next(e for e in MAIN.iter(W + "Expression") if e.get("Path") == lint.EXPERIMENT_RECORDS)
    assert records.findtext(W + "StreamColumns") == r"WorkflowData_Position=schemas\position-columns.yml"
    assert records.findtext(W + "TrialColumns") == r"schemas\trial-columns.yml"
    nodes, edges = _scope("Tracking")
    (tracker,) = [i for i, n in enumerate(nodes) if _kind(n) == "ext:MouseTracker"]
    # The frames, then the tile map that confines the search to the arena; the rig's tracking settings mapped last.
    assert {k: v for k, v in _into(nodes, edges, tracker).items() if k != "Source3"} == {"Source1": "Camera-Overhead.Data", "Source2": "TileMap"}
    (mapping,) = [a for a, b, label in edges if b == tracker and label == "Source3"]
    assert {p.get("Name"): p.get("Selector") for p in nodes[mapping].iter(W + "Property")} == {
        "Threshold": "Settings.Tracking.Threshold", "MouseIsDark": "Settings.Tracking.MouseIsDark", "MinAreaPixels": "Settings.Tracking.MinAreaPixels"}


def test_every_arena_command_is_an_arena_frame():
    # The mapping's lights and the trials' (ArenaLights), merged, as frames against the arena's entry, one sender.
    senders = [e for e in MAIN.iter(W + "Expression") if e.get(XSI) == "MulticastSubject" and e.findtext(W + "Name") == "LedArena-Main.Commands"]
    assert len(senders) == 1
    nodes, edges = _scope("ArenaCommands")
    (frame,) = [i for i, n in enumerate(nodes) if _kind(n) == "ext:ArenaFrame"]
    (latest,) = [a for a, b, _ in edges if b == frame]
    assert _into(nodes, edges, latest) == {"Source1": "rx:Merge", "Source2": "LedArena-Main"}
    (merge,) = [a for a, b, label in edges if b == latest and label == "Source1"]
    assert sorted(_into(nodes, edges, merge).values()) == ["MemberSelector", "ext:ArenaLights"]


def test_rewards_follow_the_board_s_answer_with_no_penalty_sound():
    # The arena has no speakers: each outcome into TrialOutcomeRewards (TrialOutcomeEffects' reward half), and no sound include.
    assert lint.reward_problems(WORKFLOW) == [] and lint.speaker_mixer_problems(WORKFLOW) == []
    nodes, edges = _scope("Outcomes")
    (rewards,) = [i for i, n in enumerate(nodes) if n.get("Path") == lint.TRIAL_OUTCOME_REWARDS]
    assert _into(nodes, edges, rewards) == {"Source1": "MemberSelector"}
    assert lint.TRIAL_OUTCOME_EFFECTS not in TEXT and lint.PLAY_PENALTY_SOUND not in TEXT


def test_the_metrics_are_the_view_s():
    names = {c.findtext(CONTROL + "Name") for c in MAIN.iter(W + "Combinator") if c.get(XSI) == "orcl:ReportMetric"}
    shared, _live = [c for c in MAIN.iter(W + "Combinator") if c.get(XSI) == "orcl:ReportTrialMetrics"]
    assert shared.findtext(CONTROL + "Members") == "trialNumber,trialType,rewardOfferedUl"
    assert names == {"target", "stimulusTile", "curriculumStage", "startZoneTile"}
    # stimulusTile is the tile lit now, from the trial events (ArenaLights), empty when none is lit.
    nodes, edges = _scope("Status")
    (tile,) = [i for i, n in enumerate(nodes) if n.findtext(f"{W}Combinator/{CONTROL}Name") == "stimulusTile"]
    (selector,) = [a for a, b, _ in edges if b == tile]
    assert nodes[selector].findtext(W + "Selector") == "Tile" and _into(nodes, edges, selector) == {"Source1": "ext:ArenaLights"}
    (lights,) = [a for a, b, _ in edges if b == selector]
    assert _into(nodes, edges, lights) == {"Source1": "TrialEvents"}
    # startZoneTile, which app-rig-control's arena view reads: the start tile of the trial drawn last, set at its Iti event.
    (start,) = [i for i, n in enumerate(nodes) if n.findtext(f"{W}Combinator/{CONTROL}Name") == "startZoneTile"]
    (selector,) = [a for a, b, _ in edges if b == start]
    assert nodes[selector].findtext(W + "Selector") == "Trial.startZoneTile"
    (pick,) = [a for a, b, _ in edges if b == selector]
    assert _kind(nodes[pick]) == "trl:PickTrialEvents" and nodes[pick].findtext(f"{W}Combinator/{TRIALS}Kind") == "Iti"
    assert _into(nodes, edges, pick) == {"Source1": "TrialEvents"}


def test_the_live_position_is_every_public_field_of_live_position_a_few_times_a_second():
    # Rig Control's live panel: each public field of LivePosition is a metric of its name, so adding one is a field and a name.
    source = (ROOT / "src" / "TaskLogic" / "LivePosition.cs").read_text(encoding="utf-8")
    body = re.search(r"public class LivePosition\s*\{(.*?)\n\}", source, re.DOTALL).group(1)
    fields = re.findall(r"^\s{4}public (?:string|double|bool|int) (\w+)", body, re.MULTILINE)
    assert fields == ["mouseTile", "mouseXCm", "mouseYCm", "inStartZone", "startWaitSeconds"]
    assert re.search(r'Metrics = "([^"]+)"', body).group(1) == ",".join(fields)
    nodes, edges = _scope("Status")
    (positions,) = [i for i, n in enumerate(nodes) if _kind(n) == "ext:LivePositions"]
    assert _into(nodes, edges, positions) == {"Source1": "PositionRows", "Source2": "TileMap", "Source3": "ArenaLayout", "Source4": "TrialEvents"}
    assert 0 < float(nodes[positions].findtext(f"{W}Combinator/{{clr-namespace:;assembly=Extensions}}IntervalSeconds")) <= 0.5
    (report,) = [b for a, b, _ in edges if a == positions]
    assert _kind(nodes[report]) == "orcl:ReportTrialMetrics" and nodes[report].findtext(f"{W}Combinator/{CONTROL}Members") == ",".join(fields)


def test_the_rng_seed_is_logged_at_trial_1s_start():
    assert lint.rng_seed_problems(WORKFLOW) == []


# The lab's rules for every workflow (coen_rigs.rigs.workflow_lint), the shared ones as workflow_checks' tests, unmodified.
WORKFLOW = lint.Workflow(ROOT)
globals().update(workflow_checks.tests(ROOT))


def test_the_arena_s_devices_are_pinned():
    # ArenaHardware's devices, pinned: dropping one fails here, not at the rig.
    assert lint.required_devices(WORKFLOW) == [
        ("TimestampGeneratorGen3-Main", "timestampGeneratorGen3"), ("BehaviorBoard-Main", "behaviorBoard"),
        ("LicketySplit-Left", "licketySplit"), ("LicketySplit-Right", "licketySplit"),
        ("Camera-Overhead", "camera"), ("LedArena-Main", "ledArena")]


def test_no_device_is_opened_by_hand():
    assert lint.hand_opened_devices(WORKFLOW) == []


def test_no_wall_clock_wait_inside_task_logic():
    assert lint.wall_clock_waits(WORKFLOW) == []


def test_every_harp_delay_runs_on_the_timestamp_clock():
    _, off = lint.harp_delays_off_the_clock(WORKFLOW)
    assert off == []


def test_deploy_names_only_what_the_repo_has():
    # As the dome tasks' deploy.ps1: the Python environment only, no rig.yml template or rig folder of its own.
    text = (ROOT / "scripts" / "deploy.ps1").read_text(encoding="utf-8")
    for gone in ("examples/rig.py", "rig-template.yml", "C:\\RigConfigs"):
        assert gone not in text
    # uv.lock is committed, so the environment is the locked one.
    assert "&uv sync --locked" in text and (ROOT / "uv.lock").exists()
