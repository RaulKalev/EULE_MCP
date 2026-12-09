# Revisions

The connector reads a project's revisions and what each sheet shows, creates revisions, draws revision clouds, adds
existing revisions to sheets (Revisions on Sheet), edits revisions and marks them issued.

All the tools are in the `views` group (`--tool-groups views`, or find them with `revit_tools_search`). Every tool
takes `document` for an open project other than the active one.

| Tool | Permission | Purpose |
|---|---|---|
| `revit_list_revisions` | Read-only | Every revision: id, sequence, revision number, date, description, issued to/by, `issued`, visibility, numbering sequence |
| `revit_list_revision_numbering_sequences` | Read-only | The numbering sequences a revision can use |
| `revit_get_sheet_revisions` | Read-only | The revisions a sheet's revision schedule shows, each with `onSheetBy`: `added` (Revisions on Sheet), `cloud` (a cloud on the sheet or its views) or `both` |
| `revit_list_revision_clouds` | Read-only | Clouds by view, sheet or revision: revision, owner view, sheets it shows on, comments, mark, box in mm |
| `revit_create_revision` | Requires approval | A new revision, optionally added to sheets and marked issued |
| `revit_preview_create_revision_clouds` | Read-only | The outlines and the revision `revit_create_revision_clouds` would use, and its problems |
| `revit_create_revision_clouds` | Requires approval | Clouds in a view or on a sheet: rectangles, polygons, or around elements |
| `revit_preview_set_sheet_revisions` | Read-only | Per sheet what `revit_set_sheet_revisions` adds and removes |
| `revit_set_sheet_revisions` | Requires approval | Adds existing revisions to sheets, takes them off, or sets the list |
| `revit_preview_edit_revisions` | Read-only | Per revision the field changes and the issued state before and after |
| `revit_edit_revisions` | Requires approval | Edits fields, marks revisions issued (`issued: true`) or reopens them (`issued: false`) |

Each write is one transaction and one undo. Any problem the preview reports stops the write before it changes anything.

## Naming a revision

Wherever a tool takes a revision it accepts:

- a number: the revision's **element id**, else its **sequence number**;
- text: its **revision number** (`"B"`), else its **description**;
- an object naming one field: `{"id": 1234}`, `{"sequenceNumber": 3}`, `{"revisionNumber": "1"}`, `{"description": "Tender"}`.

Use the object form for a numeric revision number (`"1"` alone is read as id or sequence number). A revision number
two numbering sequences share is refused with the candidates' ids.

## Revision clouds

```json
{ "tool": "revit_create_revision_clouds", "arguments": {
    "viewId": 123456, "revision": "C",
    "clouds": [
      { "minX": 1000, "minY": 2000, "maxX": 6000, "maxY": 5000, "comments": "RFI 12" },
      { "points": [ {"x": 0, "y": 0}, {"x": 3000, "y": 0}, {"x": 3000, "y": 1500} ] },
      { "aroundElementIds": [ 987654, 987655 ], "offsetMm": 5, "mark": "C1" }
    ] } }
```

- `viewId` is a view or a sheet (default the active view). 3D views and schedules cannot hold clouds.
- `revision` defaults to the **last revision that is not issued** (the response says `revisionDefaulted: true`). Revit
  takes no clouds on an issued revision.
- Coordinates are mm, as for `revit_create_rectangle`: model x/y in a plan, sheet x/y on a sheet, the view's right/up
  in a section or elevation.
- A polygon is closed automatically. Outlines are drawn clockwise, which Revit needs for outward scallops; a polygon
  that crosses itself, has no area or has an edge under 1 mm is refused.
- `aroundElementIds` draws one rectangle round the elements' extent in the view, grown by `offsetMm` of **paper**
  (default 5 mm, times the view scale in a model view). On a sheet they may be viewports (their outline on the sheet),
  schedules on the sheet or other sheet elements. An element not visible in the view is a problem.
- `comments` and `mark` fill the cloud's Comments and Mark.

Delete clouds with `revit_delete target=elements`.

## Revisions on Sheet

```json
{ "tool": "revit_set_sheet_revisions", "arguments": { "revisions": ["C"], "sheetNumbers": ["E-01", "E-02"] } }
```

