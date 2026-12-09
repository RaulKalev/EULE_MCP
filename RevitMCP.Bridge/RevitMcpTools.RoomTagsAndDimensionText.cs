using System.ComponentModel;
using ModelContextProtocol.Server;

namespace RevitMCP.Bridge;

/// <summary>
/// Room, space and area tags, and the text of existing dimensions (docs/room-tags-and-dimension-text.md).
/// </summary>
internal sealed partial class RevitMcpTools
{
    private const string RoomTagsDescription =
        "Places room tags, MEP space tags or area tags in a plan view (revit_place_tags cannot tag rooms, spaces or areas). " +
        "Targets: elementIds (rooms, spaces or areas), useSelection (also rooms Tab-selected inside a link), tagAllInView=true " +
        "with kind (rooms | spaces | areas; with linkInstanceId the link's rooms the view shows), or linkInstanceId + " +
        "linkedElementIds / linkedElements for linked rooms. Tag type: tagTypeId or tagTypeName ('Family: Type' or a unique " +
        "type name); default the document's default tag type of that kind. position=location (default) or center, then " +
        "offsetXMm/offsetYMm on paper; addLeader draws a leader back to that point; orientation horizontal | vertical | model. " +
        "skipAlreadyTagged (default true). In a floor plan only elements on the view's level are tagged; areas need an area " +
        "plan of their scheme.";

    private const string DimensionTextFieldNote = "Left out = keep, \"\" = clear.";

