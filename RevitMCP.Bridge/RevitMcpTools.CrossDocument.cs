using System.ComponentModel;
using ModelContextProtocol.Server;

namespace RevitMCP.Bridge;

/// <summary>Copy between open documents (docs/copy-between-documents.md): drafting views, legends, schedules, types and elements.</summary>
internal sealed partial class RevitMcpTools
{
    private const string CopyFromDocumentSourceDescription =
        "The open project or template to copy from: title or path (revit_list_open_documents). Open a template with revit_open_document first.";
    private const string CopyFromDocumentViewsDescription =
        "Drafting views, legends or schedules in the source: names or ids. Each is copied whole with its contents.";
    private const string CopyFromDocumentTypesDescription =
        "Element types in the source: ids, \"Family: Type\" or type names (text, dimension, filled region, detail item, wall types…).";
    private const string CopyFromDocumentElementIdsDescription =
        "Element ids in the source. Model elements land at the same coordinates; view-specific ones (detail items, lines, text) go into targetView.";
    private const string CopyFromDocumentTargetViewDescription =
        "The view in the target to put view-specific elementIds into: name or id. Same kind as their source view (drafting to drafting, plan to plan).";
    private const string CopyFromDocumentIfViewExistsDescription =
        "A view of that type and name in the target: rename (default, the copy arrives as 'Name 2'), skip or fail.";
    private const string CopyFromDocumentIfTypeExistsDescription =
        "A type of that name in the target: useTarget (default, Revit's rule: the target's is kept and used), rename (system types: the source's arrives as 'Name 2') or fail (also stops a copy that would bring along a same-name type).";

    [McpServerTool(Name = "revit_preview_copy_from_document", ReadOnly = true),
     Description("Previews revit_copy_from_document without changing either model. Per item: action (copy | copyRenamed | useTarget | skip | fail), the name it would arrive under, and from a rolled-back trial in the target typesWithSameName: types the copy brings along whose names the target already has.")]
    public async Task<string> PreviewCopyFromDocument(
        [Description(CopyFromDocumentSourceDescription)] string sourceDocument,
        [Description(CopyFromDocumentViewsDescription)] object[]? views = null,
        [Description(CopyFromDocumentTypesDescription)] object[]? types = null,
        [Description(CopyFromDocumentElementIdsDescription)] long[]? elementIds = null,
        [Description(CopyFromDocumentTargetViewDescription)] string? targetView = null,
        [Description(CopyFromDocumentIfViewExistsDescription)] string ifViewExists = "rename",
        [Description(CopyFromDocumentIfTypeExistsDescription)] string ifTypeExists = "useTarget",
        [Description("true: any invalid or refused item rejects the whole request. Default false.")] bool atomic = false,
        [Description("Try it in a rolled-back transaction in the target (default true). false = static checks only.")] bool dryRun = true,
        [Description("The target project: " + DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = CopyFromDocumentArgs(sourceDocument, views, types, elementIds, targetView, ifViewExists, ifTypeExists, atomic);
        args["dryRun"] = dryRun;
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_copy_from_document", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_copy_from_document"),
     Description("Copies drafting views, legends, schedules, element types and elements from another open project or template (e.g. the company template) into the target, with Revit's own copy. Same-name views arrive renamed by default; same-name types use the target's by default (ifTypeExists). The source is never changed. Requires approval. One transaction in the target, one undo (atomic=true undoes all on any failure). Run revit_preview_copy_from_document first.")]
    public async Task<string> CopyFromDocument(
        [Description(CopyFromDocumentSourceDescription)] string sourceDocument,
        [Description(CopyFromDocumentViewsDescription)] object[]? views = null,
        [Description(CopyFromDocumentTypesDescription)] object[]? types = null,
        [Description(CopyFromDocumentElementIdsDescription)] long[]? elementIds = null,
        [Description(CopyFromDocumentTargetViewDescription)] string? targetView = null,
        [Description(CopyFromDocumentIfViewExistsDescription)] string ifViewExists = "rename",
        [Description(CopyFromDocumentIfTypeExistsDescription)] string ifTypeExists = "useTarget",
        [Description("true: any invalid or refused item rejects the whole request and nothing changes. Default false.")] bool atomic = false,
        [Description("The target project: " + DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = CopyFromDocumentArgs(sourceDocument, views, types, elementIds, targetView, ifViewExists, ifTypeExists, atomic);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_copy_from_document", args, cancellationToken));
    }

    private static Dictionary<string, object?> CopyFromDocumentArgs(
        string sourceDocument, object[]? views, object[]? types, long[]? elementIds, string? targetView,
        string ifViewExists, string ifTypeExists, bool atomic) => new()
    {
        ["sourceDocument"] = sourceDocument ?? string.Empty,
        ["views"] = ToJToken(views ?? []),
        ["types"] = ToJToken(types ?? []),
        ["elementIds"] = elementIds ?? [],
        ["targetView"] = targetView ?? string.Empty,
        ["ifViewExists"] = ifViewExists,
        ["ifTypeExists"] = ifTypeExists,
        ["atomic"] = atomic
    };
}
