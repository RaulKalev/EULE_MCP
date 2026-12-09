# Viewports, crop regions and per-view category visibility

Tools in the `views` group for putting views on sheets the way the team's sheet sets need them: the same floor plan
in the same place on the ATS, Side, Valve and VVS sheets.

| Tool | Approval | What it does |
|---|---|---|
| `revit_preview_set_view_crop_regions` / `revit_set_view_crop_regions` | preview / yes | Copy one view's crop region to other views |
| `revit_list_viewport_types` | no | Viewport types with id, name and how many viewports use each |
| `revit_preview_set_viewports` / `revit_set_viewports` | preview / yes | Move viewports, change their type, line them up with a viewport on another sheet |
| `revit_place_views_on_sheets` (+ preview) | yes | Now also takes `xMm`/`yMm`, `viewportType`, `alignTo`/`alignBy` |
| `revit_preview_set_view_category_visibility` / `revit_set_view_category_visibility` | preview / yes | Show or hide categories in views (V/G) |

`revit_get_sheet_viewports` lists the viewports on a sheet with their ids and box centres (`sheetPositionUMm`/`VMm`).

## Sheet coordinates

Positions are **paper mm on the sheet**, measured to the centre of the viewport's box (the label is not part of the
box, as in `Viewport.SetBoxCenter`). Values beyond 10 000 mm are refused as a unit mistake.

## Crop regions

`revit_set_view_crop_regions referenceViewId=<plan> targetViewIds=[…]` copies the reference crop to the targets in one
transaction. A single, non-split custom crop shape is copied exactly; a split or multi-loop crop falls back to the
rectangular crop box. The target crop is switched on and its visibility copied. Supported: floor, ceiling, engineering
and area plans, sections, elevations, details and 3D views; others are skipped with a warning.

These two tools existed in the add-in before but had no bridge method, so agents could not call them.

## Lining up the same plan across sheets

`alignTo` names a reference viewport (or a view that is placed on exactly one sheet). With `alignBy=model` (default)
the connector takes a model point shown in the reference (its crop centre, or its origin when the crop is off),
projects it onto both sheets with `View.GetModelToProjectionTransforms` and `Viewport.GetProjectionToSheetTransform`,
and moves the target so that point sits at the same sheet position. When both views have the same scale, view
direction and viewport rotation, the whole plan lines up, whatever the crops and annotation extents are. Otherwise only
that one point lines up and the result carries a warning.

`alignBy=boxCenter` matches the box centres instead; use it for legends, drafting views and other views with no model
transform, or when the views share the same crop region.

A typical flow for one floor on four discipline sheets:

1. `revit_set_view_crop_regions referenceViewId=<ATS plan> targetViewIds=[<Side>, <Valve>, <VVS>]` (optional, so the
   boxes are the same size too).
2. `revit_preview_set_viewports viewports=[<Side vp>, <Valve vp>, <VVS vp>] alignTo=<ATS vp>`, check `centerFrom` /
   `centerTo` and the warnings.
3. `revit_set_viewports` with the same arguments.

When placing new views, `revit_place_views_on_sheets … alignTo=<ATS viewport>` does step 2 and 3 at once: each new
viewport is created, given `viewportType`, and moved onto the reference.

## `revit_set_viewports`

```json
{
  "viewports": [
    { "viewport": 812345, "alignTo": 812001 },
    { "viewport": 812346, "xMm": 420, "yMm": 297, "type": "Pealkirjaga" },
    { "viewport": 812347, "dxMm": -15 }
  ]
}
```

Per item: `viewport` (viewport id or placed view id), `xMm`/`yMm` (either may be given alone), `dxMm`/`dyMm` (added
after `xMm`/`yMm` or the alignment), `type` (viewport type name or id; only the types valid for that viewport),
`alignTo`, `alignBy`. A bare id stands for `{viewport: id}`; top-level `alignTo`, `alignBy` and `type` are defaults for
items that do not give their own (`alignTo` only for items without `xMm`/`yMm`).

One transaction, one undo. Any problem (an unknown viewport or type, alignTo with xMm, a view on several sheets, a
view without a model transform with `alignBy=model`) leaves the document unchanged. The preview runs the change in a
rolled-back transaction (`dryRun`, default true) and reports `centerFrom`, `centerTo`, `centerAfter` and
`typeFrom`/`typeTo` per viewport. A reference that is itself moved in the same call is used at its current position,
with a warning.

## `revit_place_views_on_sheets` placement

| Argument | Meaning |
|---|---|
| `xMm`, `yMm` | Box centre for every placed viewport (both or neither). Default: the sheet centre as before |
| `viewportType` | Type for the new viewports. A type Revit refuses becomes a warning |
| `alignTo`, `alignBy` | Move each new viewport onto this reference after it is created |

The options are checked before anything is placed; the preview echoes them resolved as `placement`.

## Category visibility in views

`revit_set_view_category_visibility views=[{view, hideCategories?, showCategories?}]` is the per-view counterpart of
`revit_set_view_templates`' `hideCategories`/`showCategories`, and uses the same category matching (names, ids,
`OST_` names, `Parent: Sub` for subcategories, suggestions for near misses) and the same planner.

A view whose template controls the visibility of that kind of category (`V/G Overrides Model`, `… Annotation`,
`… Analytical Model` included in the template) is refused with one problem per kind: change the template instead
(every view using it changes), or stop the template controlling that parameter with `revit_set_view_templates
exclude`. A template that does not control the kind lets the view change. View templates themselves are refused
here with a pointer to `revit_set_view_templates`.

Hiding a workset in a view is a separate tool (worksets). Element-level overrides: `revit_set_element_graphics`.

## Not verified in Revit yet

Built and unit tested in a Linux container without Revit. To try in Revit 2026 and 2024:

- `alignBy=model` on plans with different crops and annotation crops, at the same and at different scales; a rotated
  viewport; a split crop.
- `type` on viewports of the "Viewport" family and the error list for an unknown name.
- `revit_set_view_category_visibility` on a view with no template, a template that controls model V/G and one that
  does not.