- `mode`: `add` (default), `remove`, or `set` (the sheet's added revisions become exactly the list; `set` with an
  empty list clears them). `allSheets: true` targets every sheet.
- A revision a cloud brings stays on the sheet whatever this list says: the preview notes it. Delete or move the cloud
  to take it off.
- An issued revision is kept frozen, as in the Revit UI, so adding it to or taking it off a sheet is refused: reopen
  it first with `revit_edit_revisions issued=false`. The API itself does not document this restriction (it is the
  connector's choice).

## Editing and issuing

```json
{ "tool": "revit_edit_revisions", "arguments": { "revisions": [
    { "revision": "B", "revisionDate": "2026-12-09", "issuedBy": "MB", "issued": true },
    { "revision": 4, "visibility": "TagVisible" }
] } }
```

- Fields: `description`, `revisionDate`, `issuedTo`, `issuedBy`, `visibility` (`Hidden`, `TagVisible`,
  `CloudAndTagVisible`), `numberingSequenceId` (from `revit_list_revision_numbering_sequences`), `issued`. Fields
  left out stay.
- `issued: true` marks the revision issued after its other fields are set; `issued: false` reopens it.
- An issued revision's fields are locked. To change one, put `issued` in the same entry: `true` reopens it, edits it
  and issues it again; `false` leaves it open. Without `issued` the entry is refused, so an issued revision is never
  reopened by accident.

## What has been tested

The planning (revision references, sheet lists, the issue lock, outlines and offsets) is unit tested in
`RevisionToolsTests` without Revit. The Revit calls (`RevisionCloud.Create`, `ViewSheet.SetAdditionalRevisionIds`,
`Revision.Issued` and the field setters) compile against the Revit 2024 and 2026 APIs but still need a run in Revit,
in both versions, with the steps below.

## Revit test steps

Use a project with a few sheets that have plan views placed, and run each preview before its write.

1. `revit_create_revision` description "MCP test A", `sheetNumbers` of two sheets. Expect an approval prompt, a new
   revision with Revit's next sequence number, and the two sheets' Revisions on Sheet ticked. Undo is one step.
2. `revit_list_revisions`: the new revision has `issued: false`. `revit_get_sheet_revisions` on one of the sheets:
   it is listed with `onSheetBy: "added"`.
3. `revit_create_revision_clouds` in a placed plan view with one rectangle and one `aroundElementIds` entry, no
   `revision`. Expect `revisionDefaulted: true` on the new revision, two clouds with the scallops **outward**, the
   second one enclosing the elements with about 5 mm of paper clearance at the view scale. `revit_list_revision_clouds
   viewId=…` lists both with the sheet the view is on; `revit_get_sheet_revisions` on that sheet shows `onSheetBy:
   "both"` (or `cloud` on a sheet it was not added to).
4. The same on a sheet with `aroundElementIds` = a viewport id: the cloud surrounds the viewport outline.
5. A section view: a rectangle in the view's right/up mm (read a point with `revit_list_revision_clouds` box values or
   `revit_export_view_image`) lands where expected.
6. `revit_set_sheet_revisions` with an older revision and `mode: add` on a third sheet, then `mode: remove`, then
   `mode: set` with `[]`. The cloud-driven revision stays on its sheet after `set []` (note in the preview).
7. `revit_edit_revisions` `[{revision: "MCP test A", issuedBy: "MB", issued: true}]`: the revision is issued with
   Issued By filled. Then `[{revision: "MCP test A", description: "x"}]` is refused (issued). Then with `issued: true`
   added: the description changes and it stays issued. Then `issued: false` reopens it.
8. With the revision issued: `revit_create_revision_clouds revision="MCP test A"` and `revit_set_sheet_revisions`
   adding it are refused by the preview and the write. Check in Revit's Sheet Issues/Revisions and Revisions on Sheet
   dialogs that an issued revision cannot be ticked or unticked there either. The refusal is the connector's choice
   (the API documents no restriction); relax it in `SheetRevisionPlanner` only if that is wanted.
9. `visibility: "TagVisible"` hides the clouds of that revision but keeps their tags; `numberingSequenceId` moves it to
   another sequence and renumbers.
