# EULE MCP — guidance for AI agents

## Model graph: find ids first, then read live values

The connector ships a per-model routing graph (`revit_graph_*` tools, see
[`docs/model-graph.md`](docs/model-graph.md)). Use it to locate element ids cheaply before
querying Revit:

0. `revit_graph_route intent="<what you need>"` returns the cheapest call plan (graph steps, then live
   reads by id) together with the graph's freshness — the quickest way in.
1. Call `revit_graph_status` at the start of a session. If `exists` is false or `stale` is true,
   run `revit_graph_build` (a full rebuild takes seconds) or treat every graph result as a hint
   that must be re-verified against the live model.
2. Use `revit_graph_summary` to orient yourself (panels, levels, categories, orphan circuits).
3. Use `revit_graph_query` (`find`, `subtree`, `neighbors`, `path`) to narrow down the element ids
   you need — for example `subtree id=<panelId> rel=fed_by` for everything a panel feeds. Add
   `read=["Mark","Level"]` to get those parameters' live values in the same call (`live.values`).
4. Fetch actual values by id with the live tools (`revit_get_elements_info`,
   `revit_get_element_parameters`, `revit_get_circuit_info`, …).

Rules:

- **Never quote graph values as facts.** Node names, levels, worksets and `extra` hints are routing
  data captured at build time. Every graph response says so in its `note` field.
- **Check `stale`.** When it is `true`, read `stale_reason`, rebuild if appropriate, and re-verify
  any id you act on against the live model before writing.
- The graph never replaces approval-gated write tools; it only tells you where to look.

## Tool surface

The bridge advertises the compact `core` profile by default (graph tools, live reads by id, selection,
connection). Find any other tool with `revit_tools_search`, read its schema with `revit_tools_describe`,
and run it with `revit_tools_call` (or `revit_tools_load` it into the session). `--tool-profile full`
advertises every tool. See `docs/mcp-performance.md`.

## Verify your writes

Before a batch of writes, `revit_checkpoint_create` with the ids or categories you will touch (`autonomy` group, see
[`docs/checkpoints.md`](docs/checkpoints.md)). After it, `revit_checkpoint_diff` lists what changed and who changed it
(`agent:<tool>`, `page`, `user`) with before/now values, and `revit_get_warnings sinceCheckpointId=…` shows what Revit
now complains about. Publish long lists with `revit_publish_page`. `revit_checkpoint_rollback` undoes the agent's changes
(manual approval; it never recreates deleted elements, and skips what the user changed last unless `force=true`).

## Several write steps: submit a plan

For more than a couple of write calls, `revit_plan_submit` once (`autonomy` group, see [`docs/plans.md`](docs/plans.md))
with the tools you will call and the element ids or categories you will touch, instead of one approval per call. After
the user approves it, the bridge attaches the `planId` to this session's writes and calls inside the envelope run without
prompts. A call it does not cover waits for its own approval (the reason is in `warnings`); one whose changes break it is
rolled back with `plan_envelope_violated` — narrow the call or submit a new plan, do not retry it unchanged. Deletes are
never covered. Review with `revit_checkpoint_diff checkpointId=<the plan's checkpoint>`; end with `revit_plan_close`.

## Unattended work: submit a job

When the user need not watch the steps, plan the work with the graph and live reads, then hand it over as one
`revit_job_submit` (see [`docs/jobs.md`](docs/jobs.md)): steps with `bind` paths and `{{var}}` placeholders, an optional
envelope (tools default to the steps' write tools) and stop conditions. One approval starts it; the connector runs the
steps without you. Follow it with `revit_job_status waitSeconds=25` (one call per change, not a loop of quick polls). A
paused or suspended job continues with `revit_job_resume` (approval). The report page it publishes is what the user
reviews — point them to it instead of repeating it.

## Several open projects

`revit_list_open_documents` lists the open project documents and their DWG/IFC/RVT links. The `documents` group
(`revit_reload_links_from`, `revit_remove_links`, `revit_set_link_visibility`, `revit_save_document`,
`revit_sync_with_central`, each with a preview where it changes the model) takes `document` (title or path) and works
on non-active documents; approvals bind to that target document. So does every other tool that lists a `document`
parameter — nearly all model tools (see [`docs/worker-document.md`](docs/worker-document.md)). Only selection, the
model graph, model pages, memory and plans act on the active document by design — switch with `revit_activate_document`
when needed. A UI-bound call (`useSelection`) on a non-active document returns `active_document_required`, and a
view-based one needs `viewId` there.

`revit_select_instance` pins only this session, in memory; other sessions and the plugin's button do not move it (see
[`docs/worker-document.md`](docs/worker-document.md)). With several Revit windows open, check `revit_get_connection_status`
before each batch of writes.

