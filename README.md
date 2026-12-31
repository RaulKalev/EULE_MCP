# EULE MCP — Revit MCP Connector

EULE MCP connects Claude Code, Codex, and Antigravity CLI to a live Autodesk Revit model through the [Model Context Protocol](https://modelcontextprotocol.io). It provides local model queries, discipline workflows, controlled writes, QA, reporting, and file operations without requiring users to write Revit API scripts.

The current bridge exposes **526 MCP tools**. The compact `core` profile is advertised by default, and `revit_tools_search` finds the rest by intent.

## Documentation

The [EULE MCP Wiki](https://github.com/RaulKalev/EULE_MCP/wiki) is the main documentation site.

| Topic | Wiki page |
|---|---|
| First installation | [Getting Started](https://github.com/RaulKalev/EULE_MCP/wiki/Getting-Started) |
| Permanent and team deployment | [Installation and Deployment](https://github.com/RaulKalev/EULE_MCP/wiki/Installation-and-Deployment) |
| Complete tool catalog | [Tools and Workflows](https://github.com/RaulKalev/EULE_MCP/wiki/Tools-and-Workflows) |
| Practical prompts and JSON | [Examples and Recipes](https://github.com/RaulKalev/EULE_MCP/wiki/Examples-and-Recipes) |
| Approval and transaction safety | [Safety and Approvals](https://github.com/RaulKalev/EULE_MCP/wiki/Safety-and-Approvals) |
| Architecture | [Architecture](https://github.com/RaulKalev/EULE_MCP/wiki/Architecture) |
| Development and testing | [Development and Testing](https://github.com/RaulKalev/EULE_MCP/wiki/Development-and-Testing) |
| Common problems | [Troubleshooting](https://github.com/RaulKalev/EULE_MCP/wiki/Troubleshooting) |

## Capabilities

| Area | Tools | Examples |
|---|---:|---|
| [General queries](https://github.com/RaulKalev/EULE_MCP/wiki/Tool-Reference-General-Queries) | 27 | Model discovery, parameters, extensible storage, grouping, selection, presets, QA, Excel exports |
| [Element placement and annotation](https://github.com/RaulKalev/EULE_MCP/wiki/Tool-Reference-Tagging-Annotation) | 25 | Placement from DWG locations and from loose DWG line work, alignment against walls/ceilings/floors, lining up and distributing within a view, SmartTags-compatible tagging, selected-example templates, retagging, dimensions |
| [Electrical](https://github.com/RaulKalev/EULE_MCP/wiki/Tool-Reference-Electrical) | 47 | Circuits, panels, patch panels, cable types, dashboards, voltage drop, fire alarm |
| [Views and sheets](https://github.com/RaulKalev/EULE_MCP/wiki/Tool-Reference-Documentation) | 29 | Placement, duplication, CAD import/layer graphics, naming, revisions, controlled deletion |
| [Coordination](https://github.com/RaulKalev/EULE_MCP/wiki/Tool-Reference-Coordination) | 15 | Hard and clearance clashes, presets, reporting, review navigation |
| [Skills and QA](https://github.com/RaulKalev/EULE_MCP/wiki/Tool-Reference-Skills-QA) | 16 | Company skills, project overrides, skill authoring, parameter rule sets |
| [Reports and delivery](https://github.com/RaulKalev/EULE_MCP/wiki/Tool-Reference-Reports-Delivery) | 6 | Shared issue reports, exports, folder/register/Revit-sheet checks |
| [Standards](https://github.com/RaulKalev/EULE_MCP/wiki/Tool-Reference-Standards) | 5 | Offline indexing, search, and contextual retrieval |
| [Files, Excel, and configuration](https://github.com/RaulKalev/EULE_MCP/wiki/Tool-Reference-Files-Excel-Configuration) | 16 | Policy-scoped files, standalone workbooks, scoped JSON state |
| [Family types, creation, and IFC](https://github.com/RaulKalev/EULE_MCP/wiki/Tool-Reference-Family-IFC) | 10 | Family type duplication and editing, DWG-to-Detail-Item families, IFC Space-to-Room |
| [Families and parameters](docs/families-and-parameters.md) | 11 | List, load (overwrite policy, one undo step), reload and purge unused families; list project and shared parameters, create them from the shared parameter file and bind categories |
| [Line styles](docs/line-styles.md) | 3 | List, create, edit and rename line styles (name, weight, colour, pattern) in a project or an open family |
| [Object styles and style usage](docs/object-styles.md) | 6 | Object styles and subcategories of any category; where line styles and filled region types are used; deleting them, with a replacement for their users |
| [Line and fill patterns](docs/patterns.md) | 6 | List, create and replace line patterns (dash, space, dot) and fill patterns (simple, crosshatch or custom grids) |
| [Text and dimension types](docs/annotation-types.md) | 5 | List, create by duplicating, edit and rename text types and dimension types |
| [View templates](docs/view-templates.md) | 5 | Inspect a template, create one from a view or by duplicating, edit what it controls and sets |
| [Legends and keynotes](docs/legends-and-keynotes.md) | 6 | Fill a legend with one symbol and label per family type; read and reload the keynote table |
| [Revisions](docs/revisions.md) | 11 | List revisions, clouds and what each sheet shows (added or from a cloud); create revisions, draw revision clouds (rectangles, polygons, around elements or viewports), add revisions to sheets or take them off, edit revisions and mark them issued |
| [Label families](docs/label-families.md) | 3 | Find Generic Annotation families usable as label families and make variants of a seed |
| [Model families](docs/model-families.md) | 22 | Loadable 3D families in the Family Editor: create from a template and set the category, inspect, reference planes with labelled and locked dimensions, solid and void forms, parameters, types, formulas and associations, materials, MEP connectors, nested components and visibility, forms from CAD profiles, flex tests and checks of placed instances. Not yet run in Revit: see the acceptance runbook |
| [Family contents](docs/family-contents.md) | 1 | Read what is inside a family, optionally as a spec the create tool accepts |
| [Family creation](docs/family-creation.md) | 4 | Detail Item families from a spec: lines, rectangles, arcs and circles in mm, line styles copied from the project's (same name, weight, colour, pattern) or defined in the spec, filled regions with types copied from the project or defined in the spec, family parameters and existing shared parameters (never created), visibility parameters, text and parameter labels through nested Generic Annotation families, several types per family, editing an existing family (add, remove, save or reload), purge before saving, a save path the user chooses, optional load into the project |
| [Worker document](docs/worker-document.md) | 9 | Open your own local copy of a central in the background, worksets, ownership, checkout and relinquish, reload latest, close; `document=` on the core and query reads |
| [Linking DWG files](docs/link-dwg.md) | 2 | Link DWG files into views: current view only in plans, sections and drafting views, scale auto-detected with a check of the linked size, origin/center/shared placement, already-linked files skipped, one undo step |
| [Jobs: unattended work](docs/jobs.md) | 6 | Submit a whole job of tool calls with result binding; one approval, the connector runs it step by step between your own work, stops on failures or new Revit errors, survives a restart and publishes a report page |
| [Plans: one approval per job](docs/plans.md) | 4 | Submit a plan (tools, element ids, categories, limits), approve once, then write calls inside it run without prompts; status, close, per-session plan id |
| [Checkpoints and change review](docs/checkpoints.md) | 6 | Revit model warnings, checkpoints before a batch of writes, what changed since (by tool or user, before/now values, moves, new warnings), compensating rollback with manual approval |
| [MEP routing: cable trays and conduits](docs/mep-routing.md) | 5 | Tray and conduit runs along a polyline with elbows at bends and joins to existing open ends, connecting two runs, lengths per type/size/level/workset and open-end lists |
| [Transforms and groups](docs/transforms-and-groups.md) | 11 | Mirror across a line drawn in a view, linear and radial arrays as copies or Revit arrays, list/create/ungroup/place groups; move, rotate and copy act on whole groups |
| [View creation](docs/view-creation.md) | 5 | Floor, ceiling, structural and area plans per level from one spec (template, scope box, view range, sheet placement, company names), sections from two plan points, callouts, 3D views with a section box around elements or a room, drafting views, legends by duplication; crop region / section box of existing views |
| [Viewports and per-view visibility](docs/viewports.md) | 7 | Copy a crop region between views; move viewports, change their type and line the same plan up across sheets (also when placing views); show or hide categories in views whose template does not control them |
| [View filters](docs/view-filters.md) | 13 | Create rule filters with any nesting of AND and OR, and selection filters; edit and delete them; add them to views and view templates with optional graphics and order (a template that controls filters takes the change, and the preview lists the views it affects); copy them between views, templates and open projects, reporting what the target does not have |
| [Copy between documents](docs/copy-between-documents.md) | 2 | Copy drafting views, legends, schedules, element types and elements from another open project or the company template, with a fixed, reported rule for same-name views and types |
| [Filled regions](docs/filled-regions.md) | 8 | Draw filled regions from coordinates with holes, rectangles, host or linked room boundaries, detail lines or rules (a region per room or element, type from a parameter value), read them, change type and parameters, reshape, and create and edit types |
| [Schedules](docs/schedules.md) | 8 | Read schedule definitions and displayed rows, list schedulable fields, create and edit schedules from a spec (preview first), place them on sheets next to a viewport, export CSV/TXT/XLSX |
| [Model graph (routing layer)](docs/model-graph.md) | 4 | Per-model SQLite graph of element ids and relationships: build, freshness status, structured queries (neighbors/find/path/subtree), summary |
| [Elements of a view](docs/view-element-reads.md) | 3 | `view` on the count, info and find reads: what a view or sheet shows, per viewport, model or annotation, with location, bounding box, host, owner view and tags |
| [Annotation lines and sheet checks](docs/annotation-and-sheets.md) | 4 | Change line endpoints in place, draw a rectangle in one call, find overlapping text in a view or sheet, read title block values and check them against the real sheet size; also pixel-to-model mapping of exported images, plain formatting on text edits and block sizes from a DWG |
| [Geometry queries](docs/geometry-queries.md) | 6 | Element geometry in mm, elements in a box or within a radius, nearest wall/ceiling/floor/roof, line of sight, clearance around a device — host and links |
| [BCF clashes and clash fixes](docs/bcf-clashes.md) | 4 | Read BCF files, match topics to host and linked elements by IFC GlobalId, re-check each clash, propose clearing moves and apply them with verification |
| [LightCalcs: lighting calculations](docs/lightcalcs.md) | 12 | Whether the LightCalcs plugin is loaded and its areas, the rooms of a level with their luminaire counts, luminaire types in rooms with their IES/LDT files; giving a type the user's light file; trying layouts of a luminaire type in a room without placing them; running a calculation with the user's settings and its results per room and zone; escape routes and open areas for emergency lighting; the PDF report; drawing results in a plan view and removing them |
| [Export: PDF, DWG, DXF, IFC](docs/export.md) | 4 | Sheets to PDF/DWG/DXF as the EliteSheets plugin makes them (merged drawings `…-7-05_…--1/--2` as one combined PDF and one DXF/DWG in the template), the model to IFC, company file names, overwrite or timestamp policy, export followed by the delivery and register check |
| [Model state and health audit](docs/model-state.md) | 6 | Phases, design options and worksets in queries and filters, set element and view phases, model health audit published as a page |

## Supported environment

| Target | Runtime | Feature surface |
|---|---|---|
| Revit 2026 | .NET 8 | Full connector |
| Revit 2024 | .NET Framework 4.8 | Same UI and tools except IFC Space-to-Room |

Supported clients:

- Claude Code
- Codex CLI
- Antigravity CLI

All clients launch the same local `RevitMCP.Bridge.exe` over STDIO. The bridge routes requests to a per-process named pipe hosted by the selected Revit add-in.

## Quick start

```powershell
dotnet build RevitMCP.slnx -c Release
```

Then:

1. Load the matching add-in DLL through ricaun AppLoader or install its `.addin` manifest.
2. Register the bridge with one supported client using the scripts in `RevitMCP.Config\Install`.
3. Open a Revit model and select **RK Tools → MCP Connector**.
4. Verify the connector is running.
5. Call `revit_get_connection_status`.

See [Getting Started](https://github.com/RaulKalev/EULE_MCP/wiki/Getting-Started) for exact paths and [Installation and Deployment](https://github.com/RaulKalev/EULE_MCP/wiki/Installation-and-Deployment) for team packaging.

## Connector window

**RK Tools → MCP Connector** opens a compact window on the RK Tools design system (dark and light, follows Revit's
theme until you pick one, honours Windows high contrast, transparency and animation settings).

- **Status**: whether the connector runs (Start / Stop), the model, and the **Direct Edit** switch (available to every
  user, with a confirmation; the card turns red while it is on).
- **Pending**: changes waiting for approval (Approve / Reject, Reject all), active plans (Show changes / Revoke) and
  recent decisions. The window switches here when a new request arrives; the switcher shows the count.
- **Jobs**: unattended jobs with progress and the actions that apply (Pause, Resume, Cancel, Open report).
- **Emergency stop** (pinned at the bottom) rejects everything pending and disconnects all agents.
- **Technical details** (checkbox on the Status page, Ctrl+Shift+D, remembered) adds the view, selection,
  worksharing, pipe name, agent routing (*Use this Revit*), Project Village, plan limits, tool names, and the
  **Activity** page with the usage report and log folder.

Ctrl+1…4 switch pages. Window bounds, appearance and the detail level are kept in `%LOCALAPPDATA%\RevitMCP\window-state.json`.

## Safety model

- Revit API work is dispatched through `ExternalEvent`.
- Model mutations execute inside a Revit `Transaction`.
- Eligible writes enter the modeless approval queue before execution.
- Pending requests are bound to the captured document, change stamp, and selection context.
- Destructive operations remain explicitly approval-gated.
- A [plan](docs/plans.md) replaces per-call approvals with one approval for an envelope of tools, elements and limits; calls inside it run in a transaction group that is rolled back when Revit's changes leave the envelope, and plans never cover deletes.
- `revit_select_instance` pins only the session that calls it, so agents in different Revit windows on one account cannot redirect each other; the plugin's *Make This Project Active* is the default for sessions that have not chosen ([details](docs/worker-document.md)).
- A delete waits for you: its approval lasts 24 hours and survives other model changes, because its targets are read again when it runs ([details](docs/execution-safety.md)).
- A [job](docs/jobs.md) runs its steps through the same dispatcher as any client, one step per dispatch, under its plan; steps outside it wait in the Pending tab, and Emergency stop (formerly Panic Stop) cancels every job.
- Background file, Excel, report, standards, and configuration work uses a separate serialized lane.

Read [Safety and Approvals](https://github.com/RaulKalev/EULE_MCP/wiki/Safety-and-Approvals) before enabling Direct Edit or adding write tools.

## Development

```powershell
dotnet restore RevitMCP.slnx --locked-mode
dotnet build RevitMCP.slnx -c Release --no-restore
dotnet test RevitMCP.Tests\RevitMCP.Tests.csproj -c Release --no-build
```

Important repository references:

- [`INSTALL.md`](INSTALL.md) — installer and manifest details
- [`TESTING.md`](TESTING.md) — Revit smoke-test matrix
- [`docs/alignment.md`](docs/alignment.md) — moving elements against walls, ceilings, and floors, including linked IFC
- [`docs/cad-management.md`](docs/cad-management.md) — CAD import layer visibility and graphic overrides
- [`docs/link-dwg.md`](docs/link-dwg.md) — linking DWG files into views: current view only, auto-detected scale, placement and the size check
- [`docs/compatibility.md`](docs/compatibility.md) — supported framework and API boundaries
- [`docs/execution-safety.md`](docs/execution-safety.md) — execution guarantees
- [`docs/extensible-storage.md`](docs/extensible-storage.md) — reading add-in data stored on elements
- [`docs/family-types.md`](docs/family-types.md) — duplicating, renaming, and re-parameterising family types
- [`docs/filled-regions.md`](docs/filled-regions.md) — filled regions: coordinates in any view, room and linked room boundaries, rules with a type map, reshaping by replacement, and type management
- [`docs/geometry-queries.md`](docs/geometry-queries.md) — element geometry, elements in a box or radius, nearest surface, line of sight and clearance, in host mm
- [`docs/families-and-parameters.md`](docs/families-and-parameters.md) — listing, loading, reloading and purging families; creating and binding project and shared parameters
- [`docs/line-styles.md`](docs/line-styles.md), [`docs/object-styles.md`](docs/object-styles.md), [`docs/patterns.md`](docs/patterns.md), [`docs/annotation-types.md`](docs/annotation-types.md) — line styles, object styles and style usage, line and fill patterns, text and dimension types
- [`docs/view-templates.md`](docs/view-templates.md), [`docs/legends-and-keynotes.md`](docs/legends-and-keynotes.md) — view templates; legends and the keynote table
- [`docs/revisions.md`](docs/revisions.md) — revisions, revision clouds, Revisions on Sheet, editing and issuing
- [`docs/label-families.md`](docs/label-families.md), [`docs/family-contents.md`](docs/family-contents.md) — label families for parameter labels; reading a family back
- [`docs/model-families.md`](docs/model-families.md) — authoring loadable 3D families (the `target` argument, previews by rollback, one doc per feature); [`docs/model-family-acceptance.md`](docs/model-family-acceptance.md) is the Revit 2024/2026 acceptance runbook for #168
- [`docs/family-creation.md`](docs/family-creation.md) — creating Detail Item families: geometry, line styles matched to the project, parameters, text labels, purge, save path and load
- [`docs/export.md`](docs/export.md) — exporting sheets to PDF/DWG/DXF with the EliteSheets merge rule and settings, the model to IFC, and checking the delivery folder afterwards
- [`docs/mcp-performance.md`](docs/mcp-performance.md) — lower-latency queries and reduced-credit tool profiles
- [`docs/project-village.md`](docs/project-village.md) — opt-in "Project Village" activity visualizer with a flyer board of query results and Show in Revit (no AI calls, no model changes)
- [`docs/model-graph.md`](docs/model-graph.md) — per-model routing graph: find element ids cheaply before querying the live model
- [`docs/mep-routing.md`](docs/mep-routing.md) — cable tray and conduit runs from polylines, elbows at bends, joining open ends, length summaries and open-end lists
- [`docs/bcf-clashes.md`](docs/bcf-clashes.md) — BCF files: read, match to the model, re-check clashes, propose and apply verified clash fixes
- [`docs/model-state.md`](docs/model-state.md) — phases, design options and worksets in queries, phase writes, and the model health audit
- [`docs/move-elements.md`](docs/move-elements.md) — moving existing elements onto exact coordinates or by a displacement, including Detail Items and other view-specific elements
- [`docs/copy-elements.md`](docs/copy-elements.md) — copying any element Revit can copy, within a view, across views or in the model
- [`docs/transforms-and-groups.md`](docs/transforms-and-groups.md) — mirroring across a plane, linear and radial arrays, and creating, ungrouping, placing and moving whole groups
- [`docs/place-on-face.md`](docs/place-on-face.md) — placing face-based families on wall, ceiling and floor faces found from points, in the host model or in links
- [`docs/place-from-cad.md`](docs/place-from-cad.md) — placing families at locations marked in an imported DWG, and reconstructing fixtures from loose DWG line work
- [`docs/schedules.md`](docs/schedules.md) — reading schedule definitions and rows, creating and editing schedules from a spec, placing them on sheets, exporting CSV/TXT/XLSX
- [`docs/skills.md`](docs/skills.md) — company skills, project overrides, and the skill runner
- [`docs/shared-memory.md`](docs/shared-memory.md) — shared company memory: notes every colleague's agent recalls, kept in sync without rebuilds, learned from users' workflows, reviewed on a page and consolidated weekly
- [`docs/standards-lookup.md`](docs/standards-lookup.md) — offline standards indexing and retrieval
- [`docs/annotation-and-sheets.md`](docs/annotation-and-sheets.md) — pixel-to-model mapping of exported images, editing lines in place, rectangles, text formatting on edit, annotation overlap check, title block values, block sizes from a DWG
- [`docs/tool-consolidation.md`](docs/tool-consolidation.md) — discriminator-based tools and the old → new name mapping
- [`docs/usage-reporting.md`](docs/usage-reporting.md) — per-user usage collection (opt-in, after telling staff), monthly HTML/Excel reports, credit cost join and estimated time saved
- [`docs/view-alignment.md`](docs/view-alignment.md) — lining up and distributing tags, text, and elements within a view
- [`docs/tag-linked-elements.md`](docs/tag-linked-elements.md) — tagging elements of linked Revit/IFC models with `revit_place_tags`
- [`docs/tag-hosts.md`](docs/tag-hosts.md) — one tag on several elements (Revit's Add/Remove Host), and attached or free tag leaders, with `revit_set_tag_hosts`
- [`docs/view-element-reads.md`](docs/view-element-reads.md) — the `view` argument on element reads: what a view or sheet shows, what is left out and why, and what is still to be confirmed in Revit
- [`docs/viewports.md`](docs/viewports.md) — crop region copy, moving, retyping and lining up viewports across sheets, per-view category visibility
- [`docs/view-creation.md`](docs/view-creation.md) — creating plans per level, sections, callouts, 3D views, drafting views and legends from specs, and setting view extents
- [`docs/view-filters.md`](docs/view-filters.md) — view filters: rules and selection filters, applying them to views and templates, copying between projects
- [`docs/copy-between-documents.md`](docs/copy-between-documents.md) — copying drafting views, legends, schedules, types and elements from another open project or template, and how same-name views and types are handled
- [`docs/integration/revit-test-plan-147.md`](docs/integration/revit-test-plan-147.md) — Revit test plan for #147 (Detail Item family creation, parameters and labels)
- [`docs/integration/ai-test-runbook-134-143.md`](docs/integration/ai-test-runbook-134-143.md) — step-by-step runbook for an AI agent to test #134–#143 in Revit, with expected results
- [`docs/integration/revit-test-plan-102-109.md`](docs/integration/revit-test-plan-102-109.md) — Revit test plan for issues #102–#109, with per-issue integration notes and deviations
- [`docs/integration/ai-test-runbook-102-109.md`](docs/integration/ai-test-runbook-102-109.md) — step-by-step runbook for an AI agent to test #102–#109 in Revit on another machine, with expected results and a results template

## License

MIT
