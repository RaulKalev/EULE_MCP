# LightCalcs: lighting calculations

The `lightcalcs` tool group runs lighting calculations in the LightCalcs plugin
([RaulKalev/Revit.LightCalcs](https://github.com/RaulKalev/Revit.LightCalcs)): it reads rooms, luminaires and their light
files, gives a type its light file, starts a calculation, reads its results, writes the PDF report and draws results in a plan view. The tools call the plugin's own automation API in the same Revit
session, so an agent gets the same rooms, luminaires and values as the plugin's window. They never open the window.
Only `draw` changes the model: a layout found with them is placed with the connector's placing tools.

| Tool | Access | Purpose |
|---|---|---|
| `revit_lightcalcs_status` | Read-only | Whether the plugin is loaded, which build answers, whether its window is open, the project's areas and the state of their results. Call first. |
| `revit_lightcalcs_list_rooms` | Read-only | The rooms of a level (open model and loaded links) with their luminaire counts. |
| `revit_lightcalcs_list_luminaires` | Read-only | The luminaire types in rooms with their light files, and the types without a usable one. |
| `revit_lightcalcs_set_light_file` | Direct (the plugin's settings) | Gives a luminaire type the IES or LDT file the user named, in every area of the project. |
| `revit_lightcalcs_run` | Direct (the plugin's areas) | Starts the calculation of rooms (a new area) or of an existing area with the settings given. |
| `revit_lightcalcs_set_zones` | Direct (the plugin's areas) | Adds, changes, removes or lists an area's escape routes and open areas for emergency lighting. |
| `revit_lightcalcs_try_layout` | Read-only | Calculates up to 12 layouts of a luminaire type in one room without placing anything. |
| `revit_lightcalcs_job` | Direct (the plugin's areas) | A calculation's state or a trial's layouts, waiting for its end (`waitSeconds` up to 25), or `cancel`. |
| `revit_lightcalcs_get_results` | Read-only | Lux, uniformity, UGR, zones and the plugin's verdicts, by `jobId` or `area`. |
| `revit_lightcalcs_report` | Direct (a file) | Writes the PDF report of the plugin's report dialog, with CSV files if asked. |
| `revit_lightcalcs_preview_draw` / `revit_lightcalcs_draw` | Read-only / approval | Draws an area's results in a plan view, or removes the drawing (`remove`). |

The group is not in the `core` profile: find the tools with `revit_tools_search`, or start the bridge with
`--tool-groups lightcalcs`. `run`, `job` and `get_results` need automation API 2 in the plugin, `set_light_file` 3, `try_layout` 4, `report` and
`draw` 5, `set_zones` and `zones` in `run` 6. Except for `draw` they ask
for no approval in Revit, because the areas and light files are the plugin's own data beside the model.

## Calculating

1. `revit_lightcalcs_run` with the rooms and what the user said. Nothing is calculated while something only the user can
   decide is missing: `result.missing` lists the settings and `result.typesWithoutUsableLightFile` the types. Ask once for
   all of it. The file the user names goes in with `revit_lightcalcs_set_light_file` (show them `fileSays`, `notes` and
   `areasToCalculateAgain`); a type that does not belong to the calculation goes in
   `leaveOutTypes`.
2. The answer has the `jobId`, `settings` with `notGiven` (values from the area or the plugin's starting values, such as
   the reflectances) and `notes`. Tell the user both.
3. `revit_lightcalcs_job waitSeconds=25` until `completed`.
4. `revit_lightcalcs_get_results`: report values and verdicts as they are. `Outdated` results are not judged.

Repeat with `area` after a change in the model or to try another setting; with `rooms` every run adds an area.

## Emergency lighting

Emergency lighting is judged on zones (EN 1838), by the plugin's own code: without them the values have no verdict.

1. Ask the user, with the rest that is missing: where the escape routes run, how wide they are, and which rooms are open areas. Never decide
   these yourself. The user can also draw the middle of a route as detail lines; pass their ids as `lineIds`.
2. New rooms: `revit_lightcalcs_run` with `mode=Emergency` and `zones`. An existing area: `revit_lightcalcs_set_zones`, then
   `revit_lightcalcs_run area=<name> mode=Emergency`. An open area of a whole room is `{"kind":"OpenArea","room":"204"}`; a route has `points` along its
   middle and `widthM`. `revit_lightcalcs_set_zones` with only `area` gives the rooms' outlines and the zones there are.
3. Tell the user `judgedWidthM` (the part of the width that is judged), `outsideTheRooms` above 0 and `notes`.
4. `revit_lightcalcs_get_results`: the zones with their checks and verdicts, as they are.

Points are in metres in the model's internal coordinates; the connector's other tools give millimetres. A zone with an existing name is
changed and keeps what is not given. High-risk places and safety equipment are marked in the plugin's window; they can be listed and removed here.

## Finding a layout

For a request like "find a layout for class 204 that gives 500 lx" (normal lighting, one room at a time). Trial luminaires are never
placed in the model to be calculated: the plugin calculates them from their points, so there is nothing to clean up.

1. `revit_lightcalcs_try_layout` with the room, 3 to 5 `layouts` and what the user said. What is missing comes back as in a run; ask once
   for all of it: luminaire type and its light file, mounting height, spacing and height of the points, maintenance factor, required
   values, and `keepTypes` when the room already has luminaires (which ones stay).
2. `revit_lightcalcs_job waitSeconds=25` until `completed`. Each layout has its values, `verdict` and `checks`.
3. Vary only the layout, from what the checks say: too few lux needs more luminaires, a low uniformity more even steps
   (`columnStepM` near `rowStepM`), a high UGR usually another luminaire. Look for the fewest luminaires that pass, with one
   layout below that fails.
4. **Stop** when that is found, or when 4 calls gave no pass, or when more luminaires no longer help (UGR). Then tell the user which check
   limits it and what could change: the luminaire, its height, the requirement. Never change what the user said to reach a pass.
5. Show the user the passing layouts (count, steps, lx, uniformity, UGR) and let them choose. Luminaires that must go are deleted only when
   the user says so.
6. Place the chosen layout once, from its `place`, with the preview first when the tool has one. The user approves it in Revit; in
   Direct Edit mode Revit does not ask, so get the user's yes to this layout in the conversation first:
   - `on: level`: `revit_place_family_instances` with `typeId`, `levelName` and `placements` (`z` is the height above that level).
   - `on: ceilingFace`: `revit_preview_place_on_face`, then `revit_place_on_face`, with `typeId`, `mountOn=ceiling`, `maxDistanceMm` and
     `placements`. `NoFace` means that the ceiling is not at the mounting height: ask, do not raise the distance.
   - `on: other`: the family needs a host element (`placementType` says which kind); ask the user how it is placed.
7. `revit_lightcalcs_run` on the room with the same settings, with `leaveOutTypes` for luminaires that did not count in the trial. Its result is
   the one to report. It must match the trial's within rounding; if it does not, compare the placed heights, turn and count, and say so.
8. If the user wants another layout afterwards, delete the elements placed in step 6 (their ids are in the answer) with the user's approval
   before placing the next, so that only one layout is in the model.

A trial's values are gone when Revit closes. Emergency lighting is not tried this way: it is judged on zones.

## The report

For "make a report of these": the areas must be calculated already.

1. `revit_lightcalcs_report` with `areas` (without them: the ones ticked in the plugin's report dialog). Leave out what the user did not say; the
   plugin then takes it from its report dialog, so the PDF is the one the window would save.
2. `revit_lightcalcs_job waitSeconds=25` until `completed`.
3. Tell the user the `path`, the page count, `areasLeftOut`, areas with `Outdated` results (they get no verdict) and `emptyProjectFields`. The
   project details are typed in the plugin's report dialog; do not make them up.

An existing file is refused: ask before `overwrite=true`. Without a `path` the file goes beside the last report or the model, under a free name.

## Drawing results in a view

1. `revit_lightcalcs_preview_draw` with `area` and, unless the active view is the right plan, `view`. Check the warnings: a plan of another level is
   named there. An earlier LightCalcs drawing in the view is replaced.
2. `revit_lightcalcs_draw` with the same arguments. The user approves it in Revit; in Direct Edit mode Revit does not ask, so get the user's yes
   to the view in the conversation first.
3. Tell the user what the colours mean (`colours`): no legend is drawn.
4. `remove=true` with the `view` takes the drawing away again, and only that. Its `LightCalcs_` region, line and text types stay in the model.

The drawing does not follow the model: after a new calculation draw it again.

## Rules

- **Never assume a light file, a maintenance factor or a required value.** A type in `typesWithoutUsableLightFile` cannot
  be calculated: ask the user for the manufacturer's IES or LDT file. Do not search the disk for one that looks right.
- Illuminance comes only from the plugin. Do not estimate it from flux and area.
- `withoutVerdict=true` only when the user agreed to values without a pass or fail.
- An open plugin window refuses a run (it would write its own copy over the area); reading works. If it is opened during
  a run, the results are saved in the area by the next `revit_lightcalcs_job` after it is closed.
- The plugin works on the active document. `document=` naming another one returns `active_document_required`.
- A room number can repeat on other levels or in a link. An ambiguous one is refused with `result.candidates`: pass the
  room's `key` or a `level`.

## How the plugin is found

The plugin exposes `LightCalcs.Automation.LightCalcsAutomation.Run(UIApplication, string)`; its
`docs/ai-automation-api.md` describes the JSON. The connector finds it by reflection
([`LoadedPluginScan`](../RevitMCP.Addin/PanelSchematics/LoadedPluginScan.cs), shared with PanelSchematics). ricaun
AppLoader keeps an old build loaded after a hot reload, so the newest build is chosen, every result names it in `plugin`,
and a warning lists the others. `plugin_unavailable` means that no loaded build has the API.

## Trying it in Revit

A new connector version can be tried on one computer without publishing it to the company folder. Build the solution
there, load `RevitMCP.Addin\bin\Release\net8.0-windows\RevitMCP.Addin.dll` with ricaun AppLoader and use the bridge built
beside it (`RevitMCP.Bridge\bin\Release\net8.0\RevitMCP.Bridge.exe`): the tool list is in the bridge, so the published one
does not offer new tools. The add-in started last registers for this Revit, so requests go to the build under test. Do not
open the published connector's window meanwhile (it can register itself again); `revit_get_connection_status` names the
add-in and bridge that answered.

If the bridge answers that the pinned Revit instance is not reachable, the shared default still names a Revit window that
was closed. `revit_list_instances` shows the running one; pin it with `revit_select_instance`.

1. Load LightCalcs and this connector, open a model with rooms and lighting fixtures, activate a floor plan.
2. `revit_lightcalcs_status`: `plugin.location` is the build under test, `windowOpen` is false.
3. `revit_lightcalcs_list_rooms`: the same rooms and areas as *Read rooms* on the plugin's Model page.
4. `revit_lightcalcs_list_luminaires rooms=["<number>"]`: the same types and counts as on its Luminaires page after ticking the room.
5. Activate a 3D view and repeat step 3: `validation_failed` with the levels to choose from; with `level` it works.
6. `revit_lightcalcs_run rooms=["<number>"] mode=Emergency`: `validation_failed`, `missing` names the spacing, height and factor; no area is added.
7. The same with them: `completed` in `revit_lightcalcs_job`, and `revit_lightcalcs_get_results` gives the values the window shows for the new area.
8. `revit_lightcalcs_set_light_file` for a type without a file: `revit_lightcalcs_list_luminaires` then shows it as usable, and the window's Luminaires page shows the same file. A path that does not exist is refused.
9. `revit_lightcalcs_try_layout` for an empty room with two layouts: `revit_lightcalcs_job` gives values for both, `revit_lightcalcs_status` shows no
   new area and the model has no new element. Place the passing one, run the room: the same values.
10. `revit_lightcalcs_report areas=["<area>"]`, then `revit_lightcalcs_job`: the PDF has the same pages as the one saved from the plugin's report dialog
    with only that area ticked.
11. `revit_lightcalcs_preview_draw` and `revit_lightcalcs_draw` for the area in a floor plan: the same picture as the window's *Draw in Revit view*. With
    `remove=true` the view is as before, and a repeat is refused because nothing is drawn there.
12. `revit_lightcalcs_run` with `mode=Emergency` and `zones` (an open area of the room and a route with its width): the same values and verdicts as an
    area with the same zones made on the plugin's Zones page. A route without `widthM` is refused with `missing`.