To work beside the user instead of in their document, open your own local: `revit_open_document path=<central>`
(a background `<central>_<user>_mcp.rvt`, never activated), then pass `document=<its title>` on every call, check out
what you edit (`revit_get_ownership`, `revit_checkout_elements`), sync, `revit_relinquish` and `revit_close_document`.

## Copying from another project or the template

`revit_copy_from_document` (after `revit_preview_copy_from_document`, `documents` group, see
[`docs/copy-between-documents.md`](docs/copy-between-documents.md)) copies drafting views, legends, schedules, types and
elements from another open document (`sourceDocument`) into the target. Same-name views arrive as `Name 2`; same-name types
use the target's (`ifTypeExists=useTarget`) unless asked to `rename` (system types only) or `fail`. Read
`typesWithSameName` in the preview before copying.

## Linking IFC and RVT models

`revit_link_models` (after `revit_preview_link_models`, `documents` group, see [`docs/link-operations.md`](docs/link-operations.md))
links IFC files first, RVT second, as durable operations. It returns an operation id at once; a large IFC then converts for
minutes while Revit does not answer. Rules:

- **Never repeat the request and never retry after a timeout.** A repeat for the same file returns the existing operation
  (`already_in_progress`); a lost answer is `outcome_unknown`, not a failure. Settle it with `revit_reconcile_link_operation`
  once Revit answers, or ask the user.
- Follow the id with `revit_link_operation_status` (`waitSeconds` ≤ 25, no faster than every 15-30 s). It, `revit_list_link_operations`
  and `revit_request_link_cancel` read the connector's files in the bridge, so they answer while Revit is blocked. They show
  measured elapsed time and a phase, never a percentage. The link is usable only when `ready` is true (verified, not merely
  a cache file).
- While an operation converts, other Revit calls come back `revit_busy` naming it: wait, do not queue conflicting work or retry.
- Cancel only drops queued work; a running conversion is never interrupted. `revit_reload_links_from` and `ifExists=refresh`
  share the same lock and record.

## Exporting a delivery

`revit_export` (`output` group, see [`docs/export.md`](docs/export.md)) writes PDF/DWG/DXF the way the EliteSheets
plugin does: sheets numbered `…-7-{group}_{title}--{n}` become one combined PDF and one DXF/DWG in the plugin's DXF
template. It also reads the plugin's template, ODA and folder settings. Always `revit_preview_export` first, and prefer
`revit_export_and_check` so the delivery check runs on what was written. Do not hand-merge or rename files the tool
produced.

## BCF clash reports

For a BCF file from a clash tool (see [`docs/bcf-clashes.md`](docs/bcf-clashes.md)): `revit_bcf_read` lists its topics,
`revit_bcf_check` matches them to host and linked elements and re-tests each clash (saving them as clash ids `BCF-0001…`
for the clash review tools), `revit_propose_clash_fixes` finds clearing moves for movable host elements, and
`revit_apply_clash_fixes` (approval) moves and verifies each one, undoing a move that still clashes, breaks joined runs
or creates new clashes. Clashes it marks `manual` need a reroute by hand — say so rather than forcing a move.

## Authoring 3D families

The `familyeditor` group (`revit_*model_family*`, see [`docs/model-families.md`](docs/model-families.md)) creates and
edits loadable 3D families in the Family Editor. Every tool takes one `target`: `{family}` (loaded in the project:
edited as a copy and loaded back), `{path}` (an .rfa: `overwrite` or `savePath`) or `{familyDocument}` (the user's open
Family Editor window: left unsaved unless asked). Rules:

- Start with `revit_get_model_family`; its element ids stay valid across save and reopen, and later calls take them.
- Always run the `revit_preview_…` twin first. It performs the edit and rolls it back, so `ready: false` with
  `revitFailures` is Revit's real answer (an over-constrained dimension, a form it cannot make).
- A refused step rolls the whole call back: fix the item the message names, do not retry it unchanged.
- Build in this order: category and settings, reference planes, parameters and types, dimensions labelled with those
  parameters, forms on the planes, materials, nested components and visibility, connectors; then
  `revit_flex_model_family` before loading.
- A hosted template cannot be made non-hosted: start a free-standing device from `Metric Generic Model.rft`.
- Never save or close the user's open family document yourself; the `target` decides what is saved.

## PanelSchematics plugin data

The `panelschematics` group (`revit_panelschematics_*`, see [`docs/panelschematics.md`](docs/panelschematics.md))
reads and writes what the PanelSchematics plugin stores: panel tables, empty rows, the parameters a row is written
to, and its Extensible Storage stores. Call `revit_panelschematics_guide` first. Every write has a preview, needs
approval and is refused while the plugin's table window is open. Reorder rows with `revit_panelschematics_move_rows`
(groups stay together, Rea Nr 1..n), not one `set_circuit_rows` at a time. The data writes do not draw: pass the rows
a write lists in `needsRedraw` to `revit_panelschematics_draw` (preview first), which runs the plugin's own Kirjuta +
Joonista; it needs the plugin loaded and the document active. On `drawing_conflicts` ask the user which values to
keep; on `plugin_unavailable` ask them to run Kirjuta + Joonista themselves. To test a plugin build, use
`revit_panelschematics_snapshot` and `revit_panelschematics_self_test` (plugin API 2) only on a copy of the test
project, always with `requireDocument`. The storage formats live in
`RevitMCP.Addin/PanelSchematics/PanelSchematicsContract.cs` and must follow the plugin's source.

