using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMCP.Addin.Documentation.Viewports;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.Services;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools.Viewports;

/// <summary>Viewport and per-view visibility tools. App.OnStartup calls <see cref="Register"/> once.</summary>
public static class ViewportToolRegistration
{
    public static void Register(ExternalEventHandler handler)
    {
        handler.RegisterTool(new ListViewportTypesTool());
        handler.RegisterTool(new PreviewSetViewportsTool());
        handler.RegisterTool(new SetViewportsTool());
        handler.RegisterTool(new PreviewSetViewCategoryVisibilityTool());
        handler.RegisterTool(new SetViewCategoryVisibilityTool());
    }
}

/// <summary>revit_list_viewport_types: the viewport types and how many viewports use each.</summary>
public sealed class ListViewportTypesTool : IRevitMcpTool
{
    public string Name => "revit_list_viewport_types";
    public string Description =>
        "Lists the viewport types with id, name and how many viewports use each. Use the name or id as type in " +
        "revit_set_viewports or viewportType in revit_place_views_on_sheets.";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Sheets;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var failure);
        if (target == null) return Task.FromResult(failure!);
        var doc = target.Document;

        var usage = new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>()
            .GroupBy(v => v.GetTypeId().Value).ToDictionary(g => g.Key, g => g.Count());
        var types = ViewportService.Types(doc).Select(t => new
        {
            id = t.Id.Value,
            name = t.Name,
            viewports = usage.TryGetValue(t.Id.Value, out var n) ? n : 0
        }).ToList();

        sw.Stop();
        return Task.FromResult(new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = $"{types.Count} viewport type(s) in '{doc.Title}'.",
            Data = new { document = doc.Title, count = types.Count, types },
            DurationMs = sw.ElapsedMilliseconds
        });
    }
}

/// <summary>revit_preview_set_viewports: what revit_set_viewports would do.</summary>
public sealed class PreviewSetViewportsTool : IRevitMcpTool
{
    public string Name => "revit_preview_set_viewports";
    public string Description =>
        "Previews revit_set_viewports without changing the model. Same arguments, plus dryRun (default true: the changes " +
        "run in a transaction that is rolled back). Per viewport: sheet, view, centre and type from/to; ready and problems.";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Sheets;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(ViewportExecutor.Execute(uiapp, request, apply: false));
}

/// <summary>revit_set_viewports: moves, retypes and lines up viewports.</summary>
public sealed class SetViewportsTool : IRevitMcpTool, IApprovalSummaryTool
{
    public string Name => "revit_set_viewports";
    public string Description =>
        "Moves viewports on their sheets, changes their type and lines them up with a reference viewport on another sheet. " +
        "Requires approval. viewports [{viewport (viewport id or placed view id), xMm?/yMm? (box centre, sheet mm), " +
        "dxMm?/dyMm?, type? (name or id), alignTo? (reference viewport or placed view id), alignBy? (model | boxCenter)}] " +
        "or a list of ids with top-level alignTo/alignBy/type. One transaction, one undo; any problem leaves the document " +
        "unchanged. Run revit_preview_set_viewports first.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Sheets;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(ViewportExecutor.Execute(uiapp, request, apply: true));

    public string? BuildApprovalSummary(UIApplication uiapp, McpToolRequest request)
    {
        var errors = new List<string>();
        var edits = ViewportRequestParser.ReadEdits(request.Arguments, errors);
        return ViewportApprovalText.ForSet(edits, errors.Count, ToolArguments.GetString(request.Arguments, "document").Trim());
    }
}

internal static class ViewportExecutor
{
    private sealed class Planned
    {
        public ViewportEdit Edit { get; set; } = new();
        public Viewport? Viewport { get; set; }
        public Viewport? Reference { get; set; }
        public ElementType? NewType { get; set; }
        public (double X, double Y) From { get; set; }
        public (double X, double Y)? To { get; set; }
    }

