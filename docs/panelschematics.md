# PanelSchematics plugin data

The `panelschematics` tool group lets an agent read and change what the PanelSchematics plugin
(Kilbiskeemid, [RaulKalev/PanelSchematics](https://github.com/RaulKalev/PanelSchematics), branch `Version2`)
keeps in a project: the panel tables, the "empty rows" that have no Revit circuit, the parameters a row is written
to, and the plugin's Extensible Storage (ES) stores.

The data tools do not call the plugin. They follow the plugin's storage formats, which are described in one
place: [`PanelSchematicsContract.cs`](../RevitMCP.Addin/PanelSchematics/PanelSchematicsContract.cs). That file
records the plugin commit it was read from. **When the plugin changes a schema, a row field or a parameter name,
update the contract with it.**

Drawing is the exception: the draw and page tools call the plugin's own automation API in the same Revit session
(see [Drawing through the plugin](#drawing-through-the-plugin)), so drawing has one implementation, the plugin's. So do
the test tools (see [Testing the plugin through its API](#testing-the-plugin-through-its-api)).

## Tools

| Tool | Access | Purpose |
|---|---|---|
| `revit_panelschematics_guide` | Read-only | Row fields, parameter mapping, stores, metadata keys, rules. Read first. |
| `revit_panelschematics_get_panel_table` | Read-only | A panel's circuits and empty rows merged in Rea nr order. Without `panel`: panels that have rows. |
| `revit_panelschematics_get_data` | Read-only | Everything else the plugin stores, per panel and for the project. |
| `revit_panelschematics_preview_edit_empty_rows` / `revit_panelschematics_edit_empty_rows` | Preview / approval | Add, change, remove empty rows. |
| `revit_panelschematics_preview_set_circuit_rows` / `revit_panelschematics_set_circuit_rows` | Preview / approval | Write row values to circuits, connected elements and detail items. |
| `revit_panelschematics_preview_set_panel_data` / `revit_panelschematics_set_panel_data` | Preview / approval | Metadata, Üheaegsustegur, Pingelang, cable length, orientation, colours, main panel, info link, schematic view. |
| `revit_panelschematics_preview_set_row_groups` / `revit_panelschematics_set_row_groups` | Preview / approval | Replace a panel's row groups. |
| `revit_panelschematics_preview_move_rows` / `revit_panelschematics_move_rows` | Preview / approval | Move rows (groups stay together) and renumber Rea Nr 1..n, like dragging in the plugin. |
| `revit_panelschematics_preview_draw` / `revit_panelschematics_draw` | Preview / approval | The plugin's Kirjuta + Joonista (`operation=draw`) or Uuenda väärtused (`updateValues`) on rows. |
| `revit_panelschematics_preview_create_pages` / `revit_panelschematics_create_pages` | Preview / approval | The plugin's Loo puuduvad for one panel: missing page views and sheets. |
| `revit_panelschematics_snapshot` | Read-only | The plugin's data snapshot (Andmete koopia), returned in the result only. Plugin API 2. |
| `revit_panelschematics_self_test` | Approval | The plugin's storage self test, always rolled back. Only on a copy of the test project. Plugin API 2. |

The group is not in the `core` profile: find the tools with `revit_tools_search`, or start the bridge with
`--tool-groups panelschematics`.

## The row model

A panel table is the panel's circuits plus its empty rows, ordered by **Rea nr**. Rea nr is shared: no two rows
of a panel may have the same number.

| Row | Where its values live | Row id (ties it to its detail items) | Group identity |
|---|---|---|---|
| Circuit | Parameters of the electrical circuit | The circuit's `id` text parameter | `C:` + circuit `UniqueId` |
| Empty row | JSON in the panel's `PanelSchematicsEmptyRows` entity | The row's `UniqueId` (a GUID) | `E:` + row `UniqueId` |

Schematic detail items carry the row id in their own `id` parameter.

### Which parameter gets which value

| Row field | Circuit | Connected elements | Detail items |
|---|---|---|---|
| `ReaNr` | `Rea Nr` (integer) | `Rea Nr` | `Rea Nr` |
| `GroupName` | `Group Name` | `Group Name` | `Group Name` |
| `GroupNr` | `Group Nr` | `Group Nr` | `Group Nr` |
| `CircuitBreaker` | `Circuit Breaker` | `Circuit Breaker` | `Circuit Breaker` |
| `WireTypeName` | cable type (2026) or wire type by name, plus text `Kaabel` | `Kaabel` | `Wire Type` (text) |
| `KlemmiNr` | `Klemmi Nr` | – | `Klemmi Nr` |
| `ApparentLoad` | `kW` (text, one decimal) | – | `kW` |
| `LisaKW` | `Lisa kW` | – | `Lisa kW` |
| `CircuitPhase` | `Phase` (integer) | – | `Phase` |
| `Samm` | `Samm` (integer) | – | `Samm` |
| `Symbol` | `Sümbol` (empty → `Kaitselüliti`) | – | `Sümbol` |
| `Rikkevooluga` | `Rikkevooluga` (`Jah` / `Ei`) | – | `Rikkevooluga` (yes/no parameters get 1/0) |

**Rea Nr and Sümbol are never written to detail items.** Kirjuta + Joonista compares a row's detail items with
the row (their `Rea Nr`, `Sümbol`, family and piece count) to decide which symbols to move to a new slot or
replace; the plugin itself writes the circuits with detail items off before it draws. Had the connector written
the new values onto the old pieces, the plugin would see nothing to redraw and leave the symbol in its old slot.
A write that changes them on a drawn row lists that row in `needsRedraw` with a warning: pass those rows to
`revit_panelschematics_draw`, or the user ticks them and runs *Kirjuta + Joonista*.

Empty group values and a Rea nr of 0 are not mirrored to connected elements, as in the plugin. Parameters that
do not exist or are read-only are reported in the preview (`missing`, `readOnly`) and skipped.

### Symbol names

A row's `Symbol` is a name from the team's `KilbiskeemiTingmärgid.json` (`SymbolMappings[].DisplayName`), which
the plugin maps to a detail family and type. The connector finds the file the way the plugin does (the EULE
Dropbox under the user profile, then other drives) and only reads it. `revit_panelschematics_guide` lists the
names by category, and a write whose `Symbol` is not in the file gets a warning with the closest names. It is a
warning, not a refusal, because the file may be out of reach on a machine.

## Extensible Storage stores

| Key | Schema | Stored on | Content |
|---|---|---|---|
| `emptyRows` | `PanelSchematicsEmptyRows` | Panel | JSON list of rows |
| `rowGroups` | `PanelSchematicsRowGroupsV1` | Panel | `{"v":1,"groups":[{"id","parent","deps","links"}]}` |
| `panelRecord` | `PanelSchematicsPanelRecordV1` | Panel | Panel → schematic view, by UniqueId |
| `panelMetadata` | `PanelSchematicsPanelMetadataV1` | Project Information | map `<panelId>_<fieldKey>` → text |
| `overviewValues` | `PanelSchematicsOverviewValuesV2` | Project Information | Üheaegsustegur and Pingelang per panel |
| `cableLengths` | `PanelCableLengthOverrides` | Project Information | override and original length per panel, metres |
| `orientations` | `PanelOrientations` | Project Information | 1 = horizontal box |
| `panelColors` | `PanelSchematicsPanelColorsV1` | Project Information | colour labels and each panel's label |
| `mainPanel` | `PanelSchematicsMainPanel` | Project Information | main panel id |
| `panelInfoLinks` | `PanelSchematicsPanelInfoLinksV2` | Project Information | panel → title-page detail item |

Read-only here: the legacy `PanelOverviewValues` and `PanelInfoLinks` stores (their entries are copied into the
V2 store on the first write, as the plugin does) and the picker histories `PanelSchematicsRecentCablesV1` /
`PanelSchematicsRecentSymbolsV1`, which the plugin maintains itself.

## Safety rules

Every write tool:

1. **Has a preview** that returns before/after values and a `stateToken`. Pass it to the write as
   `expectedStateToken` to have the write refused when the stored data changed in between.
2. **Needs approval** (unless Direct Edit is on), bound to the document like every other write tool.
3. **Is refused while the plugin's Kilbiskeemid window is open.** That window keeps the table in memory and
   saves it whole; its next save would overwrite the change. Other plugin windows only produce a warning.
4. **Never overwrites data it could not read.** An unreadable store, a conflicting schema or a payload from a
   newer plugin version stops the write.
5. **Edits stored JSON in place**, so other rows and fields the connector does not know stay exactly as stored.
6. **Checks worksharing ownership** of the panel, Project Information and every element it sets a parameter on.
7. **Writes a backup first** to `%LOCALAPPDATA%\RevitMCP\PanelSchematicsBackups\`; no backup, no write.
8. **Runs in one transaction and reads the result back**; a mismatch rolls the transaction back.

A schema that is not loaded yet (the plugin has not run in the session) is created exactly as the plugin would
create it: same GUID, name, vendor id, access levels and fields.

## What the connector does not do

- The data tools do not draw. New or changed rows reach the schematic through `revit_panelschematics_draw` (the
  plugin draws) or when the user runs *Kirjuta + Joonista*; values of detail items that already exist are updated directly.
- It does not delete the detail items of a removed empty row (it warns about them).
- It does not write the title-page detail item when metadata changes; the plugin does that from Kilbi andmed
  (the automation API does not cover the title page yet).

## Drawing through the plugin

`revit_panelschematics_draw` and `revit_panelschematics_create_pages` find the plugin's assembly
(`PanelSchematicsV2`) among the loaded assemblies and call
`PanelSchematics.Automation.PanelSchematicsAutomation.Run(UIApplication, string)` by reflection. Only JSON text and
Revit's `UIApplication` cross, so the call also works across Revit 2026's separate add-in load contexts. The request
and answer are in [`PluginAutomationProtocol.cs`](../RevitMCP.Addin/PanelSchematics/PluginAutomationProtocol.cs) and
in the plugin's `docs/ai-automation-api.md`.

- **Which plugin build answers.** A hot reload (ricaun AppLoader) leaves the previous `PanelSchematicsV2` loaded
  beside the new one, with the same `ApiVersion`. The connector takes the highest `ApiVersion`, then the newest build:
  the latest file time of `Assembly.Location` when every candidate has a file, otherwise (or on a tie) the one loaded
  last. Every result's `plugin` block names the answering assembly: `location`, `fileTimeUtc`, `mvid`,
  `assemblyVersion`, `apiVersion`, `loadOrder`, `candidateCount` and `chosenBy`. With more than one build loaded the
  result warns and lists the others; when the answering build is not the one under test, restart Revit.
- The plugin loads the panel's rows as its window does, chooses the rows each step takes as its buttons do, and runs
  the same handlers, as one Undo step named `… (AI)`. Its messages come back in `result.notices`; a question it
  would ask gets the declining answer.
- The preview tools are the plugin's `dryRun`: which rows it would write (`writesCircuit`) and draw (`draws`).
- **Drawing conflicts**: when the drawing shows another value than the row (edited by hand on the drawing), the call
  writes nothing and returns status `drawing_conflicts`. Show them to the user; run again with
  `onDrawingConflict=useTable` only when the user chose the table's values. See below.

### Drawing conflicts

The plugin compares every value the draw writes onto the detail items (its `docs/ai-automation-api.md`, section
"Drawing conflicts"). Each conflict is in `result.conflicts` as the plugin sends it, and in `conflictTable`, one line
per value:

| Key | Meaning |
|---|---|
| `reaNr`, `identity`, `groupNr`, `groupName` | The row. |
| `field` | `samm`, `phase`, `groupNr`, `groupName`, `circuitBreaker`, `kW` (kW + Lisa kW as drawn), `lisaKW`, `wireType`, `klemmiNr` (updateValues on Revit circuits). |
| `label`, `parameter` | The plugin's column label (Estonian) and the detail item parameter. |
| `drawingShown` | The drawing's value without invisible characters, on one line (`result.conflicts[].drawing` is the raw value). |
| `table` | What the row would write. |
| `drawingHasInvisibleCharacters` | The drawing's value has U+200B/C/D, U+FEFF, U+2060 or a soft hyphen: a deliberate hand edit. The tool warns. |
| `drawingValueCanBeKept` | False when the row cannot take the drawing's value (a Revit circuit's kW, a number that is not one, an unknown wire type); `note` says why. |
| `protected` | `circuitBreaker`, `kW`, `lisaKW` or `wireType`. |

- Show the user `drawingShown` against `table` and ask which to keep. To keep the drawing's values, change the rows
  first (`revit_panelschematics_set_circuit_rows`), then draw.
- `onDrawingConflict=useTable` overwrites the hand edits. Never choose it on the user's behalf.
- For protected fields `revit_panelschematics_draw` with `useTable` also needs `overwriteFields`, the fields the user
  chose to overwrite (e.g. `["circuitBreaker"]`). The tool first runs the plugin's dry run with `stop`; a protected
  conflict whose field is not named refuses the call (`drawing_conflicts`, nothing written).
- A preview with `useTable` lists the values it would overwrite and warns.

### Circuits moved to another panel

A circuit moved to another panel keeps its `id`, so the symbol drawn for it on the old panel's schematic stays linked
to it (PanelSchematics #92, PR #98).

- `draw` / `updateValues` on the old panel leave those symbols on the drawing unchanged (no row added, none renumbered,
  nothing deleted). The plugin lists them in `result.movedAway` (`reaNr` = the slot, `groupNr`, `groupName`,
  `nowOnPanel`, `handling`), the tool copies them to `movedAway` and warns, and `result.notices` carries the plugin's line.
- Tell the user to resolve them in the Kilbiskeemid window: Kirjuta + Joonista on that panel asks what becomes of each
  slot (keep an empty row, add a reserve, remove and renumber, or cancel). The connector never deletes those symbols
  and does not renumber rows for them.
- The data writes (`set_circuit_rows`, `edit_empty_rows`, `move_rows`) follow the plugin's rule: a circuit's values are
  not written into a detail item that sits on another panel's schematic (a plan view named after that panel, case
  ignored, or the view its panel record points to). Such items are skipped with a warning.
- Answers from a plugin before PanelSchematics PR #97 have no `field`, `label`, `drawingShown`, … ; the connector works
  `field` out from `parameter` and `drawingShown` from `drawing`.
- The document must be the active one (`active_document_required` otherwise). Writes are refused while the
  Kilbiskeemid window is open, like every other write.
- Without the plugin, or with a plugin from before the API, the tools answer `plugin_unavailable`: ask the user to
  run *Kirjuta + Joonista* themselves.
- `requireDocument` (optional on the four draw and page tools): a part of the active document's title or path, at
  least 3 characters. The plugin refuses and does nothing when the active document does not contain it. It needs
  plugin automation API 2 (an older plugin would ignore it), so a call with it answers `plugin_unavailable` on a
  version-1 plugin; without it the request is exactly the version-1 request and any plugin from version 1 on takes it.
- Pages need the project calibrated in Kilbiskeemide haldus (Kalibreeri); otherwise the plugin refuses.
- In a plan envelope (`revit_plan_submit`) for `draw`, name the Detail Items category (and Electrical Circuits) rather
  than element ids: the plugin creates new detail items whose ids are not known in advance.

## Testing the plugin through its API

Automation API version 2 of the plugin (PanelSchematics PR #94, `docs/automated-testing.md` there) adds two
operations for an agent that tests a plugin build in Revit. Both need the plugin with `ApiVersion` 2 or later; with an
older one they answer `plugin_unavailable` and say to update the plugin. Both work on the active document.

- `revit_panelschematics_snapshot` (read-only, no transaction, no file): `schemaCount`, `entityCount`,
  `localFileCount`, `problems` (stored data the plugin cannot read) and `snapshot`, the `PanelSchematicsDataSnapshot`
  that Andmete koopia saves. It comes back in the result only: the connector never sends the plugin's `path` /
  `overwrite`, so the tool writes no file. `includeSnapshot=false` leaves the body out of the result.
  `requireDocument` is optional.
- `revit_panelschematics_self_test` (approval): **only on a copy of the test project**. `requireDocument` is
  mandatory (e.g. `_AITEST`, a part of the copy's file name). Each Extensible Storage service writes a test entry
  through its own save method and reads it back inside one TransactionGroup that is always rolled back; a before and
  after snapshot then proves that nothing persisted. It changes nothing that persists, but runs real transactions
  (rolled back; the connector keeps them out of its checkpoint, plan and graph trackers). Refused for read-only or
  busy projects, while the Kilbiskeemid window is open, and for workshared projects unless `allowWorkshared=true`
  (a detached copy). `panel` picks the panel for the per-panel services (default: the plugin's lowest-id panel).
  The result has `results[]` per service (`pass`, `fail`, `skipped`), `summary`, `rollBack` and `persisted`. When
  `rollBack` is not `rolledBack` or `persisted.unchanged` is false the tool warns: close the project **without saving**.

The procedure (snapshot before, self test, draw with `requireDocument`, snapshot after, compare) is in the plugin's
`docs/automated-testing.md`. Its snapshot steps save files with `path`; through the connector the snapshots come back in
the result instead, so to use `tools/CompareDataSnapshots.ps1` the user saves them with Andmete koopia in the plugin.

## Empty-row operations

```json
[
  { "action": "add", "reaNr": 12, "insert": true,
    "values": { "GroupNr": "F12", "GroupName": "Reserv", "CircuitBreaker": "C16", "CircuitPhase": "1" } },
  { "action": "update", "uniqueId": "<row UniqueId>", "values": { "Symbol": "Kaitselüliti" } },
  { "action": "remove", "uniqueId": "<row UniqueId>" }
]
```

- `add` without `reaNr` puts the row at the end. With a taken `reaNr` it fails unless `insert` is true; then
  the unbroken run of rows from that number on moves down by one, including circuits (their `Rea Nr` parameter
  is written in the same transaction). Rows after the first free number keep their numbers.
- `update` and `remove` select the row by `uniqueId`, or by `reaNr` when exactly one empty row has it.
- A new row is built like the plugin's *Lisa rida*: `Rikkevooluga` = `Ei`, ticked for drawing, a fresh GUID.
- Removing the last row deletes the entity, as the plugin does.

## Moving and renumbering rows

`revit_panelschematics_move_rows` does what dragging rows in the plugin's table does (#87 in the plugin):

- The table is in the plugin's order: Rea Nr 1..99999, then rows with 0 or no number; rows with the same number by
  the plugin's tie key (circuits by element id, then empty rows by their UniqueId).
- Each move takes `rows` and exactly one of `before`, `after` (a row) or `to` (`start` / `end`). A group member
  brings its whole group, in table order; a drop next to another group lands before or after that whole group.
- Then every row gets Rea Nr 1..n in the new order. Only rows whose number changes are written: `Rea Nr` on the
  circuit and its connected elements, and `ReaNr` of the empty rows in the panel's store (every other field stays
  as stored). With no moves the tool only renumbers, which closes gaps and settles duplicate numbers.
- `pages` in the result is the number of schematic row pages the rows need (21 rows per page). The plugin's
  Kilbiskeemide haldus adds a title page on top (`PanelSheetPlan.PageCount`), so the sheet has `pages + 1` views;
  missing ones are made there.

```json
[ { "rows": ["123456", "#14"], "before": "#3" }, { "rows": ["E:<empty row UniqueId>"], "to": "end" } ]
```

A row is its identity from `get_panel_table`, a circuit's element id, an empty row's UniqueId or `#<Rea Nr>`.

## Testing

Pure logic (row editing, payload formats, contract lookups) is covered by `PanelSchematicsTests.cs`, the plugin
requests and API version checks by `PanelSchematicsPluginAutomationTests.cs`. The Revit
side needs a project with panels; a manual pass:

1. `revit_panelschematics_get_panel_table` for a panel and compare with the plugin's table.
2. Close the plugin window. Preview and add an empty row, open the plugin: the row is there and can be drawn.
3. Preview and change a circuit's `GroupName`: the circuit, its devices and its detail item show the new name.
3a. Move a drawn row with `move_rows`, open the plugin, tick the rows in `needsRedraw` and run Kirjuta + Joonista:
    the symbols move to their new slots (none left overlapping).
4. Open the plugin's table window and repeat a write: it is refused with `plugin_window_open`.
3b. With the plugin loaded: `preview_draw` for a panel, then `draw` on the rows a data write listed in `needsRedraw`;
    the symbols move, Ctrl+Z undoes the whole call. Change a Group Name on the drawing by hand and draw again: it
    stops with `drawing_conflicts`. Repeat on Revit 2024 and 2026.
3c. `preview_create_pages` / `create_pages` for a panel with more than 21 rows: the missing page appears.
3d. With a plugin of API 2 and a copy of the test project named `…_AITEST.rvt`: `snapshot requireDocument=_AITEST`,
    then `self_test requireDocument=_AITEST` (`summary.fail` 0, `rollBack` `rolledBack`, `persisted.unchanged` true),
    and `draw requireDocument=wrong` is refused. With an API-1 plugin both test tools answer `plugin_unavailable`.
5. `revit_panelschematics_get_data` before and after a `set_panel_data` call, and check Kilpide ülevaade.