## LightCalcs plugin (lighting calculations)

The `lightcalcs` group (`revit_lightcalcs_*`, see [`docs/lightcalcs.md`](docs/lightcalcs.md)) reads rooms, luminaire types and
light files, runs calculations and reads their results through the LightCalcs plugin, which must be loaded; the document
must be active. Start with `revit_lightcalcs_status`. Never assume a light file, a maintenance factor or a required value,
and never estimate illuminance or judge it yourself: `revit_lightcalcs_run` lists what is missing, ask the user for all of
it at once. A light file the user named goes in with `revit_lightcalcs_set_light_file`; never search for one. Then
`revit_lightcalcs_job waitSeconds=25` and `revit_lightcalcs_get_results`. To find a layout, calculate it with `revit_lightcalcs_try_layout`,
which places nothing; never place luminaires to try them. Where an escape route runs, its width and which room is an open area come from the user (`revit_lightcalcs_set_zones`). *Finding a layout* in the document says when to stop and how to place the chosen one. The user must close the plugin's
window before a run. `revit_lightcalcs_report` writes the plugin's PDF report; `revit_lightcalcs_draw` (preview first) draws results in a plan view or
removes them.

## Annotation lines and checks

Resize detail and model lines in place with `revit_set_line_geometry` instead of delete and redraw (ids, tags and
dimensions stay), and draw with `revit_create_rectangle`. To place something by eye, use `imageTransform` from
`revit_export_view_image` rather than calibrating from a known element. Check sheets with
`revit_check_annotation_overlaps` and `revit_get_titleblock_values`. See
[`docs/annotation-and-sheets.md`](docs/annotation-and-sheets.md).

## Shared memory

`revit_memory_recall` and `revit_memory_remember` (see [`docs/shared-memory.md`](docs/shared-memory.md)) hold the
project's durable decisions and corrections next to the model (`.rktools\memory`) and the user's personal notes. Recall
before a write; remember at task end one user correction, decision with its reason, or exception — never a session
summary or anything readable from the model. Entries are hints like graph data: verify live. A project note needs
approval in Revit; a personal one does not; `scope=company` only writes a proposal for an administrator. Pass `basedOn`
with the ids of entries you relied on. `revit_graph_route` carries matching entries in a `memory` block when
`memory.hints` is on (the default), and the workflow observer learns project defaults, recipes and corrections from tool calls by itself.
When the user wants to review memory, publish `revit_memory_page`; `revit_memory_forget` retires wrong entries (approval).
The weekly consolidation pass is the `memory-consolidate` prompt / `revit_memory_consolidate` (no Revit needed): it writes
proposals only, never entries.

## Usage reporting

`revit_usage_report` (`office` group, see [`docs/usage-reporting.md`](docs/usage-reporting.md)) builds the monthly report
from the shared usage folder: deterministic, no credits. Present its figures as aggregates, and time saved always as an
estimate from the company baseline table — never as measured time. The shared copy is off until `usage.sharedFolder` is
set, which needs staff to be told first (INSTALL.md).

## Model pages

When the user gets a list or report of model elements to go through, publish it with `revit_publish_page`
(`pages` group, see [`docs/model-pages.md`](docs/model-pages.md)) instead of only printing it. Mark rows with
`data-revit-id` and value cells with `data-revit-param`; the served page then selects elements in Revit, shows live
values and lets the user edit them without the agent (a write needs approval in Revit, like an agent's). Write plain
semantic HTML and one plain table per element list: a default EULE-style theme with a black dark mode is applied, and
such a table gets search, filters, sorting and grouping by itself. The HTML must be self-contained (no CDN).

## Development notes

- Build: `dotnet build RevitMCP.slnx -c Release`; tests: `dotnet test RevitMCP.Tests/RevitMCP.Tests.csproj`.
- Token/round-trip benchmark: `RevitMCP.Benchmark` (see `docs/benchmarks/README.md`). Run it before and after
  changes to the tool surface or graph routing and commit the report.
- New Addin tools implement `IRevitMcpTool`, are registered in `App.OnStartup`, and get a matching
  `[McpServerTool]` method in `RevitMCP.Bridge/RevitMcpTools.cs`. Pure logic goes in a domain folder
  and is linked into `RevitMCP.Tests.csproj` so it can be unit-tested without Revit.
