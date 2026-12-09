using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.Tools.ViewFilters;
using RevitMCP.Addin.Tools.ViewTemplates;
using RevitMCP.Addin.ViewTemplates;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools.Viewports;

/// <summary>revit_preview_set_view_category_visibility: what revit_set_view_category_visibility would change.</summary>
public sealed class PreviewSetViewCategoryVisibilityTool : IRevitMcpTool
{
    public string Name => "revit_preview_set_view_category_visibility";
    public string Description =>
        "Previews revit_set_view_category_visibility without changing the model. Same arguments, plus dryRun (default true: " +
        "the changes run in a transaction that is rolled back). Per view: template, action (edit | unchanged), changes " +
        "[{field, name, from, to}]; ready and problems.";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Views;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(ViewCategoryVisibilityExecutor.Execute(uiapp, request, apply: false));
}

/// <summary>revit_set_view_category_visibility: shows or hides categories in views (V/G, per view).</summary>
public sealed class SetViewCategoryVisibilityTool : IRevitMcpTool, IApprovalSummaryTool
{
    public string Name => "revit_set_view_category_visibility";
    public string Description =>
        "Shows or hides categories and subcategories in views. Requires approval. views [{view (name or id), " +
        "hideCategories? / showCategories? (category names, ids, OST_ names or 'Parent: Sub')}]. A view whose template " +
        "controls that kind of category's visibility is refused; change the template with revit_set_view_templates. One " +
        "transaction, one undo; any problem leaves the document unchanged. Run revit_preview_set_view_category_visibility first.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Views;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(ViewCategoryVisibilityExecutor.Execute(uiapp, request, apply: true));

    public string? BuildApprovalSummary(UIApplication uiapp, McpToolRequest request)
    {
        var errors = new List<string>();
        var edits = ViewTemplateRequestParser.ReadViewVisibilityEdits(request.Arguments, "views", errors);
        var document = ToolArguments.GetString(request.Arguments, "document").Trim();
        var list = string.Join("; ", edits.Take(6).Select(e =>
        {
            var parts = new List<string>();
            if (e.HideCategories.Count > 0) parts.Add($"hide {string.Join(", ", e.HideCategories.Take(4))}{(e.HideCategories.Count > 4 ? ", …" : string.Empty)}");
            if (e.ShowCategories.Count > 0) parts.Add($"show {string.Join(", ", e.ShowCategories.Take(4))}{(e.ShowCategories.Count > 4 ? ", …" : string.Empty)}");
            return $"'{e.View}': {string.Join(", ", parts)}";
        }));
        return $"Change category visibility in {edits.Count} view(s) of {(document.Length > 0 ? $"'{document}'" : "the active document")}: " +
               $"{list}{(edits.Count > 6 ? "; …" : string.Empty)}." + (errors.Count > 0 ? $" The request has {errors.Count} invalid item(s)." : string.Empty);
    }
}

internal static class ViewCategoryVisibilityExecutor
{
    private sealed class Planned
    {
        public ViewCategoryVisibilityEdit Edit { get; set; } = new();
        public View? View { get; set; }
        public ViewCategoryVisibilityState? State { get; set; }
        public ViewCategoryVisibilityPlan? Plan { get; set; }
    }

