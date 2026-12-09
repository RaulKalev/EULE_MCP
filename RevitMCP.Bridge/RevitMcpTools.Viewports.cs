using System.ComponentModel;
using ModelContextProtocol.Server;

namespace RevitMCP.Bridge;

/// <summary>
/// Views and viewports (docs/viewports.md): copy a crop region between views, move, retype and line up viewports
/// across sheets, and show or hide categories in views that have no template controlling them.
/// </summary>
internal sealed partial class RevitMcpTools
{
    private const string ViewportItemsDescription =
        "[{viewport (viewport id, or the id of a view placed on a sheet), xMm?/yMm? (box centre on the sheet, mm), " +
        "dxMm?/dyMm? (move by), type? (viewport type name or id), alignTo? (reference viewport or placed view id), " +
        "alignBy? (model | boxCenter)}]. A bare id stands for {viewport: id}.";

    private const string PlacementXDescription = "Box centre X on the sheet, mm (with yMm). Default: the sheet centre.";
    private const string PlacementYDescription = "Box centre Y on the sheet, mm (with xMm).";
    private const string PlacementTypeDescription = "Viewport type name or id for the new viewports (revit_list_viewport_types). Default: Revit's default.";
    private const string PlacementAlignToDescription = "Line the new viewports up with this placed viewport (or placed view) id: the same model point lands at the same sheet point.";
    private const string PlacementAlignByDescription = "With alignTo: model (default) | boxCenter.";

    /// <summary>The optional viewport placement arguments of revit_(preview_)place_views_on_sheets; only the ones given are sent.</summary>
    private static void AddViewportPlacement(Dictionary<string, object?> args, double? xMm, double? yMm, string? viewportType, long? alignTo, string? alignBy)
    {
        if (xMm != null) args["xMm"] = xMm.Value;
        if (yMm != null) args["yMm"] = yMm.Value;
        if (!string.IsNullOrWhiteSpace(viewportType)) args["viewportType"] = viewportType;
        if (alignTo is > 0) args["alignTo"] = alignTo.Value;
        if (!string.IsNullOrWhiteSpace(alignBy)) args["alignBy"] = alignBy;
    }

    // ── Crop regions ─────────────────────────────────────────────────────────

