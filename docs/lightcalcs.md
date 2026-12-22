# LightCalcs: lighting calculations

The `lightcalcs` tool group runs lighting calculations in the LightCalcs plugin
([RaulKalev/Revit.LightCalcs](https://github.com/RaulKalev/Revit.LightCalcs)): it reads rooms, luminaires and their light
files, starts a calculation and reads its results. The tools call the plugin's own automation API in the same Revit
session, so an agent gets the same rooms, luminaires and values as the plugin's window. They never open the window and
never change the model.

| Tool | Access | Purpose |
|---|---|---|
| `revit_lightcalcs_status` | Read-only | Whether the plugin is loaded, which build answers, whether its window is open, the project's areas and the state of their results. Call first. |
| `revit_lightcalcs_list_rooms` | Read-only | The rooms of a level (open model and loaded links) with their luminaire counts. |
| `revit_lightcalcs_list_luminaires` | Read-only | The luminaire types in rooms with their light files, and the types without a usable one. |
| `revit_lightcalcs_run` | Direct (the plugin's areas) | Starts the calculation of rooms (a new area) or of an existing area with the settings given. |
| `revit_lightcalcs_job` | Direct (the plugin's areas) | The calculation's state, waiting for its end (`waitSeconds` up to 25), or `cancel`. |
| `revit_lightcalcs_get_results` | Read-only | Lux, uniformity, UGR, zones and the plugin's verdicts, by `jobId` or `area`. |

The group is not in the `core` profile: find the tools with `revit_tools_search`, or start the bridge with
`--tool-groups lightcalcs`. The last three need automation API 2 in the plugin. They ask for no approval in Revit, because
the areas are the plugin's own data beside the model.

## Calculating

1. `revit_lightcalcs_run` with the rooms and what the user said. Nothing is calculated while something only the user can
   decide is missing: `result.missing` lists the settings and `result.typesWithoutUsableLightFile` the types. Ask once for
   all of it. A light file is chosen in the plugin's window; a type that does not belong to the calculation goes in
   `leaveOutTypes`.
2. The answer has the `jobId`, `settings` with `notGiven` (values from the area or the plugin's starting values, such as
   the reflectances) and `notes`. Tell the user both.
3. `revit_lightcalcs_job waitSeconds=25` until `completed`.
4. `revit_lightcalcs_get_results`: report values and verdicts as they are. `Outdated` results are not judged.

Repeat with `area` after a change in the model or to try another setting; with `rooms` every run adds an area.

## Rules

- **Never assume a light file, a maintenance factor or a required value.** A type in `typesWithoutUsableLightFile` cannot
  be calculated: ask the user for the manufacturer's IES or LDT file.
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
