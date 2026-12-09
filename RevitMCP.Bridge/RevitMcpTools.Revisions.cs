using System.ComponentModel;
using ModelContextProtocol.Server;

namespace RevitMCP.Bridge;

/// <summary>
/// Revisions (docs/revisions.md): create a revision, draw revision clouds, add existing revisions to sheets, edit revisions
/// and mark them issued. The read tools (revit_list_revisions, revit_get_sheet_revisions,
/// revit_list_revision_numbering_sequences) live in RevitMcpTools.cs.
/// </summary>
internal sealed partial class RevitMcpTools
{
    private const string RevisionReferenceDescription =
        "A revision: its element id or sequence number (a number), its revision number or description (text), " +
        "or {id | sequenceNumber | revisionNumber | description}.";

    private const string RevisionCloudsDescription =
        "Clouds: [{minX, minY, maxX, maxY} | {points: [{x, y}, ...]} | {aroundElementIds: [ids], offsetMm? (paper mm, default 5)}, " +
        "comments?, mark?]. mm: model x/y in a plan, sheet x/y on a sheet, the view's right/up in a section or elevation " +
        "(as revit_create_rectangle). On a sheet, aroundElementIds may be viewports.";

    private const string SheetRevisionModeDescription =
        "add (default): add these revisions to each sheet; remove: take them off; set: the sheet's added revisions become exactly these.";

    private const string RevisionEditsDescription =
        "[{revision, description?, revisionDate?, issuedTo?, issuedBy?, visibility? (Hidden | TagVisible | CloudAndTagVisible), " +
        "numberingSequenceId?, issued? (true marks it issued, false reopens it)}]. revision: id, sequence number, revision number or description. " +
        "Fields left out stay. An issued revision is locked: to edit one, pass issued in the same entry (true: un-issue, edit, issue again; false: leave it open).";

