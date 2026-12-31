using System.ComponentModel;
using ModelContextProtocol.Server;

namespace RevitMCP.Bridge;

/// <summary>Revit's Add/Remove Host for tags: one tag on several elements, and tag leaders (docs/tag-hosts.md).</summary>
internal sealed partial class RevitMcpTools
{
    private const string TagHostItemsDescription =
        "Several tags instead of the fields above: [{tagId, addElementIds?, removeElementIds?, addLinkedElements?, " +
        "removeLinkedElements?, leaders?, leaderEndCondition?, leaderEnds?, mergeElbows?}].";

    private const string TagLeaderEndsDescription =
        "Where free leader ends go: [{elementId? | linkedElement?, xMm?, yMm?, zMm?}] in model mm; the element is the host " +
        "the leader points at (not needed for a tag with one host), a coordinate left out is kept. Makes the ends free.";

    [McpServerTool(Name = "revit_preview_set_tag_hosts", ReadOnly = true),
     Description("Previews adding hosts to a tag or removing them (Add/Remove Host): Revit makes the change and it is rolled back, so a host Revit refuses is known beforehand. Same arguments as revit_set_tag_hosts. Per tag: its hosts, the ones added and removed, the tag text before and after, leader settings with free leader ends (model mm), and problems. With only tags given it lists their hosts and leaders.")]
    public async Task<string> PreviewSetTagHosts(
        [Description("The tag to change.")] long tagId = 0,
        [Description("Several tags that get the same leader settings (hosts belong to one tag: use items).")] long[]? tagIds = null,
        [Description("Element IDs the tag should point at as well.")] long[]? addElementIds = null,
        [Description("Element IDs to take off the tag. At least one host stays.")] long[]? removeElementIds = null,
        [Description("Elements of linked models to add, \"link:<linkInstanceId>:<elementId>\".")] string[]? addLinkedElements = null,
        [Description("Elements of linked models to take off, \"link:<linkInstanceId>:<elementId>\".")] string[]? removeLinkedElements = null,
        [Description("Add the selected elements to the selected tag (or to tagId); with only tags selected, set their leaders.")] bool useSelection = false,
        [Description("Leaders shown: all | one | none. Left out: as the tag has it.")] string? leaders = null,
        [Description("Attached or Free leader ends. Left out: as the tag has it.")] string? leaderEndCondition = null,
        [Description(TagLeaderEndsDescription)] object[]? leaderEnds = null,
        [Description("Join the leaders at one elbow point. Left out: as the tag has it.")] bool? mergeElbows = null,
        [Description(TagHostItemsDescription)] object[]? items = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildTagHostArgs(tagId, tagIds, addElementIds, removeElementIds, addLinkedElements, removeLinkedElements,
            useSelection, leaders, leaderEndCondition, leaderEnds, mergeElbows, items);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_set_tag_hosts", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_set_tag_hosts"),
     Description("Adds hosts to an existing tag or removes them, as Revit's Add/Remove Host does: one tag points at several elements, each with its own leader. Also sets the leaders of any tag, hand-placed ones included, without moving it: which are shown, Attached or Free leader end, where a free end is, merged elbows. To put one tag on a set of elements, tag one with revit_place_tags and add the others here. A tag by category takes hosts of its own category; when the hosts' values differ the tag shows that they vary instead of a value (see textAfter). Each tag is all or nothing: when Revit refuses one host, that tag stays as it was and the host is named. Requires approval; one transaction, one undo. Run revit_preview_set_tag_hosts first.")]
    public async Task<string> SetTagHosts(
        [Description("The tag to change.")] long tagId = 0,
        [Description("Several tags that get the same leader settings (hosts belong to one tag: use items).")] long[]? tagIds = null,
        [Description("Element IDs the tag should point at as well.")] long[]? addElementIds = null,
        [Description("Element IDs to take off the tag. At least one host stays.")] long[]? removeElementIds = null,
        [Description("Elements of linked models to add, \"link:<linkInstanceId>:<elementId>\".")] string[]? addLinkedElements = null,
        [Description("Elements of linked models to take off, \"link:<linkInstanceId>:<elementId>\".")] string[]? removeLinkedElements = null,
        [Description("Add the selected elements to the selected tag (or to tagId); with only tags selected, set their leaders.")] bool useSelection = false,
        [Description("Leaders shown: all | one | none. Left out: as the tag has it.")] string? leaders = null,
        [Description("Attached or Free leader ends. Left out: as the tag has it.")] string? leaderEndCondition = null,
        [Description(TagLeaderEndsDescription)] object[]? leaderEnds = null,
        [Description("Join the leaders at one elbow point. Left out: as the tag has it.")] bool? mergeElbows = null,
        [Description(TagHostItemsDescription)] object[]? items = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildTagHostArgs(tagId, tagIds, addElementIds, removeElementIds, addLinkedElements, removeLinkedElements,
            useSelection, leaders, leaderEndCondition, leaderEnds, mergeElbows, items);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_set_tag_hosts", args, cancellationToken));
    }

    private static Dictionary<string, object?> BuildTagHostArgs(
        long tagId, long[]? tagIds, long[]? addElementIds, long[]? removeElementIds, string[]? addLinkedElements, string[]? removeLinkedElements,
        bool useSelection, string? leaders, string? leaderEndCondition, object[]? leaderEnds, bool? mergeElbows, object[]? items) => new()
    {
        ["tagId"] = tagId,
        ["tagIds"] = tagIds ?? [],
        ["addElementIds"] = addElementIds ?? [],
        ["removeElementIds"] = removeElementIds ?? [],
        ["addLinkedElements"] = addLinkedElements ?? [],
        ["removeLinkedElements"] = removeLinkedElements ?? [],
        ["useSelection"] = useSelection,
        ["leaders"] = leaders ?? string.Empty,
        ["leaderEndCondition"] = leaderEndCondition ?? string.Empty,
        ["leaderEnds"] = ToJToken(leaderEnds),
        ["mergeElbows"] = mergeElbows,
        ["items"] = ToJToken(items)
    };
}
