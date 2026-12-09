# Copy between open documents

`revit_copy_from_document` brings drafting views, legends, schedules, element types and elements from another open project
or template into the target document: the usual setup work of pulling standard details, legends and text, dimension and
filled region types from the company template into a new project. `revit_copy_elements` stays the tool for copies inside one
project, and view filters keep their own cross-project tool (`revit_copy_view_filters`, see [view-filters.md](view-filters.md)).

| Tool | Permission | What it does |
|---|---|---|
| `revit_preview_copy_from_document` | Read-only | What the copy would do, per item, with a trial in the target that is rolled back |
| `revit_copy_from_document` | Requires approval | Copies with Revit's own copy; the source is never changed |

Both are in the `documents` group (`revit_tools_search query="copy from template"`).

## Arguments

| Argument | Meaning |
|---|---|
| `sourceDocument` | Required. The open project or template to copy from: title or path (`revit_list_open_documents`). A template file must be open in the same Revit session (opening an `.rte` with `revit_open_document` has not been tried yet). |
| `document` | The target. Empty = the active document. The approval binds to it. |
| `views` | Drafting views, legends or schedules in the source: names or ids. Each is copied whole, with its contents. |
| `types` | Element types in the source: ids, `"Family: Type"` or type names. Text, dimension, filled region, detail item, wall, tag types and the like. |
| `elementIds` | Elements in the source. Model elements land at the same internal coordinates. View-specific ones (detail items, detail lines, text, filled regions) are grouped by their view and copied into `targetView`. |
| `targetView` | The view in the target for view-specific `elementIds`: name or id. It must be of the same kind as the source view (drafting to drafting, plan to plan, section to elevation). |
| `ifViewExists` | A view of the same view type and name in the target: `rename` (default), `skip` or `fail`. |
| `ifTypeExists` | A type of the same name in the target: `useTarget` (default), `rename` or `fail`. See below. |
| `atomic` | `true`: any invalid or refused item undoes everything. Default `false`: what succeeds is kept. |
| `dryRun` | Preview only. Default `true`: the copy is tried in the target and rolled back. |

To find what to copy, read the source with the ordinary tools and `document=<the source>`: `revit_list_legends`,
`revit_list_views`, `revit_list_family_types`, `revit_list_text_types`, `revit_list_filled_region_types`.

## What can be copied

- **Drafting views, legends and schedules** copy whole, with what they show. Revit copies the view element between documents;
  when the view arrives empty, the tool copies its own elements across view to view and reports `contentsCopiedViewToView`.
  `sourceContents` and `arrivedContents` count the view's own elements before and after, and a note names any shortfall.
- **Plans, sections, elevations and 3D views do not.** They show a model the target does not share. Copy their detail elements
  with `elementIds` and `targetView` instead. View templates are refused too: view filters have their own tool, and templates
  go across with Revit's Transfer Project Standards. Title block revision schedules belong to their title block family.