    public static McpToolResult Execute(UIApplication uiapp, McpToolRequest request, bool apply)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var failure);
        if (target == null) return failure!;
        var doc = target.Document;

        var problems = new List<string>();
        var warnings = new List<string>();
        var edits = ViewportRequestParser.ReadEdits(request.Arguments, problems);

        var planned = new List<Planned>();
        var seenViewports = new Dictionary<long, string>();
        foreach (var edit in edits)
        {
            var item = new Planned { Edit = edit };
            planned.Add(item);
            item.Viewport = ViewportService.Find(doc, edit.Viewport, out var problem);
            if (item.Viewport == null) { problems.Add($"{edit.Source}: {problem}"); continue; }
            if (seenViewports.TryGetValue(item.Viewport.Id.Value, out var earlier))
            {
                problems.Add($"{edit.Source}: {edit.Viewport} is the same viewport as {earlier}; put all its changes in one item.");
                continue;
            }
            seenViewports[item.Viewport.Id.Value] = edit.Source;
            item.From = ViewportService.CenterMm(item.Viewport);

            if (edit.Type != null)
            {
                item.NewType = ViewportService.FindType(doc, edit.Type, item.Viewport, out var typeProblem);
                if (item.NewType == null) problems.Add($"{edit.Source}: {typeProblem}");
            }

            var start = item.From;
            if (edit.AlignTo != null)
            {
                item.Reference = ViewportService.Find(doc, edit.AlignTo.Value, out var referenceProblem);
                if (item.Reference == null) { problems.Add($"{edit.Source}.alignTo: {referenceProblem}"); continue; }
                if (item.Reference.Id == item.Viewport.Id) { problems.Add($"{edit.Source}: a viewport cannot be lined up with itself."); continue; }
                if (item.Reference.SheetId == item.Viewport.SheetId)
                    warnings.Add($"{edit.Source}: the reference is on the same sheet; lining up there puts one view over the other.");
                var aligned = ViewportService.AlignedCenter(doc, item.Viewport, item.Reference, edit.AlignBy, edit.Source, warnings, out var alignProblem);
                if (aligned == null) { problems.Add(alignProblem!); continue; }
                start = aligned.Value;
            }
            if (edit.Moves) item.To = ViewportRequestParser.Target(edit, start);
        }

        // A reference that is itself moved in this call: the others line up with where it was, so say so.
        var moved = planned.Where(p => p.Viewport != null && p.To != null).Select(p => p.Viewport!.Id.Value).ToHashSet();
        foreach (var item in planned.Where(p => p.Reference != null && moved.Contains(p.Reference.Id.Value)))
            warnings.Add($"{item.Edit.Source}: its reference viewport is moved in the same call; it lines up with the reference's current position.");

        var toChange = planned.Where(p => p.Viewport != null && (p.To != null || p.NewType != null)).ToList();
        var dryRun = !apply && ToolArguments.GetBool(request.Arguments, "dryRun", true);
        var refused = new List<string>();
        var actual = new Dictionary<long, (double X, double Y)>();
        if ((apply || dryRun) && problems.Count == 0 && toChange.Count > 0)
        {
            try
            {
                using var tx = new Transaction(doc, "Revit MCP - Set viewports");
                tx.Start();
                foreach (var item in toChange)
                {
                    try
                    {
                        if (item.NewType != null && item.NewType.Id != item.Viewport!.GetTypeId())
                            item.Viewport.ChangeTypeId(item.NewType.Id);
                        if (item.To != null) item.Viewport!.SetBoxCenter(ViewportService.ToSheet(item.To.Value));
                    }
                    catch (Exception ex)
                    {
                        refused.Add($"{item.Edit.Source} (viewport {item.Viewport!.Id.Value}): Revit refused the change ({ex.Message}).");
                        break;
                    }
                }
                if (refused.Count == 0)
                {
                    doc.Regenerate();
                    foreach (var item in toChange) actual[item.Viewport!.Id.Value] = ViewportService.CenterMm(item.Viewport);
                }
                if (apply && refused.Count == 0) TransactionCommitGuard.CommitOrThrow(tx);
                else tx.RollBack();
            }
            catch (Exception ex)
            {
                refused.Add($"Changing the viewports failed: {ex.Message}");
            }
        }

        object Describe(Planned p)
        {
            if (p.Viewport == null) return new { source = p.Edit.Source, viewport = p.Edit.Viewport, action = "invalid" };
            var view = doc.GetElement(p.Viewport.ViewId) as View;
            var currentType = ViewportService.TypeName(doc, p.Viewport);
            return new
            {
                source = p.Edit.Source,
                viewportId = p.Viewport.Id.Value,
                view = view == null ? null : new { id = view.Id.Value, name = view.Name, scale = SafeScale(view) },
                sheet = ViewportService.SheetLabel(doc, p.Viewport),
                action = p.To != null || p.NewType != null ? "edit" : "unchanged",
                alignTo = p.Reference == null ? null : new
                {
                    viewportId = p.Reference.Id.Value,
                    sheet = ViewportService.SheetLabel(doc, p.Reference),
                    alignBy = p.Edit.AlignBy
                },
                centerFrom = ViewportService.Mm(p.From),
                centerTo = p.To == null ? null : ViewportService.Mm(p.To.Value),
                centerAfter = actual.TryGetValue(p.Viewport.Id.Value, out var after) ? ViewportService.Mm(after) : null,
                typeFrom = p.NewType == null ? null : currentType,
                typeTo = p.NewType?.Name
            };
        }

        sw.Stop();
        if (!apply)
        {
            problems.AddRange(refused);
            return new McpToolResult
            {
                RequestId = request.RequestId,
                Success = true,
                Message = problems.Count == 0
                    ? $"Preview: {toChange.Count} viewport(s) to change, {planned.Count - toChange.Count} unchanged in '{doc.Title}'."
                    : $"Preview: {problems.Count} problem(s) to fix before changing viewports.",
                Data = new
                {
                    ready = problems.Count == 0,
                    problems,
                    document = doc.Title,
                    trialRun = dryRun && toChange.Count > 0,
                    viewports = planned.Select(Describe).ToList()
                },
                Warnings = warnings,
                DurationMs = sw.ElapsedMilliseconds
            };
        }

        if (problems.Count > 0)
            return Fail(request, "invalid_arguments", $"Nothing was changed: {problems.Count} problem(s). {string.Join(" ", problems.Take(3))}", problems, warnings, sw);
        if (refused.Count > 0)
            return Fail(request, "transaction_failed", $"Nothing was changed: {refused[0]}", refused, warnings, sw);

        return new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = $"{toChange.Count} viewport(s) changed, {planned.Count - toChange.Count} unchanged in '{doc.Title}'.",
            Data = new { document = doc.Title, changed = toChange.Count, viewports = planned.Select(Describe).ToList() },
            Warnings = warnings,
            DurationMs = sw.ElapsedMilliseconds
        };
    }

    private static int SafeScale(View view)
    {
        try { return view.Scale; }
        catch (Exception) { return 0; }
    }

    private static McpToolResult Fail(McpToolRequest request, string status, string message, List<string> errors, List<string> warnings, Stopwatch sw) => new()
    {
        RequestId = request.RequestId,
        Success = false,
        Status = status,
        Message = message,
        Errors = errors,
        Warnings = warnings,
        DurationMs = sw.ElapsedMilliseconds
    };
}
