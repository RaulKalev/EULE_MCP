using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMCP.Addin.Annotation;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.Services;
using RevitMCP.Addin.Transactions;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools.DimensionText;

/// <summary>Registers the dimension text tools. Called once from App.OnStartup.</summary>
public static class DimensionTextToolRegistration
{
    public static void Register(ExternalEventHandler handler)
    {
        handler.RegisterTool(new PreviewSetDimensionTextTool());
        handler.RegisterTool(new SetDimensionTextTool());
    }
}

/// <summary>revit_preview_set_dimension_text: current text overrides per segment and what would change.</summary>
public sealed class PreviewSetDimensionTextTool : IRevitMcpTool
{
    public const string ToolName = "revit_preview_set_dimension_text";
    public string Name => ToolName;

    public string Description =>
        "Previews editing the text of existing dimensions (Revit's Dimension Text dialog), without changing the model. " +
        "Same arguments as revit_set_dimension_text. Per dimension and segment: the measured value, the current prefix, " +
        "suffix, above, below and valueOverride, and the changes from → to. With no field given it only lists the current " +
        "text (readOnly listing).";

    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Elements;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(DimensionTextExecutor.Execute(uiapp, request, apply: false, cancellationToken));
}

/// <summary>revit_set_dimension_text: prefix, suffix, above, below and replace-with-text of existing dimensions.</summary>
public sealed class SetDimensionTextTool : IRevitMcpTool, IApprovalSummaryTool
{
    public const string ToolName = "revit_set_dimension_text";
    public string Name => ToolName;

    public string Description =>
        "Edits the text of existing dimensions in place, as Revit's Dimension Text dialog does: prefix, suffix, above, " +
        "below and valueOverride (Replace With Text). A field left out is kept, \"\" clears it, clearOverrides=true clears " +
        "every field not given (valueOverride \"\" shows the measured value again). Targets: elementIds, useSelection, or " +
        "viewId (-1 active view, 0 all views, >0 one view); segments=[0,2] picks segments of multi-segment dimensions " +
        "(default every segment). items=[{elementId, segmentIndex? | segments?, prefix?, suffix?, above?, below?, " +
        "valueOverride?, clearOverrides?}] gives each dimension its own text instead. Dimensions borrowed by another user " +
        "are skipped; Revit's refusal of one field (for example on a spot dimension) is reported per dimension. Requires " +
        "approval; one transaction, one undo. Run revit_preview_set_dimension_text first.";

    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Elements;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(DimensionTextExecutor.Execute(uiapp, request, apply: true, cancellationToken));

    public string? BuildApprovalSummary(UIApplication uiapp, McpToolRequest request)
    {
        var preview = DimensionTextExecutor.Execute(uiapp, request, apply: false, CancellationToken.None, summaryOnly: true);
        return preview.Success ? preview.Message : null;
    }
}

internal static class DimensionTextExecutor
{
    private const int MaxListed = 300;

    private sealed class SegmentWork
    {
        public Dimension Dimension = null!;
        /// <summary>-1 for a single-segment dimension.</summary>
        public int Index;
        public string Value = string.Empty;
        public DimensionTextState Current = new();
        public List<DimensionTextFieldChange> Changes = new();
        public List<string> Refused = new();
    }