- **Types** copy by themselves (a loadable family's type brings its family). View types are refused: copy a view that uses one.
- **Elements**: every element Revit can copy. Views and types passed in `elementIds` are pointed to `views` and `types`.

## Same names: the rule

This is the usual failure point, so the rule is fixed and reported.

**Views.** A view clashes only with a view of the same view type and the same name (case ignored). With `ifViewExists=rename`
(default) the target's view stays as it is and the copy arrives as `Name 2` (then `Name 3`…, the way Revit numbers copies).
The target's own view is parked under a temporary name for the moment the copy arrives and gets its name back in the same
transaction, so Revit never has to pick a name itself. Because of that, `rename` edits the target's own view or type for a moment:
in a workshared target it must be editable by you (the preview refuses it with `target_not_editable` when another user owns
it), and under an approved plan that element counts as modified, so put it in the plan's envelope. `skip` leaves the target's view alone and copies nothing; `fail`
refuses the item.

**Types named in `types`.** A type clashes with a target type of the same API class, category and name (case ignored), and
for a loadable family's type also the same family name.

- `useTarget` (default): the target's type is kept and used, and nothing is copied. The item is reported as skipped with
  `type_name_exists` and the target's id in `existingId`. This is what Revit's own paste does. The two definitions may differ:
  the tool does not compare them.
- `rename`: for system types (text, dimension, filled region, wall types and so on) the source's definition arrives under a
  free name such as `2.5mm Arial 2`, and the target's own type is untouched. For a loadable family's type this is refused
  with `type_rename_not_supported`: Revit merges a family by its name, so a renamed copy cannot be made. Rename the family in
  one of the projects first, or use `useTarget`.
- `fail`: the item is refused.

**Types brought along.** A view, a legend or an element brings the types it uses. Revit asks what to do when one of their
names exists in the target; the tool always answers the same way: the target's type is used (`useTarget` and `rename`), or the
copy is stopped (`fail`, code `duplicate_types_aborted`). Every type Revit asked about is listed by name in
`typesWithSameName` on the item, in the preview as well, so the clash shows before anything is written.

## Result

Per item (`items`): `operation` (`view`, `type`, `modelElements`, `viewElements`), `action` (`copy`, `copyRenamed`,
`useTarget`, `skip`, `fail`), `status` (`willCopy`, `copied`, `skipped`, `invalid`, `failed`, `rolledBack`), `code` and
`reason` when it did not copy, `targetName` (the name it arrives under), `existingId` (the target's element of that name),
`typesWithSameName`, `notes`, and after a real run `newIds` (every element Revit created, including dependents). The top
level repeats `sourceDocument`, `targetDocument`, both modes and `typeNameRule`, the rule in one sentence.

One transaction in the target, one Undo. The source document is only read.

## Codes

| Code | Meaning |
|---|---|
| `invalid_spec` | The arguments are wrong (message says which) |
| `source_document_not_found` | `sourceDocument` is not an open project or template |
| `same_document` | Source and target are the same: use `revit_copy_elements` or `revit_duplicate` |
| `view_not_found`, `view_ambiguous` | A view reference matched none or several (pass the id) |
| `view_type_not_copyable` | A plan, section, 3D view, template or revision schedule |
| `view_name_exists` | `ifViewExists=skip` or `fail` met a same-name view |
| `type_not_found`, `type_ambiguous` | A type reference matched none or several (candidates listed) |
| `type_name_exists` | A named type exists in the target (`useTarget`: skipped; `fail`: refused) |
| `type_rename_not_supported` | `rename` asked for a loadable family's type |
| `element_not_found`, `element_not_copyable` | An element id is missing, or is a view or a type |
| `target_view_required`, `target_view_not_found`, `views_incompatible` | View-specific elements need a matching `targetView` |
| `duplicate_types_aborted` | `ifTypeExists=fail` stopped a copy that would bring along a same-name type |
| `target_not_editable` | `rename` would park a target view or type that another user owns or that is out of date with central |
| `revit_refused` | Revit refused the copy; the reason is Revit's |

## Testing in Revit

Built and unit-tested without Revit (argument parsing, name clashes, rename numbering, the tool surface). These steps need a
Revit 2026 session (and one pass in 2024) with a project and the company template open:

1. `revit_preview_copy_from_document sourceDocument=<template> views=[<a drafting view>, <a legend>]`: both `willCopy`,
   `sourceContents` above zero, `trialRun` true. `revit_copy_from_document` with the same arguments: the views arrive with
   their contents (`arrivedContents` equals `sourceContents`), one Undo removes them. Note whether `contentsCopiedViewToView`
   was needed, for drafting views and for legends.
2. Run it again: both are `copyRenamed`, arrive as `Name 2`, and the first copies keep their names.
3. A schedule from the template whose fields use a shared parameter the project lacks: see what Revit brings along.
4. `types=["<a text type both have>"]`: `useTarget`, skipped, `existingId` set. With `ifTypeExists=rename`: the source's arrives
   as `Name 2`, the target's type keeps its name and its text notes are unchanged.
5. `types=["<family>: <type both have>"] ifTypeExists=rename`: refused with `type_rename_not_supported`.
6. A legend whose components use a type the project has under the same name: the preview lists it in `typesWithSameName`;
   with `ifTypeExists=fail` the copy stops with `duplicate_types_aborted` and nothing is written.
7. `elementIds=[<detail items in a template drafting view>] targetView=<a project drafting view>`: they arrive at the same
   view coordinates. Without `targetView`: `target_view_required`. Into a floor plan: `views_incompatible`.
8. `sourceDocument` equal to the target: `same_document`. A floor plan in `views`: `view_type_not_copyable`.
