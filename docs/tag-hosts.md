# One tag on several elements (Add/Remove Host)

Revit lets one tag point at several elements, each with its own leader (*Modify | Tags → Add/Remove Host*).
`revit_set_tag_hosts` does that for existing tags. To put one tag on a set of elements, tag one of them with
`revit_place_tags` and add the others here.

| Tool | Group | Permission | Purpose |
|---|---|---|---|
| `revit_preview_set_tag_hosts` | `tags` | Read-only | Has Revit make the change and rolls it back: the hosts now, the ones added and removed, the tag text before and after, and what Revit refuses. With only `tagId` it lists the tag's hosts |
| `revit_set_tag_hosts` | `tags` | Requires approval | Adds and removes hosts; one transaction, one undo |

```json
{ "tool": "revit_set_tag_hosts", "arguments": { "tagId": 50112, "addElementIds": [412233, 412240], "leaders": "all" } }
{ "tool": "revit_set_tag_hosts", "arguments": { "tagId": 50112, "removeElementIds": [412240] } }
{ "tool": "revit_set_tag_hosts", "arguments": { "useSelection": true } }
{ "tool": "revit_set_tag_hosts", "arguments": { "items": [
    { "tagId": 50112, "addElementIds": [412233] },
    { "tagId": 50130, "addLinkedElements": ["link:98765:3311"], "mergeElbows": true }
] } }
```

| Argument | Notes |
|---|---|
| `tagId` | The tag to change |
| `addElementIds`, `removeElementIds` | Elements of the host model. Adding one the tag has, or removing one it does not have, changes nothing and is said in `notes` |
| `addLinkedElements`, `removeLinkedElements` | Elements of a linked model, `"link:<linkInstanceId>:<elementId>"` as the model graph writes them |
| `useSelection` | Adds the selected elements (also those Tab-selected in a link) to the selected tag, or to `tagId` |
| `leaders` | `all`: a leader to every host. `one`: only one leader is shown (needs two hosts). `none`: no leaders. Left out: as the tag has it |
| `mergeElbows` | `true` joins the leaders at one elbow point. Left out: as the tag has it |
| `items` | Several tags in one call, each with the arguments above; replaces them |
| `document` | An open document other than the active one |

## Rules

- **All or nothing per tag.** When one host cannot be added, that tag stays as it was and `problems` names the host. The
  other tags of the call are still changed.
- **Same category.** Revit takes hosts of one category for a tag by category; a multi-category tag takes several.
- **Visible in the tag's view.** An element the tag's view does not show is refused, because its leader would point at
  nothing.
- **At least one host stays.** Removing the last host is refused; swap hosts by adding and removing in one call, or
  delete the tag.
- **Values that differ.** When the hosts' values differ, Revit shows that they vary instead of a value. Compare `text`
  with `textAfter` in the preview.
- **No leaders.** A tag without a leader gets hosts but shows no line to them; `notes` says so. Pass `leaders=all`.
- Refused beforehand, with the reason: room, space and area tags (one host only), adding to a material tag (it points at
  a face) or to a tag of a multi-reference annotation, a tag inside a group, a tag another user has borrowed.

`revit_place_tags` with `skipAlreadyTagged` counts every host of a tag as tagged. `revit_retag` places a tag with several
hosts by its first one. A tag's managed-tag marker follows when the element it names is removed from the tag.

## Built and tested so far

Built for Revit 2024 (net48) and Revit 2026 (net8.0-windows), whose tag APIs are the same here
(`IndependentTag.AddReferences` / `RemoveReferences`), and unit tested (`TagHostTests`: argument parsing, the host plan,
plan envelopes). Nothing has been run in Revit yet.

## Manual test in Revit

1. A plan with three devices of one category, one of them tagged with a leader: `revit_preview_set_tag_hosts` with
   `tagId` lists one host. With `addElementIds` of the other two it answers `wouldChange`, and the model is unchanged.
2. `revit_set_tag_hosts` with the same arguments: three leaders, one Undo restores the tag. The approval prompt names
   the tag and the number of hosts.
3. Devices with different values: `textAfter` shows what Revit writes when they vary.
4. Select a tag and two more devices, `useSelection=true`.
5. `removeElementIds` with one host, then with all hosts (refused).
6. `leaders` = `one`, `none`, `all`, and `mergeElbows=true`, then `false`.
7. A tag without a leader: the hosts are added and `notes` mentions `leaders=all`.
8. A tag whose leader has a free end: check where Revit puts the end of the new leader.
9. An element of another category (refused by Revit and named), one on another level (not visible in the view), and a
   call with `items` where one tag is refused and the other is changed.
10. A device of a linked model with `addLinkedElements`, for a tag that already points into that link and for one with
    hosts in the model.
11. The same calls 1, 2 and 5 in Revit 2024.
