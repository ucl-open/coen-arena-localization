# coen-arena-localization

The LED arena localization task: after the interval, once the mouse has stayed in the start tile for its dwell, one floor tile lights, and the mouse answers by licking the spout the trial's target names. It is a lib-coen-rigs project on the lab's shared blocks (lib-coen-rigs, [Building Blocks](https://github.com/Coen-Lab/lib-coen-rigs/blob/main/docs/articles/building-blocks.md)). It is built from Hamid Türker's arena prototype (`coen-av-arena`'s first version: the tile zones from lit-tile camera masks, the start zone and the trial flow), rewritten on the lab's trial loop and task file.

The rig's hardware is in `C:\Coen-Lab-Local\RigConfigs\<MACHINE-NAME>\rig.yml`. The arena is its `ledArena.main` entry: the tiles and spout tiles, `camera` (the overhead camera, `Camera-Overhead`), `tracking` (`threshold`, `mouseIsDark`, `minAreaPixels`) and `tileMapping` (`threshold`, `settleFrames`). Tracking and tile mapping are the rig's, not the task file's.

## Running an experiment

app-rig-control launches the workflow with `--property:SubjectId=<lab ID> --property:SessionId=<n>`. The task's settings are the task file's: app-rig-control writes the file chosen at launch from `config\task*.yml`, with the Experiment page's edits, checked against `src\DataSchemas\ucl_open_coen_arena_localization_task.json`, at `TaskPath`, read at Go. The training stages are the share's Mouse Curriculum (`K:\config\curricula\coen-arena-localization\<task file stem>.conditions.yml`): at launch app-rig-control writes the stage's values over the task file's and fills `curriculum`, the only record of the stage; Go refuses it empty. The trial mix is `trialConditions`, each `{weight, pairs, set}`; every condition sets its `target` (`left` or `right`, the spout and valve it rewards), and its trialType is its target. Every task value is a list, one entry drawn per trial, but the experiment fields (`rngSeed`, `curriculum`, `trialConditions`) and `repeats`.

The arena has no speakers and no projector: every sound is `mute` and every penalty flash 0, refused otherwise.

## A trial

The trial is lib-coen-rigs' `TrialLoop` on the Harp clock, running this task's rules (`TrialRules` in `src\TaskLogic\TrialLogic.cs`), with a start gate. Before the first trial the tiles are mapped: each tile is lit white in turn and its pixels in the overhead camera's image above `tileMapping.threshold` become its zone (`TileMapper`, written as `Settings_TileMap`). Every camera frame, the mouse is the largest blob darker (or brighter) than `tracking.threshold` of at least `tracking.minAreaPixels` (`MouseTracker`), logged in `WorkflowData_Position`. Each trial is drawn at the start of its interval. It starts once the interval (`itiMinSeconds` to `itiMaxSeconds`) and the lick quiet wait have passed and the mouse has been found inside `startZone.tile` in every frame for `startZone.dwellSeconds` (`StartZone`); the time the gate and quiet wait hold the start is `quietWaitSeconds`. The stimulus lights `visualStimulus.tile` at its colour times `brightness`. The response window opens `stimulusToResponseWindowSeconds` later for `responseWindowSeconds`: the first lick in it is the choice and ends the trial, `correct` at the target's spout (rewarded at that valve) or `incorrect` (`penalty.incorrect`'s timeout); none is `noResponse` (`penalty.noResponse`'s timeout). The tile goes off `stimulus.responseToStimulusOffSeconds` after the response, or `stimulus.durationSeconds` after onset, whichever is first. Repeats follow `repeats`.

## Data

| File | What |
|---|---|
| `WorkflowData_Trials` | One row per trial, the columns of `schemas\trial-columns.yml` (the lab's shared block, then `target`, `choice`, `choiceTime`, `repeatCount`, the tile and its colour, the start zone, the mouse at the stimulus) |
| `WorkflowData_Position` | One row per overhead camera frame, the columns of `schemas\position-columns.yml` |
| `Settings\Settings_Task_<time>.json`, `Settings_Combinations_<time>.json`, `Settings_TileMap_<time>.json` | The task as read at Go, every combination built at Go, and the tile map |

## Layout

| Path | What |
|---|---|
| `config\task-localization.yml` | The task file, the first stage's values with `curriculum` empty |
| `src\main.bonsai` | The workflow |
| `src\TaskLogic\` | The task's C# (its README lists the files), tested by `tests\Extensions.Tests` |
| `src\ucl_open_coen_arena_localization\task.py` | The task model; `uv run regenerate-schemas` writes the schema and the generated C# from it |
| `schemas\` | The trial and position columns |
| `tests\` | pytest (`uv run pytest -n auto`) and the C# tests (`dotnet test tests\Extensions.Tests`) |
