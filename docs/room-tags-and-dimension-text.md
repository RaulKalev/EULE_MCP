# Room tags, dimension text and family rename

Three gaps from the December 2026 tool review: `revit_place_tags` places IndependentTags only, so it cannot tag rooms,
spaces or areas; the text of an existing dimension could not be edited; and only types, views and sheets could be
renamed, not families.

| Tool | Group | Permission | Purpose |
|---|---|---|---|
| `revit_preview_place_room_tags` | `tags` | Read-only | Which rooms, spaces or areas would be tagged, where, with which tag type, and why others are skipped |
| `revit_place_room_tags` | `tags` | Requires approval | Places RoomTag, SpaceTag or AreaTag elements in a plan view |
| `revit_preview_set_dimension_text` | `tags` | Read-only | The current prefix, suffix, above, below and Replace With Text per dimension segment, and what would change |
| `revit_set_dimension_text` | `tags` | Requires approval | Edits that text in place |
| `revit_preview_rename` `entity=families` | `edit` | Read-only | Old → new family names, and the ones that cannot be renamed |
| `revit_rename` `entity=families` | `edit` | Requires approval | Renames loadable families |

Every tool takes `document` for an open document other than the active one. Selection-based calls need the document to
be active.

## Room, space and area tags

`revit_place_tags` sends rooms, spaces and areas here: when every target is one of them it stops and names
`revit_place_room_tags`; when some are, it tags the rest and says which were left out.

```json
{ "tool": "revit_place_room_tags", "arguments": { "tagAllInView": true, "kind": "rooms", "tagTypeName": "M_Room Tag: Room Tag With Area" } }
{ "tool": "revit_place_room_tags", "arguments": { "elementIds": [412233, 412240], "offsetYMm": 4, "addLeader": true } }
{ "tool": "revit_place_room_tags", "arguments": { "tagAllInView": true, "linkInstanceId": 98765 } }
{ "tool": "revit_place_room_tags", "arguments": { "tagAllInView": true, "kind": "areas", "viewId": 30411 } }
```

| Argument | Notes |
|---|---|
| `elementIds` | Rooms, spaces or areas of the host model. Anything else is ignored with a warning |
| `useSelection` | The selected rooms, spaces or areas, and rooms Tab-selected inside a link |
| `tagAllInView` + `kind` | Every room (default), space or area the view shows. With `linkInstanceId`: the link's rooms the view shows |
| `linkInstanceId` + `linkedElementIds`, `linkedElements` | Rooms of a linked model, as for `revit_place_tags` (`"link:<instance>:<id>"`) |
| `kind` | `rooms`, `spaces` or `areas`. Read from the targets when left out; one kind per call |
| `viewId` | A plan view (floor, ceiling or area plan). Default: the active view |
| `tagTypeId`, `tagTypeName` | A tag type of the kind's tag category; the name is `Family: Type` or a type name only one family has. Default: the document's default tag type for that category, else the first one |
| `position` | `location` (default): the element's location point. `center`: the centre of its extents, when that point lies inside the room or space (areas always use the location point) |
| `offsetXMm`, `offsetYMm` | Paper millimetres right and up from that point, multiplied by the view scale |
| `addLeader` | Draws a leader; with an offset its end is set back on the point |
| `orientation` | `horizontal`, `vertical` or `model`. Left out: the tag's own |
| `skipAlreadyTagged` | Default `true`: an element the view already has a tag for is skipped |

A repeat call where every target is already tagged succeeds with "nothing to tag". A tag Revit created but whose type,
leader or orientation it then refused stays in the model and is reported with its id and a warning.

Skipped with a reason, never forced: already tagged in this view, unplaced (no location), on another level than the
floor plan (a linked room counts as on the view's level when the levels' elevations differ by less than 10 mm), an
area of another area scheme. Linked spaces and areas cannot be tagged (Revit has no API for that). Section views are
refused for now; Revit's API takes a plan point only.

## Dimension text

```json
{ "tool": "revit_set_dimension_text", "arguments": { "elementIds": [50112], "suffix": " (TYP.)" } }
{ "tool": "revit_set_dimension_text", "arguments": { "viewId": -1, "clearOverrides": true } }
{ "tool": "revit_set_dimension_text", "arguments": { "elementIds": [50120], "segments": [1], "valueOverride": "EQ" } }
{ "tool": "revit_set_dimension_text", "arguments": { "items": [
    { "elementId": 50112, "below": "kaabliredel" },
    { "elementId": 50130, "segmentIndex": 0, "valueOverride": "VARIES" }
] } }
```