    public static McpToolResult Execute(UIApplication uiapp, McpToolRequest request, bool apply, CancellationToken cancellationToken, bool summaryOnly = false)
    {
        var sw = Stopwatch.StartNew();
        var documentTarget = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (documentTarget == null) return documentFailure!;
        var doc = documentTarget.Document;
        var uidoc = ToolDocument.UiDocumentOf(uiapp, documentTarget);
        var args = request.Arguments;
        if (ToolArguments.GetBool(args, "useSelection") && uidoc == null)
            return ToolDocument.ActiveRequired(request, "useSelection", doc.Title);

        // Edits: per-dimension items, or one edit for every target.
        List<DimensionTextEdit>? items = null;
        DimensionTextEdit? common = null;
        var listOnly = false;
        if (args.TryGetValue("items", out var rawItems) && rawItems != null && !(rawItems is string s && s.Trim().Length == 0)
            && !(rawItems is Newtonsoft.Json.Linq.JValue { Type: Newtonsoft.Json.Linq.JTokenType.Null }))
        {
            items = DimensionTextPlanner.ParseItems(rawItems, out var itemsError);
            if (items == null) return Fail(request, itemsError!);
        }
        else
        {
            common = DimensionTextPlanner.ParseEdit(args, ToolArguments.GetBool(args, "clearOverrides"), out var editError);
            if (common == null)
            {
                if (apply) return Fail(request, editError!);
                listOnly = true;
                common = new DimensionTextEdit();
            }
            var segments = DimensionTextPlanner.ParseSegments(args.TryGetValue("segments", out var rawSegments) ? rawSegments : null, "segments", out var segmentsError);
            if (segmentsError != null) return Fail(request, segmentsError);
            common.Segments = segments;
        }

        var warnings = new List<string>();
        var skipped = new List<object>();
        List<(Dimension Dimension, DimensionTextEdit Edit)> work;
        string scope;
        if (items != null)
        {
            scope = $"{items.Count} item(s)";
            work = new List<(Dimension, DimensionTextEdit)>();
            foreach (var item in items)
            {
                var element = doc.GetElement(new ElementId(item.ElementId));
                if (element is Dimension dimension) work.Add((dimension, item));
                else skipped.Add(Skip(item.ElementId, element == null ? "element not found" : "not a dimension"));
            }
        }
        else
        {
            var dims = ResolveTargets(uidoc, doc, args, warnings, skipped, out scope, out var targetError);
            if (dims == null) return Fail(request, targetError!);
            work = dims.Select(d => (d, common!)).ToList();
        }

        var segmentsWork = new List<SegmentWork>();
        var unchangedCount = 0;
        var isWorkshared = doc.IsWorkshared;
        foreach (var (dimension, edit) in work)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = SafeSegmentCount(dimension);
            var indexes = DimensionTextPlanner.SegmentsToEdit(count, edit.Segments, out var missing);
            if (missing.Count > 0)
                warnings.Add($"Dimension {dimension.Id.Value} has {Math.Max(count, 1)} segment(s); segment index(es) {string.Join(", ", missing)} do not exist.");

            var blocked = !listOnly && isWorkshared ? WorksharingBlock(doc, dimension.Id) : null;
            foreach (var index in indexes)
            {
                var segment = new SegmentWork { Dimension = dimension, Index = index };
                Read(segment);
                segment.Changes = DimensionTextPlanner.Plan(segment.Current, edit);
                if (listOnly || segment.Changes.Count > 0)
                {
                    if (blocked != null) { skipped.Add(Skip(dimension.Id.Value, blocked)); break; }
                    segmentsWork.Add(segment);
                }
                else unchangedCount++;
            }
        }

        var changing = segmentsWork.Where(w => w.Changes.Count > 0).ToList();
        var dimensionCount = changing.Select(w => w.Dimension.Id.Value).Distinct().Count();

        if (!apply)
        {
            sw.Stop();
            var message = listOnly
                ? $"Listed the text of {segmentsWork.Count} dimension segment(s) ({scope}); give a field to plan a change."
                : $"{(summaryOnly ? "Edit" : "Preview: would edit")} the text of {dimensionCount} dimension(s), {changing.Count} segment(s); {unchangedCount} unchanged, {skipped.Count} skipped.";
            if (summaryOnly)
                return listOnly
                    ? new McpToolResult { RequestId = request.RequestId, Success = false, Message = message }
                    : new McpToolResult { RequestId = request.RequestId, Success = true, Message = message + Sample(changing) };
            return Result(request, true, message, scope, listOnly ? segmentsWork : changing, unchangedCount, skipped, warnings, null, sw.ElapsedMilliseconds);
        }

        if (changing.Count == 0)
        {
            sw.Stop();
            return Result(request, true, $"Nothing to change: {unchangedCount} segment(s) already have that text, {skipped.Count} skipped.",
                scope, changing, unchangedCount, skipped, warnings, null, sw.ElapsedMilliseconds);
        }