    [McpServerTool(Name = "revit_preview_set_view_crop_regions", ReadOnly = true),
     Description("Previews copying a reference view's crop region to target views WITHOUT changes. Required: referenceViewId, targetViewIds. Supported: floor, ceiling, engineering and area plans, sections, elevations, details, 3D views. A single non-split custom crop shape is copied exactly; split or multi-loop crops fall back to the rectangular crop box. Reports supported and skipped targets.")]
    public async Task<string> PreviewSetViewCropRegions(
        [Description("The view whose crop region is copied")] long referenceViewId,
        [Description("The views that get the crop region")] long[] targetViewIds,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["referenceViewId"] = referenceViewId,
            ["targetViewIds"] = targetViewIds ?? [],
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_preview_set_view_crop_regions", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_set_view_crop_regions"),
     Description("Copies a reference view's crop region to target views in one transaction. Requires approval. Same arguments as revit_preview_set_view_crop_regions. Existing custom crops on the targets are removed, the crop is activated and its visibility copied from the reference. Run the preview first. To line the views up on their sheets afterwards: revit_set_viewports with alignTo.")]
    public async Task<string> SetViewCropRegions(
        [Description("The view whose crop region is copied")] long referenceViewId,
        [Description("The views that get the crop region")] long[] targetViewIds,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["referenceViewId"] = referenceViewId,
            ["targetViewIds"] = targetViewIds ?? [],
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_set_view_crop_regions", args, cancellationToken));
    }

    // ── Viewports ────────────────────────────────────────────────────────────

    [McpServerTool(Name = "revit_list_viewport_types", ReadOnly = true),
     Description("Lists the viewport types (title shown, line, label) with id, name and how many viewports use each. Use the name or id as type in revit_set_viewports or viewportType in revit_place_views_on_sheets.")]
    public async Task<string> ListViewportTypes(
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_list_viewport_types", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_set_viewports", ReadOnly = true),
     Description("Previews revit_set_viewports WITHOUT changes: per viewport its sheet, view, type and box centre from/to in sheet mm, and problems. alignTo lines a viewport up with a reference viewport on another sheet so the same model point sits at the same sheet point (alignBy=model, default; needs the same scale and orientation) or so the box centres match (alignBy=boxCenter). dryRun (default true) also runs it in a rolled-back transaction.")]
    public async Task<string> PreviewSetViewports(
        [Description(ViewportItemsDescription)] object[] viewports,
        [Description("Default alignTo for items without a position: reference viewport or placed view id")] string? alignTo = null,
        [Description("Default alignBy: model (default) | boxCenter")] string? alignBy = null,
        [Description("Default viewport type (name or id) for items without one")] string? type = null,
        [Description("Run it in a rolled-back transaction to report what Revit refuses. Default true.")] bool dryRun = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = ViewportArgs(viewports, alignTo, alignBy, type, document);
        args["dryRun"] = dryRun;
        return FormatResult(await pipeClient.SendAsync("revit_preview_set_viewports", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_set_viewports"),
     Description("Moves viewports on their sheets (xMm/yMm box centre or dxMm/dyMm), changes their viewport type, and lines the same plan up across sheets (alignTo a reference viewport; e.g. the ATS, Side, Valve and VVS sheets of one floor). Requires approval. One transaction, one undo; any problem leaves the document unchanged. Run revit_preview_set_viewports first; revit_get_sheet_viewports lists viewports.")]
    public async Task<string> SetViewports(
        [Description(ViewportItemsDescription)] object[] viewports,
        [Description("Default alignTo for items without a position: reference viewport or placed view id")] string? alignTo = null,
        [Description("Default alignBy: model (default) | boxCenter")] string? alignBy = null,
        [Description("Default viewport type (name or id) for items without one")] string? type = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = ViewportArgs(viewports, alignTo, alignBy, type, document);
        return FormatResult(await pipeClient.SendAsync("revit_set_viewports", args, cancellationToken));
    }

    private static Dictionary<string, object?> ViewportArgs(object[] viewports, string? alignTo, string? alignBy, string? type, string? document) => new()
    {
        ["viewports"] = ToJToken(viewports),
        ["alignTo"] = alignTo ?? string.Empty,
        ["alignBy"] = alignBy ?? string.Empty,
        ["type"] = type ?? string.Empty,
        ["document"] = document ?? string.Empty
    };

    // ── Category visibility in views ─────────────────────────────────────────

    [McpServerTool(Name = "revit_preview_set_view_category_visibility", ReadOnly = true),
     Description("Previews revit_set_view_category_visibility WITHOUT changes: per view the categories that change (from/to), and problems — a view whose template controls that kind of category's visibility is refused (edit the template with revit_set_view_templates instead). dryRun (default true) also runs it in a rolled-back transaction.")]
    public async Task<string> PreviewSetViewCategoryVisibility(
        [Description("[{view (name or id), hideCategories? [...], showCategories? [...]}]; categories by name, id, OST_ name or 'Parent: Sub'")] object[] views,
        [Description("Run it in a rolled-back transaction to report what Revit refuses. Default true.")] bool dryRun = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["views"] = ToJToken(views),
            ["dryRun"] = dryRun,
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_preview_set_view_category_visibility", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_set_view_category_visibility"),
     Description("Shows or hides categories and subcategories in views (Visibility/Graphics, per view). Requires approval. For views whose template does not control that visibility; templates themselves: revit_set_view_templates. One transaction, one undo; any problem leaves the document unchanged. Run revit_preview_set_view_category_visibility first.")]
    public async Task<string> SetViewCategoryVisibility(
        [Description("[{view (name or id), hideCategories? [...], showCategories? [...]}]; categories by name, id, OST_ name or 'Parent: Sub'")] object[] views,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["views"] = ToJToken(views),
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_set_view_category_visibility", args, cancellationToken));
    }
}