    public static McpToolResult Execute(UIApplication uiapp, McpToolRequest request, bool apply)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var failure);
        if (target == null) return failure!;
        var doc = target.Document;

        var problems = new List<string>();
        var edits = ViewTemplateRequestParser.ReadViewVisibilityEdits(request.Arguments, "views", problems);
        if (edits.Count == 0 && problems.Count == 0)
            problems.Add("Provide 'views': an array of {view, hideCategories?, showCategories?}.");

        var views = ViewFilterModel.Views(doc).Where(v => !v.IsTemplate).ToList();
        var seen = new Dictionary<long, string>();
        var planned = new List<Planned>();
        foreach (var edit in edits)
        {
            var item = new Planned { Edit = edit };
            planned.Add(item);
            item.View = ViewFilterModel.FindView(edit.View, views, edit.Source, out var issue);
            if (item.View == null)
            {
                var isTemplate = ViewTemplateModel.Templates(doc).Any(t =>
                    string.Equals(t.Name, edit.View, StringComparison.OrdinalIgnoreCase) || t.Id.Value.ToString() == edit.View);
                problems.Add(isTemplate
                    ? $"{edit.Source}: '{edit.View}' is a view template; change it with revit_set_view_templates hideCategories/showCategories."
                    : $"{edit.Source}: {issue?.Reason ?? $"no view '{edit.View}'."}");
                continue;
            }
            if (seen.TryGetValue(item.View.Id.Value, out var earlier))
            {
                problems.Add($"{edit.Source}: '{edit.View}' is the same view as {earlier}; put all its changes in one item.");
                continue;
            }
            seen[item.View.Id.Value] = edit.Source;

            item.State = ReadState(doc, item.View);
            item.Plan = ViewCategoryVisibilityPlanner.Plan(edit, item.State);
            problems.AddRange(item.Plan.Problems);
        }

        var toChange = planned.Where(p => p.Plan is { Action: "edit" }).ToList();
        var dryRun = !apply && ToolArguments.GetBool(request.Arguments, "dryRun", true);
        var refused = new List<string>();
        if ((apply || dryRun) && problems.Count == 0 && toChange.Count > 0)
        {
            try
            {
                using var tx = new Transaction(doc, "Revit MCP - View category visibility");
                tx.Start();
                foreach (var item in toChange)
                {
                    try
                    {
                        foreach (var id in item.Plan!.Hide) item.View!.SetCategoryHidden(new ElementId(id), true);
                        foreach (var id in item.Plan.Show) item.View!.SetCategoryHidden(new ElementId(id), false);
                    }
                    catch (Exception ex)
                    {
                        refused.Add($"{item.Edit.Source} ('{item.View!.Name}'): Revit refused the change ({ex.Message}).");
                        break;
                    }
                }
                if (apply && refused.Count == 0) TransactionCommitGuard.CommitOrThrow(tx);
                else tx.RollBack();
            }
            catch (Exception ex)
            {
                refused.Add($"Changing category visibility failed: {ex.Message}");
            }
        }

        object Describe(Planned p) => new
        {
            source = p.Edit.Source,
            view = p.View == null ? null : new { id = p.View.Id.Value, name = p.View.Name, viewType = p.View.ViewType.ToString() },
            template = p.State?.TemplateName,
            templateControls = p.State?.TemplateControls.Keys.ToList(),
            action = p.Plan?.Action ?? "invalid",
            changes = p.Plan == null ? null : ViewTemplateModel.Describe(p.Plan.Changes)
        };

        sw.Stop();
        if (!apply)
        {
            problems.AddRange(refused);
            return new McpToolResult
            {
                RequestId = request.RequestId,
                Success = true,
                Message = problems.Count == 0
                    ? $"Preview: {toChange.Count} view(s) to change, {planned.Count - toChange.Count} unchanged in '{doc.Title}'."
                    : $"Preview: {problems.Count} problem(s) to fix before changing category visibility.",
                Data = new
                {
                    ready = problems.Count == 0,
                    problems,
                    document = doc.Title,
                    trialRun = dryRun && toChange.Count > 0,
                    views = planned.Select(Describe).ToList()
                },
                DurationMs = sw.ElapsedMilliseconds
            };
        }

        if (problems.Count > 0)
            return ViewTemplateModel.Fail(request, $"Nothing was changed: {problems.Count} problem(s). {string.Join(" ", problems.Take(3))}", "invalid_arguments")
                .WithErrors(problems, sw);
        if (refused.Count > 0)
            return ViewTemplateModel.Fail(request, $"Nothing was changed: {refused[0]}", "transaction_failed").WithErrors(refused, sw);

        return new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = $"Category visibility changed in {toChange.Count} view(s), {planned.Count - toChange.Count} unchanged in '{doc.Title}'.",
            Data = new { document = doc.Title, changed = toChange.Count, views = planned.Select(Describe).ToList() },
            DurationMs = sw.ElapsedMilliseconds
        };
    }

    private static McpToolResult WithErrors(this McpToolResult result, List<string> errors, Stopwatch sw)
    {
        result.Errors = errors;
        result.DurationMs = sw.ElapsedMilliseconds;
        return result;
    }

    /// <summary>The view's categories (via the template tools' reader) and what its template controls.</summary>
    private static ViewCategoryVisibilityState ReadState(Document doc, View view)
    {
        var read = ViewTemplateModel.ReadState(view, null, 0, includeCategories: true);
        var state = new ViewCategoryVisibilityState
        {
            Id = view.Id.Value,
            Name = view.Name,
            ViewType = view.ViewType.ToString(),
            Categories = read.Categories
        };

        var template = ViewFilterModel.TemplateOf(view);
        if (template == null) return state;
        state.TemplateName = template.Name;
        try
        {
            var controlled = template.GetTemplateParameterIds().Select(i => i.Value).ToHashSet();
            foreach (var id in template.GetNonControlledTemplateParameterIds()) controlled.Remove(id.Value);
            foreach (var pair in ViewTemplatePlanner.CategoryKindParameters)
            {
                var builtIn = (BuiltInParameter)Enum.Parse(typeof(BuiltInParameter), pair.Value);
                if (!controlled.Contains((long)builtIn)) continue;
                var name = template.get_Parameter(builtIn)?.Definition?.Name ?? pair.Value;
                state.TemplateControls[pair.Key] = name;
            }
        }
        catch (Exception)
        {
            // Unknown: let Revit decide when the change is tried.
        }
        return state;
    }
}