        var (success, diagnostics) = RevitTransactionRunner.Run(doc, "Revit MCP - Edit Dimension Text", () =>
        {
            foreach (var segment in changing)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var change in segment.Changes)
                {
                    try { Write(segment, change.Field, change.To); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        segment.Refused.Add($"{change.Field}: {ex.Message}");
                    }
                }
            }
            try { doc.Regenerate(); } catch (Exception swallowed) { Swallowed.Note(swallowed); }
            foreach (var segment in changing) Read(segment);   // report what Revit kept
        });
        sw.Stop();

        if (!success)
            return new McpToolResult
            {
                RequestId = request.RequestId,
                Success = false,
                Message = diagnostics.OriginalError ?? "Transaction failed; no dimension text was changed.",
                Warnings = warnings,
                Data = new { transactionDiagnostics = diagnostics },
                DurationMs = sw.ElapsedMilliseconds
            };

        var refused = changing.Count(s => s.Refused.Count > 0);
        return Result(request, refused < changing.Count,
            $"Edited the text of {dimensionCount} dimension(s), {changing.Count - refused} segment(s); {unchangedCount} unchanged, {skipped.Count} skipped" +
            $"{(refused > 0 ? $", {refused} with fields Revit refused" : string.Empty)}.",
            scope, changing, unchangedCount, skipped, warnings, diagnostics, sw.ElapsedMilliseconds);
    }

    private static int SafeSegmentCount(Dimension dimension)
    {
        try { return dimension.NumberOfSegments; }
        catch (Exception) { return 0; }
    }

    private static void Read(SegmentWork work)
    {
        if (work.Index < 0)
        {
            var d = work.Dimension;
            work.Value = Safe(() => d.ValueString);
            work.Current = new DimensionTextState
            {
                Prefix = Safe(() => d.Prefix),
                Suffix = Safe(() => d.Suffix),
                Above = Safe(() => d.Above),
                Below = Safe(() => d.Below),
                ValueOverride = Safe(() => d.ValueOverride)
            };
            return;
        }

        var s = work.Dimension.Segments.get_Item(work.Index);
        work.Value = Safe(() => s.ValueString);
        work.Current = new DimensionTextState
        {
            Prefix = Safe(() => s.Prefix),
            Suffix = Safe(() => s.Suffix),
            Above = Safe(() => s.Above),
            Below = Safe(() => s.Below),
            ValueOverride = Safe(() => s.ValueOverride)
        };
    }

    private static void Write(SegmentWork work, string field, string value)
    {
        if (work.Index < 0)
        {
            var d = work.Dimension;
            switch (field)
            {
                case DimensionTextPlanner.FieldPrefix: d.Prefix = value; break;
                case DimensionTextPlanner.FieldSuffix: d.Suffix = value; break;
                case DimensionTextPlanner.FieldAbove: d.Above = value; break;
                case DimensionTextPlanner.FieldBelow: d.Below = value; break;
                case DimensionTextPlanner.FieldValueOverride: d.ValueOverride = value; break;
            }
            return;
        }

        var s = work.Dimension.Segments.get_Item(work.Index);
        switch (field)
        {
            case DimensionTextPlanner.FieldPrefix: s.Prefix = value; break;
            case DimensionTextPlanner.FieldSuffix: s.Suffix = value; break;
            case DimensionTextPlanner.FieldAbove: s.Above = value; break;
            case DimensionTextPlanner.FieldBelow: s.Below = value; break;
            case DimensionTextPlanner.FieldValueOverride: s.ValueOverride = value; break;
        }
    }

    private static List<Dimension>? ResolveTargets(
        UIDocument? uidoc, Document doc, Dictionary<string, object?> args, List<string> warnings, List<object> skipped,
        out string scope, out string? error)
    {
        error = null;
        var elementIds = ToolArguments.GetLongArray(args, "elementIds");
        if (elementIds.Length > 0)
        {
            scope = $"{elementIds.Length} element id(s)";
            var list = new List<Dimension>();
            foreach (var id in elementIds.Distinct())
            {
                var element = doc.GetElement(new ElementId(id));
                if (element is Dimension dimension) list.Add(dimension);
                else skipped.Add(Skip(id, element == null ? "element not found" : "not a dimension"));
            }
            return list;
        }

        if (ToolArguments.GetBool(args, "useSelection"))
        {
            scope = "current selection";
            var list = new List<Dimension>();
            var others = 0;
            foreach (var id in uidoc!.Selection.GetElementIds())
            {
                if (doc.GetElement(id) is Dimension dimension) list.Add(dimension);
                else others++;
            }
            if (others > 0) warnings.Add($"{others} selected element(s) are not dimensions and were ignored.");
            if (list.Count == 0)
            {
                error = "The current selection contains no dimensions.";
                return null;
            }
            return list;
        }

        var viewId = ToolArguments.GetLong(args, "viewId", -1L);
        if (viewId == 0)
        {
            scope = "all views";
            return new FilteredElementCollector(doc).OfClass(typeof(Dimension)).Cast<Dimension>().ToList();
        }

        View? view;
        if (viewId > 0)
        {
            view = doc.GetElement(new ElementId(viewId)) as View;
            if (view == null)
            {
                scope = $"view {viewId}";
                error = $"Element {viewId} is not a view.";
                return null;
            }
        }
        else
        {
            view = uidoc?.ActiveView;
            if (view == null)
            {
                scope = "active view";
                error = "No active view. Pass viewId (0 for all views), elementIds or useSelection.";
                return null;
            }
        }

        scope = $"view '{view.Name}' ({view.Id.Value})";
        return new FilteredElementCollector(doc).OfClass(typeof(Dimension)).OwnedByView(view.Id).Cast<Dimension>().ToList();
    }

    private static string? WorksharingBlock(Document doc, ElementId id)
    {
        var info = OwnershipReader.Read(doc, id);
        if (info.OwnedByOther) return $"borrowed by another user ({info.Owner}); not editable";
        if (info.Central == "updatedInCentral") return "updated in central by another user; reload latest first";
        if (info.Central == "deletedInCentral") return "deleted in central";
        return null;
    }

    private static string Sample(List<SegmentWork> changing)
    {
        var first = changing.FirstOrDefault();
        if (first == null) return string.Empty;
        var change = first.Changes.First();
        return $" For example dimension {first.Dimension.Id.Value}: {change.Field} '{change.From}' → '{change.To}'.";
    }

    private static McpToolResult Result(
        McpToolRequest request, bool success, string message, string scope, List<SegmentWork> segments, int unchangedCount,
        List<object> skipped, List<string> warnings, object? diagnostics, long durationMs)
    {
        if (segments.Count > MaxListed) warnings.Add($"Listed {MaxListed} of {segments.Count} segments.");
        return new McpToolResult
        {
            RequestId = request.RequestId,
            Success = success,
            Message = message,
            Warnings = warnings,
            Data = new
            {
                scope,
                segmentCount = segments.Count,
                unchangedCount,
                skippedCount = skipped.Count,
                segments = segments.Take(MaxListed).Select(Describe).ToList(),
                skipped = skipped.Take(MaxListed).ToList(),
                transactionDiagnostics = diagnostics
            },
            DurationMs = durationMs
        };
    }

    private static object Describe(SegmentWork work) => new
    {
        elementId = work.Dimension.Id.Value,
        viewId = work.Dimension.OwnerViewId.Value,
        segmentIndex = work.Index < 0 ? (int?)null : work.Index,
        value = work.Value,
        prefix = work.Current.Prefix,
        suffix = work.Current.Suffix,
        above = work.Current.Above,
        below = work.Current.Below,
        valueOverride = work.Current.ValueOverride,
        changes = work.Changes.Select(c => new { field = c.Field, from = c.From, to = c.To }).ToList(),
        refused = work.Refused.Count > 0 ? work.Refused : null
    };

    private static object Skip(long id, string reason) => new { elementId = id, reason };

    private static string Safe(Func<string?> read)
    {
        try { return read() ?? string.Empty; }
        catch (Exception) { return string.Empty; }
    }

    private static McpToolResult Fail(McpToolRequest request, string message) =>
        new() { RequestId = request.RequestId, Success = false, Message = message };
}
