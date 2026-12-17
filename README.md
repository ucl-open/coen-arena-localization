# coen-arena-localization

The LED arena localization task: after the interval, once the mouse has stayed in the start tile for its dwell, one floor tile lights, and the mouse answers by licking a spout. Each trial condition names its target spout and the tile or tiles that cue it; the lit tile need not be the spout's own. It is a lib-coen-rigs project on the lab's shared blocks (lib-coen-rigs, [Building Blocks](https://github.com/Coen-Lab/lib-coen-rigs/blob/main/docs/articles/building-blocks.md)). It is built from Hamid Türker's arena prototype (`coen-av-arena`'s first version: the tile zones from lit-tile camera masks, the start zone and the trial flow), rewritten on the lab's trial loop and task file.

The rig's hardware is in `C:\Coen-Lab-Local\RigConfigs\<MACHINE-NAME>\rig.yml`. The arena is its `ledArena.main` entry: the tiles and spout tiles, `camera` (the overhead camera, `Camera-Overhead`), `tracking` (`threshold`, `mouseIsDark`, `minAreaPixels`) and `tileMapping` (`threshold`, `settleFrames`). Tracking and tile mapping are the rig's, not the task file's.

## Running an experiment

app-rig-control launches the workflow with `--property:SubjectId=<lab ID> --property:SessionId=<n>`. The task's settings are the task file's: app-rig-control writes the file chosen at launch from `config\task*.yml`, with the Experiment page's edits, checked against `src\DataSchemas\ucl_open_coen_arena_localization_task.json`, at `TaskPath`, read at Go. The training stages are the share's Mouse Curriculum (`K:\config\curricula\coen-arena-localization\<task file stem>.conditions.yml`): at launch app-rig-control writes the stage's values over the task file's and fills `curriculum`, the only record of the stage; Go refuses it empty. The trial mix is `trialConditions`, each `{weight, pairs, set}`; every condition sets its `target` (`left` or `right`, the spout and valve it rewards), and its trialType is its target. Every condition also sets `visualStimulus.tile`, the tile or tiles its target's trials light (a cue: it need not be the tile rig.yml's `spoutTiles` puts under that spout), so no trial's tile is drawn apart from its target; a condition without one is refused at Go and by the task model, and the task's own `visualStimulus.tile` is a fallback no trial draws. Every task value is a list, one entry drawn per trial, but the experiment fields (`rngSeed`, `curriculum`, `trialConditions`) and `repeats`.

On a rig's first launch, once the tiles are mapped and Go has written `Settings\Settings_TileMap_<time>.json`, open it and confirm all 25 tiles have similar `zonePixelCount`, and that `cameraRotationDeg` is about 0 and `mirrored` false for an upright camera.

The arena has no speakers and no projector: every sound is `mute` and every penalty flash 0, refused otherwise.

However the workflow ends (a stop, a failed tile mapping or any error), lib-coen-rigs' `LedArena` piece turns every LED off as it closes the port, though not when Bonsai is killed.

## A trial

The trial is lib-coen-rigs' `TrialLoop` on the Harp clock, running this task's rules (`TrialRules` in `src\TaskLogic\TrialLogic.cs`), with a start gate. Before the first trial the tiles are mapped: each tile is lit white in turn, and the convex hull of its pixels in the overhead camera's image above `tileMapping.threshold` becomes its zone, so the dark gaps between its LEDs, or a mouse on it while it was mapped, leave no hole (`TileMapper`, written as `Settings_TileMap`); a pixel already bright in the all-off frame before the tile (a reflection, a status light) is no tile's. A lit pixel stays its own tile's and an unlit one in two zones goes to the tile whose lit centroid is nearer; a tile that lights more than 5% of its pixels where an earlier one lit (more than a shared border) stops the mapping, a fixed fraction (`TileMapping.MaxSharedLitFraction`) until rig.yml's `tileMapping` can carry one. A tile whose zone has fewer than 70% of the median tile's zone pixels (`TileMapping.MinZoneMedianFraction`, a first guess to check on the arena), as when a patch bright with every tile off lies across its edge and takes part of it, stops the mapping before Ready, naming the tile, its pixel count and the median. The finished map is fitted to rig.yml's tile centres (`ArenaCoordinates`), and a tile the fit puts more than half the smallest tile pitch from its centre (`ArenaCoordinates.MaxErrorPitchFraction`, a guess until the arena's real error is seen), as two tiles swapped in rig.yml do, stops the mapping before Ready, naming the worst tiles and sending you to the arena preflight; the fit's error is in `Settings_TileMap`, with the fitted `cameraRotationDeg` and `mirrored`. An upright camera reads `cameraRotationDeg` about 0 and `mirrored` false. A whole 5 x 5 arena wired end to end reversed fits with no error as a half turn, `cameraRotationDeg` about 180 and `mirrored` false, just as a camera turned round reads, so the mapping cannot tell them apart: tile01 and the spout tiles are confirmed by eye at the arena preflight. Every camera frame, the mouse is the largest blob darker (or brighter) than `tracking.threshold` of at least `tracking.minAreaPixels` (`MouseTracker`), logged in `WorkflowData_Position`. Each trial is drawn at the start of its interval. It starts once the interval (`itiMinSeconds` to `itiMaxSeconds`) and the lick quiet wait have passed and the mouse has been found inside `startZone.tile` in every frame for `startZone.dwellSeconds` (`StartZone`); the time the gate and quiet wait hold the start is `quietWaitSeconds`. A start tile `null` (`tile: [null]`, as the lab writes an absent list value; a condition may set it, as any per-trial value) is no start zone: the trial starts wherever the mouse is, its row's `startZoneTile` is empty and `startZoneDwellSeconds` NaN (the lab's mark of an unused value, `nanWhen` in `schemas\trial-columns.yml`), and `inStartZone` in `WorkflowData_Position` stays false. The stimulus lights `visualStimulus.tile` at its colour times `brightness`. The response window opens `stimulusToResponseWindowSeconds` later for `responseWindowSeconds`: the first lick in it is the choice and ends the trial, `correct` at the target's spout (rewarded at that valve) or `incorrect` (`penalty.incorrect`'s timeout); none is `noResponse` (`penalty.noResponse`'s timeout), or `auto` on an auto-reward trial (drawn with `autoRewardProbability`, the lab's auto-reward value, logged as `autoReward`), rewarded at the target's valve with no timeout and never repeated; with `autoRewardProbability` 1, `penalty.noResponse` may be null. The tile goes off `stimulus.responseToStimulusOffSeconds` after the response, or `stimulus.durationSeconds` after onset, whichever is first. Repeats follow `repeats`.