| Argument | Notes |
|---|---|
| `prefix`, `suffix`, `above`, `below`, `valueOverride` | Left out keeps the field, `""` clears it. `valueOverride` is Replace With Text; `""` shows the measured value again. Single line each, at most 256 characters |
| `clearOverrides` | Clears every field that is not given |
| `elementIds`, `useSelection`, `viewId` | Targets: ids, the selection, or the dimensions of a view (`-1` active, `0` all views, `>0` one view) |
| `segments` | 0-based segments of multi-segment dimensions. Default: every segment. A single-segment dimension is edited as a whole |
| `items` | `[{elementId, segmentIndex? or segments?, prefix?, suffix?, above?, below?, valueOverride?, clearOverrides?}]`: each dimension its own text; replaces the fields and targets above |

The preview with no field lists the current text of the targets (value, prefix, suffix, above, below, valueOverride per
segment). Dimensions borrowed by another user or out of date with central are skipped. A field Revit refuses (for example
a prefix on some spot dimensions, or a Replace With Text Revit does not accept) is reported per segment under `refused`;
the other fields and dimensions are still written. One transaction, one undo.

## Family rename

```json
{ "tool": "revit_preview_rename", "arguments": { "entity": "families", "familyCategory": "Lighting Fixtures", "mode": "FindReplace", "find": "EL_", "replace": "EULE_EL_" } }
{ "tool": "revit_rename", "arguments": { "entity": "families", "familyIds": [334455], "mode": "Template", "template": "EULE_Downlight" } }
```

| Argument | Notes |
|---|---|
| `familyIds` | Families; a family type id or an instance id picks its family |
| `familyCategory` | The family category's name, e.g. `Lighting Fixtures` |
| `nameFilter` | A substring of the family name (case-insensitive) |
| `mode` | `FindReplace`, `PrefixSuffix`, `Template` (`{Name}` is the current name; a template without it gives a fixed name), `RegexFindReplace` |

At least one of `familyIds`, `familyCategory`, `nameFilter` is needed. In-place families are left out of
`familyCategory` and `nameFilter` selections (with a warning); name one in `familyIds` to rename it. Family names are compared ignoring case, as Revit
does. A family is left as it is and reported when its new name is taken by a family that keeps its name, when two
families of the batch would get the same name, when the name has a character Revit refuses (`\ : { } [ ] | ; < > ? `` ` `` ~`)
or leading/trailing spaces, or when another user has borrowed it. Names may swap within one call: the tool renames
through temporary names. All or nothing: if Revit refuses one rename, the transaction is rolled back and no family is
renamed. Types keep their names (rename types with `revit_edit_family_types newName`), and the `.rfa` file on disk is not
renamed.

## Built and tested so far

Built for Revit 2024 (net48) and Revit 2026 (net8.0-windows) and unit tested (`RoomTagsDimensionTextFamilyRenameTests`:
option parsing, paper-to-model offsets, level tolerance, tag type names, dimension text edits and segment selection,
family name collisions, swaps and chains). Nothing has been run in Revit yet.

## Manual test in Revit

1. Floor plan with rooms of the host model, some already tagged: `revit_preview_place_room_tags tagAllInView=true` lists
   the untagged rooms of the view's level only, with tag points; the already tagged ones are skipped. Approve
   `revit_place_room_tags`; one Undo removes every tag.
2. `tagTypeName` as `Family: Type`, then as an ambiguous type name (refused with the choices).
3. `offsetYMm=5 addLeader=true`: the head sits 5 mm above the location point on paper, and the leader ends in the room.
4. `position=center` on an L-shaped room: the location point is used, with the note.
5. A linked architectural model: `tagAllInView=true linkInstanceId=<id>` tags the link's rooms on the view's level; a
   second run skips them as already tagged.
6. An MEP model: `kind=spaces tagAllInView=true` places space tags. An area plan: `kind=areas` places area tags; areas of
   another scheme are skipped.
7. `revit_place_tags` with room ids now answers with `revit_place_room_tags`.
8. A single-segment and a three-segment dimension: `revit_preview_set_dimension_text` with no field lists their text;
   `revit_set_dimension_text suffix=" (TYP.)"` changes all segments; `segments=[1] valueOverride="EQ"` only the middle
   one; `clearOverrides=true` restores the measured values. Try a spot elevation and check what lands in `refused`.
9. Workshared model with a dimension borrowed by another user: it is skipped.
10. `revit_preview_rename entity=families familyCategory="Lighting Fixtures" mode=PrefixSuffix prefix="EULE_"`, then
    `revit_rename` with the same arguments: names change, types and instances are untouched, one Undo restores them.
11. Families `A` and `AA`: `mode=PrefixSuffix prefix="A"` renames `A` → `AA` and `AA` → `AAA` in one call (the name
    `AA` is handed on). Then rename a family to a name another family keeps: it is reported as blocked and the others
    in the call are renamed.