    [McpServerTool(Name = "revit_preview_place_room_tags", ReadOnly = true),
     Description("Previews revit_place_room_tags without changing Revit: per room, space or area its number, name, tag point (mm) and status (tag, or skipped with the reason: already tagged, unplaced, another level, another area scheme), plus the tag type. Same arguments. " + RoomTagsDescription)]
    public async Task<string> PreviewPlaceRoomTags(
        [Description("Room, space or area element IDs in the host model.")] long[]? elementIds = null,
        [Description("Tag the rooms, spaces or areas in the current Revit selection (and rooms Tab-selected in a link).")] bool useSelection = false,
        [Description("Tag every element of kind the view shows.")] bool tagAllInView = false,
        [Description("rooms | spaces | areas. Default: read from the targets; rooms for tagAllInView.")] string? kind = null,
        [Description("Plan view ID. Default: the active view.")] long viewId = 0,
        [Description("Tag type element ID (a room, space or area tag type).")] long tagTypeId = 0,
        [Description("Tag type as 'Family: Type' or a unique type name.")] string? tagTypeName = null,
        [Description("location (default): the element's location point; center: the centre of its extents when inside it.")] string? position = null,
        [Description("Paper offset of the tag head to the right of the point, mm (scaled by the view scale).")] double offsetXMm = 0,
        [Description("Paper offset of the tag head up from the point, mm (scaled by the view scale).")] double offsetYMm = 0,
        [Description("Draw a leader from the tag to the point.")] bool addLeader = false,
        [Description("horizontal | vertical | model. Default: the tag's own.")] string? orientation = null,
        [Description("Skip elements this view already tags. Default true.")] bool skipAlreadyTagged = true,
        [Description("Rooms of a linked model: the link instance id in the host. With linkedElementIds, or with tagAllInView.")] long linkInstanceId = 0,
        [Description("Room ids in the linked document (with linkInstanceId).")] long[]? linkedElementIds = null,
        [Description("Linked rooms as graph ids \"link:<linkInstanceId>:<elementId>\".")] string[]? linkedElements = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildRoomTagArgs(elementIds, useSelection, tagAllInView, kind, viewId, tagTypeId, tagTypeName, position,
            offsetXMm, offsetYMm, addLeader, orientation, skipAlreadyTagged, linkInstanceId, linkedElementIds, linkedElements);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_place_room_tags", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_place_room_tags"),
     Description(RoomTagsDescription + " Requires approval; one transaction, one undo. Run revit_preview_place_room_tags first.")]
    public async Task<string> PlaceRoomTags(
        [Description("Room, space or area element IDs in the host model.")] long[]? elementIds = null,
        [Description("Tag the rooms, spaces or areas in the current Revit selection (and rooms Tab-selected in a link).")] bool useSelection = false,
        [Description("Tag every element of kind the view shows.")] bool tagAllInView = false,
        [Description("rooms | spaces | areas. Default: read from the targets; rooms for tagAllInView.")] string? kind = null,
        [Description("Plan view ID. Default: the active view.")] long viewId = 0,
        [Description("Tag type element ID (a room, space or area tag type).")] long tagTypeId = 0,
        [Description("Tag type as 'Family: Type' or a unique type name.")] string? tagTypeName = null,
        [Description("location (default): the element's location point; center: the centre of its extents when inside it.")] string? position = null,
        [Description("Paper offset of the tag head to the right of the point, mm (scaled by the view scale).")] double offsetXMm = 0,
        [Description("Paper offset of the tag head up from the point, mm (scaled by the view scale).")] double offsetYMm = 0,
        [Description("Draw a leader from the tag to the point.")] bool addLeader = false,
        [Description("horizontal | vertical | model. Default: the tag's own.")] string? orientation = null,
        [Description("Skip elements this view already tags. Default true.")] bool skipAlreadyTagged = true,
        [Description("Rooms of a linked model: the link instance id in the host. With linkedElementIds, or with tagAllInView.")] long linkInstanceId = 0,
        [Description("Room ids in the linked document (with linkInstanceId).")] long[]? linkedElementIds = null,
        [Description("Linked rooms as graph ids \"link:<linkInstanceId>:<elementId>\".")] string[]? linkedElements = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildRoomTagArgs(elementIds, useSelection, tagAllInView, kind, viewId, tagTypeId, tagTypeName, position,
            offsetXMm, offsetYMm, addLeader, orientation, skipAlreadyTagged, linkInstanceId, linkedElementIds, linkedElements);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_place_room_tags", args, cancellationToken));
    }

    private static Dictionary<string, object?> BuildRoomTagArgs(
        long[]? elementIds, bool useSelection, bool tagAllInView, string? kind, long viewId, long tagTypeId, string? tagTypeName,
        string? position, double offsetXMm, double offsetYMm, bool addLeader, string? orientation, bool skipAlreadyTagged,
        long linkInstanceId, long[]? linkedElementIds, string[]? linkedElements) => new()
    {
        ["elementIds"] = elementIds ?? [],
        ["useSelection"] = useSelection,
        ["tagAllInView"] = tagAllInView,
        ["kind"] = kind ?? string.Empty,
        ["viewId"] = viewId,
        ["tagTypeId"] = tagTypeId,
        ["tagTypeName"] = tagTypeName ?? string.Empty,
        ["position"] = position ?? string.Empty,
        ["offsetXMm"] = offsetXMm,
        ["offsetYMm"] = offsetYMm,
        ["addLeader"] = addLeader,
        ["orientation"] = orientation ?? string.Empty,
        ["skipAlreadyTagged"] = skipAlreadyTagged,
        ["linkInstanceId"] = linkInstanceId,
        ["linkedElementIds"] = linkedElementIds ?? [],
        ["linkedElements"] = linkedElements ?? []
    };

    [McpServerTool(Name = "revit_preview_set_dimension_text", ReadOnly = true),
     Description("Previews revit_set_dimension_text without changing Revit. Same arguments. Per dimension and segment: the measured value, the current prefix, suffix, above, below and valueOverride, and the changes from → to. With no field given it only lists the current text of the targets.")]
    public async Task<string> PreviewSetDimensionText(
        [Description("Dimension element IDs. Takes precedence over useSelection and viewId.")] long[]? elementIds = null,
        [Description("Edit the dimensions in the current Revit selection.")] bool useSelection = false,
        [Description("Scope when no elementIds/useSelection: -1 or omit = active view, 0 = all views, >0 = that view.")] long viewId = -1,
        [Description("Text before the value. " + DimensionTextFieldNote)] string? prefix = null,
        [Description("Text after the value. " + DimensionTextFieldNote)] string? suffix = null,
        [Description("Text above the value. " + DimensionTextFieldNote)] string? above = null,
        [Description("Text below the value. " + DimensionTextFieldNote)] string? below = null,
        [Description("Replace With Text: shown instead of the measured value. \"\" shows the value again.")] string? valueOverride = null,
        [Description("Clear every field that is not given.")] bool clearOverrides = false,
        [Description("0-based segments of multi-segment dimensions to edit. Default: every segment.")] int[]? segments = null,
        [Description(DimensionTextItemsDescription)] object[]? items = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildDimensionTextArgs(elementIds, useSelection, viewId, prefix, suffix, above, below, valueOverride, clearOverrides, segments, items);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_set_dimension_text", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_set_dimension_text"),
     Description("Edits the text of existing dimensions in place, as Revit's Dimension Text dialog does: prefix, suffix, above, below and valueOverride (Replace With Text). A field left out is kept, \"\" clears it; clearOverrides=true clears every field not given. Targets: elementIds, useSelection, or viewId (-1 active view, 0 all views); segments picks segments of multi-segment dimensions (default every segment). items gives each dimension its own text instead. Dimensions borrowed by another user are skipped; a field Revit refuses (for example on a spot dimension) is reported per dimension. Requires approval; one transaction, one undo. Run revit_preview_set_dimension_text first.")]
    public async Task<string> SetDimensionText(
        [Description("Dimension element IDs. Takes precedence over useSelection and viewId.")] long[]? elementIds = null,
        [Description("Edit the dimensions in the current Revit selection.")] bool useSelection = false,
        [Description("Scope when no elementIds/useSelection: -1 or omit = active view, 0 = all views, >0 = that view.")] long viewId = -1,
        [Description("Text before the value. " + DimensionTextFieldNote)] string? prefix = null,
        [Description("Text after the value. " + DimensionTextFieldNote)] string? suffix = null,
        [Description("Text above the value. " + DimensionTextFieldNote)] string? above = null,
        [Description("Text below the value. " + DimensionTextFieldNote)] string? below = null,
        [Description("Replace With Text: shown instead of the measured value. \"\" shows the value again.")] string? valueOverride = null,
        [Description("Clear every field that is not given.")] bool clearOverrides = false,
        [Description("0-based segments of multi-segment dimensions to edit. Default: every segment.")] int[]? segments = null,
        [Description(DimensionTextItemsDescription)] object[]? items = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildDimensionTextArgs(elementIds, useSelection, viewId, prefix, suffix, above, below, valueOverride, clearOverrides, segments, items);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_set_dimension_text", args, cancellationToken));
    }

    private const string DimensionTextItemsDescription =
        "Per-dimension text instead of the fields above: [{elementId, segmentIndex? | segments?, prefix?, suffix?, above?, " +
        "below?, valueOverride?, clearOverrides?}].";

    private static Dictionary<string, object?> BuildDimensionTextArgs(
        long[]? elementIds, bool useSelection, long viewId, string? prefix, string? suffix, string? above, string? below,
        string? valueOverride, bool clearOverrides, int[]? segments, object[]? items) => new()
    {
        ["elementIds"] = elementIds ?? [],
        ["useSelection"] = useSelection,
        ["viewId"] = viewId,
        // null keeps a field, "" clears it, so these are sent as given.
        ["prefix"] = prefix,
        ["suffix"] = suffix,
        ["above"] = above,
        ["below"] = below,
        ["valueOverride"] = valueOverride,
        ["clearOverrides"] = clearOverrides,
        ["segments"] = segments,
        ["items"] = ToJToken(items)
    };
}