## Data

| File | What |
|---|---|
| `WorkflowData_Trials` | One row per trial, the columns of `schemas\trial-columns.yml` (the lab's shared block with its quietWait, conditions and autoReward blocks, then `target`, `choice`, `choiceTime`, `repeatCount`, the tile and its colour, the start zone, the mouse at the stimulus) |
| `WorkflowData_Position` | One row per overhead camera frame, the columns of `schemas\position-columns.yml` |
| `Settings\Settings_Task_<time>.json`, `Settings_Combinations_<time>.json`, `Settings_TileMap_<time>.json` | The task as read at Go, every combination built at Go, and the tile map (each tile's lit and zone pixel counts, centroid, bounding box and fit error in cm, and the fit's RMS error) |
| `LedArena-Main\`, `Camera-Overhead\` and each Harp device's folder | Each device's own log: the arena's frames and lines, the overhead video |

## The workflow

`src\main.bonsai`, in data-flow order: the launch properties (`SubjectId`, `SessionId`, `ConfigRoot`, `TaskPath`, `LaunchId`), `ReadLabRig`, `Initialization` (the controller, `LaunchSettings`, `EndAfterStop`), `ExperimentLogs`, `Hardware` (`ArenaHardware`, `LabClockReady`), `Rewards` and the two valves, `TaskLogic`, `ExperimentRecords` and `LiveView`. The experiment declares no parameter or command of its own: the task's settings are the task file's, and the valve pieces declare `RewardValve-Left.Reward` and `RewardValve-Right.Reward`. The tiles are mapped before Ready: once the LED arena has announced itself, `TileMapper` lights each of rig.yml's `ledArena.main.tiles` in turn, and the finished map is announced as the Ready stage `TilesMapped` (ArenaHardware's `WorkflowStages`, with `LabClockChecked`). At Go, `CheckTaskAtGo` refuses a tile that is not one of rig.yml's, or a target with no `spoutTiles` entry, naming it and listing the rig's, once for each condition however many combinations it has. The metrics are the current trial's `trialNumber`, `trialType`, `rewardOfferedUl` and `target`, the stage's `curriculumStage`, `stimulusTile` (the tile lit now, empty when none is), and for Rig Control's live panel the mouse now, four times a second of Harp time (`LivePositions`): `mouseTile` (the tile it is on, empty on none or not found), `mouseXCm` and `mouseYCm` (its place in arena cm, NaN when not found: the camera's pixels fitted to rig.yml's tile centres, `xCm` and `yCm`, by an affine least-squares fit of the tile map's centroids, `ArenaCoordinates`) and `inStartZone`. A new live metric is a public field of `LivePosition` and its name in `Status`' last `ReportTrialMetrics`. The arena has no speakers, so each outcome goes into `TrialOutcomeRewards`, which sets off only its reward. `scripts\check-workflow.ps1` runs the lab's workflow check (run `.bonsai\Setup.ps1` first).

## Shared Blocks

The arena's hardware, logging and rewards come from the lab's library (lib-coen-rigs; what each takes and gives: [Building Blocks](https://github.com/Coen-Lab/lib-coen-rigs/blob/main/docs/articles/building-blocks.md)). `tests\test_workflow.py` fails when the workflow uses a block this table does not list.

| Block | Job in this task | File |
|---|---|---|
| `ReadLabRig` | Reads this machine's rig.yml into the lab rig model (`RigConfigs`, `RigFile`, `ConfigRoot`), first | `CoenRigs.Rigs:ReadLabRig.bonsai` |
| `ExperimentControl` | The controller over TCP 5561: the launch's `SubjectId`, `SessionId` and `LaunchId`, Go and stop | `CoenRigs.Control:ExperimentControl.bonsai` |
| `LaunchSettings` | `SubjectId` and `TaskPath` at Start, `ExperimentIds` at Go | `CoenRigs.Control:LaunchSettings.bonsai` |
| `EndAfterStop` | Ends headless Bonsai if its teardown is held up 2 s after the stop | CoenRigs.Control |
| `ExperimentLogs` | The experiment folder at Go (`PathPrefix`), `WorkflowData_Events`, `Settings_Rig`, `Settings_Experiment` and the Recording phase | `CoenRigs.Blocks:ExperimentLogs.bonsai` |
| `ArenaHardware` | Every arena device as a piece, each logging itself: the timestamp generator (`Timestamp`), the Behavior board, both Lickety Splits (`LickStateLeft`, `LickStateRight`), `Camera-Overhead` and `LedArena-Main`; Ready once each has answered and `TilesMapped` and `LabClockChecked` have come | `CoenRigs.Blocks:ArenaHardware.bonsai` |
| `LabClockReady` | The lab clock checked at Start, announced as `LabClockChecked` | `CoenRigs.Logging:LabClockReady.bonsai` |
| `Rewards` | `RewardRequests`, `RewardDelivered` and each reward logged | `CoenRigs.Devices:Rewards.bonsai` |
| `RewardValve` | Each valve's calibration, manual drop and rewards (`RewardValve-Left`, `RewardValve-Right`) | `CoenRigs.Devices:RewardValve.bonsai` |
| `AnnounceStage` | Announces the tile map as the Ready stage `TilesMapped` | CoenRigs.Core |
| `LogDataSchema` | The tile map as `Settings_TileMap` | `CoenRigs.Logging:LogDataSchema.bonsai` |
| `TaskFileText` | The task file's text at Go (`TaskText`) | `CoenRigs.Core:TaskFileText.bonsai` |
| `ReportMetric` | `curriculumStage`, `target` and `stimulusTile` (the tile lit now) | CoenRigs.Control |
| `ConditionedTaskLogs` | `Settings_Combinations`, `Settings_Task` and `WorkflowData_Trials` | `CoenRigs.Blocks:ConditionedTaskLogs.bonsai` |
| `LogWorkflowData` | `WorkflowData_Position`, one file for the experiment | `CoenRigs.Logging:LogWorkflowData.bonsai` |
| `OnNextTick` | The rules given to the trial loop on the next Harp tick once the experiment folder exists | CoenRigs.Core |
| `PickTrialEvents` | Each trial's Start and Outcome from `TrialEvents` | CoenRigs.Trials |
| `LogRngSeed` | The rules' seed at trial 1's start | `CoenRigs.Logging:LogRngSeed.bonsai` |
| `TrialOutcomeRewards` | Each outcome's reward into `RewardRequests`, then its row into `TrialRow` once its valve's `RewardDelivered` came (TrialOutcomeEffects' reward half: no speakers, so no penalty sound) | `CoenRigs.Blocks:TrialOutcomeRewards.bonsai` |
| `ReportTrialMetrics` | `trialNumber`, `trialType` and `rewardOfferedUl`; and the live position's `mouseTile`, `mouseXCm`, `mouseYCm` and `inStartZone` (each a field of `LivePosition`) | CoenRigs.Control |
| `ExperimentRecords` | The controller's events, the Harp device records and `manifest.json` with `ExpectedFiles`, the trial columns and `WorkflowData_Position=schemas\position-columns.yml` | `CoenRigs.Blocks:ExperimentRecords.bonsai` |
| `StreamDevices` | The live view: data on 5556, video on 5558 (`Camera-Overhead`), last | CoenRigs.LiveView |

## Layout

| Path | What |
|---|---|
| `config\task-localization.yml` | The task file, the first stage's values with `curriculum` empty |
| `src\main.bonsai` | The workflow |
| `src\TaskLogic\` | The task's C# (its README lists the files), tested by `tests\Extensions.Tests` |
| `src\ucl_open_coen_arena_localization\task.py` | The task model; `uv run regenerate-schemas` writes the schema and the generated C# from it |
| `schemas\` | The trial and position columns |
| `config\main.layout` | The editor's layout, which `.bonsai\Setup.ps1` puts in place |
| `scripts\check-workflow.ps1` | The lab's workflow check |
| `scripts\deploy.ps1` | Makes the Python environment (`uv sync --locked`), as the dome tasks' does; Bonsai, its packages and the task C# come from `.bonsai\Setup.ps1` |
| `tests\` | pytest (`uv run pytest -n auto`), the workflow's checks in `tests\test_workflow.py`, and the C# tests (`dotnet test tests\Extensions.Tests`) |