    [McpServerTool(Name = "revit_create_revision"),
     Description("Creates a project revision and optionally adds it to sheets (Revisions on Sheet). Requires approval. Revit assigns the " +
                 "sequence and revision number. isIssued=true marks it issued after everything else is set. numberingSequenceId comes from " +
                 "revit_list_revision_numbering_sequences. To add an existing revision to sheets use revit_set_sheet_revisions; to change or " +
                 "issue it later, revit_edit_revisions.")]
    public async Task<string> CreateRevision(
        [Description("Revision date text, as shown in the title block (e.g. 2026-12-09).")] string? revisionDate = null,
        [Description("Revision description.")] string? description = null,
        [Description("Issued to.")] string? issuedTo = null,
        [Description("Issued by.")] string? issuedBy = null,
        [Description("Mark the new revision issued. Default false.")] bool isIssued = false,
        [Description("Revision numbering sequence element id (revit_list_revision_numbering_sequences); default the project's.")] long? numberingSequenceId = null,
        [Description("Sheets to add the revision to, by element id.")] long[]? sheetIds = null,
        [Description("Sheets to add the revision to, by sheet number.")] string[]? sheetNumbers = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["revisionDate"] = revisionDate ?? string.Empty,
            ["description"] = description ?? string.Empty,
            ["issuedTo"] = issuedTo ?? string.Empty,
            ["issuedBy"] = issuedBy ?? string.Empty,
            ["isIssued"] = isIssued,
            ["numberingSequenceId"] = numberingSequenceId ?? 0L,
            ["sheetIds"] = sheetIds ?? [],
            ["sheetNumbers"] = sheetNumbers ?? []
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_create_revision", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_list_revision_clouds", ReadOnly = true),
     Description("Lists revision clouds: cloudId, revision (id, sequence, number, issued), the owner view, the sheets it shows on, comments, " +
                 "mark and its box in mm in the owner view's frame. Filters: viewId (clouds drawn in that view or sheet), sheetIds/sheetNumbers " +
                 "(clouds that show on those sheets, drawn on the sheet or in its views), revisions. Delete clouds with revit_delete.")]
    public async Task<string> ListRevisionClouds(
        [Description("Only clouds drawn in this view or sheet.")] long? viewId = null,
        [Description("Only clouds that show on these sheets (by element id).")] long[]? sheetIds = null,
        [Description("Only clouds that show on these sheets (by sheet number).")] string[]? sheetNumbers = null,
        [Description("Only clouds on these revisions. " + RevisionReferenceDescription)] object[]? revisions = null,
        [Description("Most clouds to return. Default 500.")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["viewId"] = viewId ?? 0L,
            ["sheetIds"] = sheetIds ?? [],
            ["sheetNumbers"] = sheetNumbers ?? [],
            ["revisions"] = ToJToken(revisions ?? []),
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_list_revision_clouds", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_create_revision_clouds", ReadOnly = true),
     Description("Previews revit_create_revision_clouds without changing the model: the view, the revision (and whether it was the default), " +
                 "each cloud's outline in mm and problems (an issued revision, an element not visible in the view, an outline that crosses itself).")]
    public async Task<string> PreviewCreateRevisionClouds(
        [Description(RevisionCloudsDescription)] object[] clouds,
        [Description("The revision the clouds belong to; default the last revision that is not issued. " + RevisionReferenceDescription)] object? revision = null,
        [Description("View or sheet to draw in; default the active view. Not a 3D view.")] long? viewId = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        return FormatResult(await pipeClient.SendAsync("revit_preview_create_revision_clouds",
            RevisionCloudArgs(clouds, revision, viewId, document), cancellationToken));
    }

    [McpServerTool(Name = "revit_create_revision_clouds"),
     Description("Draws revision clouds in a view or on a sheet, on one revision. Requires approval. One transaction, one undo; any problem " +
                 "draws nothing. A cloud around elements (aroundElementIds) is a rectangle round their extent in the view plus offsetMm of paper. " +
                 "Returns cloudIds and the sheets each shows on. Run revit_preview_create_revision_clouds first. Revit takes no clouds on an issued revision.")]
    public async Task<string> CreateRevisionClouds(
        [Description(RevisionCloudsDescription)] object[] clouds,
        [Description("The revision the clouds belong to; default the last revision that is not issued. " + RevisionReferenceDescription)] object? revision = null,
        [Description("View or sheet to draw in; default the active view. Not a 3D view.")] long? viewId = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        return FormatResult(await pipeClient.SendAsync("revit_create_revision_clouds",
            RevisionCloudArgs(clouds, revision, viewId, document), cancellationToken));
    }

    private static Dictionary<string, object?> RevisionCloudArgs(object[] clouds, object? revision, long? viewId, string? document) => new()
    {
        ["clouds"] = ToJToken(clouds),
        ["revision"] = ToJToken(revision),
        ["viewId"] = viewId ?? 0L,
        ["document"] = document ?? string.Empty
    };

    [McpServerTool(Name = "revit_preview_set_sheet_revisions", ReadOnly = true),
     Description("Previews revit_set_sheet_revisions without changing the model: per sheet the revisions added and removed and the list after, " +
                 "problems (Revit locks issued revisions, so they cannot be added or taken off) and notes (a revision a cloud shows stays on the sheet).")]
    public async Task<string> PreviewSetSheetRevisions(
        [Description("Revisions to add, remove or set. " + RevisionReferenceDescription)] object[] revisions,
        [Description("Sheets by element id.")] long[]? sheetIds = null,
        [Description("Sheets by sheet number.")] string[]? sheetNumbers = null,
        [Description("Every sheet of the document. Default false.")] bool allSheets = false,
        [Description(SheetRevisionModeDescription)] string mode = "add",
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        return FormatResult(await pipeClient.SendAsync("revit_preview_set_sheet_revisions",
            SheetRevisionArgs(revisions, sheetIds, sheetNumbers, allSheets, mode, document), cancellationToken));
    }

    [McpServerTool(Name = "revit_set_sheet_revisions"),
     Description("Adds existing revisions to sheets (Revisions on Sheet), takes them off, or sets the list. Requires approval. One transaction, " +
                 "one undo; any problem changes nothing. A revision a revision cloud brings to the sheet stays there. Run " +
                 "revit_preview_set_sheet_revisions first; revit_get_sheet_revisions shows what a sheet has and why.")]
    public async Task<string> SetSheetRevisions(
        [Description("Revisions to add, remove or set. " + RevisionReferenceDescription)] object[] revisions,
        [Description("Sheets by element id.")] long[]? sheetIds = null,
        [Description("Sheets by sheet number.")] string[]? sheetNumbers = null,
        [Description("Every sheet of the document. Default false.")] bool allSheets = false,
        [Description(SheetRevisionModeDescription)] string mode = "add",
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        return FormatResult(await pipeClient.SendAsync("revit_set_sheet_revisions",
            SheetRevisionArgs(revisions, sheetIds, sheetNumbers, allSheets, mode, document), cancellationToken));
    }

    private static Dictionary<string, object?> SheetRevisionArgs(
        object[] revisions, long[]? sheetIds, string[]? sheetNumbers, bool allSheets, string mode, string? document) => new()
    {
        ["revisions"] = ToJToken(revisions),
        ["sheetIds"] = sheetIds ?? [],
        ["sheetNumbers"] = sheetNumbers ?? [],
        ["allSheets"] = allSheets,
        ["mode"] = mode,
        ["document"] = document ?? string.Empty
    };

    [McpServerTool(Name = "revit_preview_edit_revisions", ReadOnly = true),
     Description("Previews revit_edit_revisions without changing the model: per revision the field changes (from/to), issued before and after, and problems.")]
    public async Task<string> PreviewEditRevisions(
        [Description(RevisionEditsDescription)] object[] revisions,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        return FormatResult(await pipeClient.SendAsync("revit_preview_edit_revisions",
            new Dictionary<string, object?> { ["revisions"] = ToJToken(revisions), ["document"] = document ?? string.Empty }, cancellationToken));
    }

    [McpServerTool(Name = "revit_edit_revisions"),
     Description("Edits revisions (description, date, issued to/by, visibility, numbering sequence) and marks them issued (issued=true) or " +
                 "reopens them (issued=false). Requires approval. One transaction, one undo; any problem changes nothing. Run " +
                 "revit_preview_edit_revisions first.")]
    public async Task<string> EditRevisions(
        [Description(RevisionEditsDescription)] object[] revisions,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        return FormatResult(await pipeClient.SendAsync("revit_edit_revisions",
            new Dictionary<string, object?> { ["revisions"] = ToJToken(revisions), ["document"] = document ?? string.Empty }, cancellationToken));
    }
}
