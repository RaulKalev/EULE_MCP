using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.Transactions;
using RevitMCP.Addin.Worksets;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools.Documents;

/// <summary>Revit-side helpers shared by the create, rename and visibility workset tools.</summary>
internal static class WorksetEditSupport
{
    public static List<WorksetInfo> Infos(Document doc) =>
        WorksharingSupport.UserWorksets(doc)
            .Select(w => new WorksetInfo { Id = w.Id.IntegerValue, Name = w.Name, Owner = string.IsNullOrEmpty(w.Owner) ? null : w.Owner })
            .ToList();

    public static bool IsValidName(string name)
    {
        try { return NamingUtils.IsValidName(name); }
        catch { return WorksetEditPlanner.DefaultIsValidName(name); }
    }

    /// <summary>names[] plus a single name, in order.</summary>
    public static List<string> Names(McpToolRequest request)
    {
        var names = ToolArguments.GetStringArray(request.Arguments, "names").ToList();
        var single = ToolArguments.GetString(request.Arguments, "name");
        if (single.Trim().Length > 0) names.Insert(0, single);
        return names;
    }

    public static McpToolResult TransactionFailed(McpToolRequest request, string what, TransactionDiagnostics diagnostics) => new()
    {
        RequestId = request.RequestId,
        Success = false,
        Status = "transaction_failed",
        Message = $"{what}: {diagnostics.OriginalError}",
        Errors = diagnostics.ToErrorLines()
    };
}

// ── Create ───────────────────────────────────────────────────────────────────

internal static class CreateWorksetsExecutor
{
    public static McpToolResult Execute(UIApplication uiapp, McpToolRequest request, bool apply, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var doc = WorksharingSupport.Workshared(uiapp, request, out var failure);
        if (doc == null) return failure!;

        var names = WorksetEditSupport.Names(request);
        if (names.Count == 0) return DocumentToolSupport.Fail(request, "Pass names (the new workset names).", "validation_failed");
        if (names.Count > WorksetEditPlanner.MaxNames)
            return DocumentToolSupport.Fail(request, $"At most {WorksetEditPlanner.MaxNames} worksets per call; this one names {names.Count}.", "validation_failed");
        var visibleByDefault = ToolArguments.GetBool(request.Arguments, "visibleByDefault", true);

        var plan = WorksetEditPlanner.PlanCreate(names, WorksetEditSupport.Infos(doc), WorksetEditSupport.IsValidName);
        var refused = plan.Where(p => p.Action is WorksetEditPlanner.Invalid).ToList();
        var toCreate = plan.Where(p => p.WillCreate).ToList();

        if (!apply || refused.Count > 0 || toCreate.Count == 0)
        {
            var ready = refused.Count == 0 && toCreate.Count > 0;
            return new McpToolResult
            {
                RequestId = request.RequestId,
                Success = apply ? refused.Count == 0 : true,
                Status = apply && refused.Count > 0 ? "validation_failed" : null,
                Message = (apply ? (refused.Count > 0 ? "Nothing was created: " : "Nothing to create: ") : "Preview: ") +
                          $"{toCreate.Count} to create, {plan.Count(p => p.Action == WorksetEditPlanner.Exists)} already exist, {refused.Count} refused, {plan.Count(p => p.Action == WorksetEditPlanner.Duplicate)} duplicate.",
                Data = new
                {
                    document = doc.Title,
                    ready,
                    visibleByDefault,
                    worksets = plan.Select(p => new { name = p.Name, action = p.Action, reason = p.Reason, existingId = p.ExistingId }).ToList()
                },
                DurationMs = sw.ElapsedMilliseconds
            };
        }

        var created = new List<object>();
        var warnings = new List<string>();
        var (success, diagnostics) = RevitTransactionRunner.Run(doc, "Revit MCP - Create Worksets", () =>
        {
            var defaults = visibleByDefault ? null : WorksetDefaultVisibilitySettings.GetWorksetDefaultVisibilitySettings(doc);
            foreach (var item in toCreate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!WorksetTable.IsWorksetNameUnique(doc, item.Name))
                {
                    warnings.Add($"'{item.Name}' was skipped: Revit reports the name is not unique (another user may have just created it).");
                    continue;
                }
                var workset = Workset.Create(doc, item.Name);
                defaults?.SetWorksetVisibility(workset.Id, false);
                created.Add(new { id = workset.Id.IntegerValue, name = workset.Name });
            }
        });
        if (!success) return WorksetEditSupport.TransactionFailed(request, "No workset was created", diagnostics);

        return new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = $"Created {created.Count} workset(s) in '{doc.Title}'{(visibleByDefault ? string.Empty : ", hidden in all views by default")}. " +
                      "Other users see them after you synchronize with central.",
            Data = new
            {
                document = doc.Title,
                visibleByDefault,
                created,
                skipped = plan.Where(p => !p.WillCreate).Select(p => new { name = p.Name, action = p.Action, reason = p.Reason }).ToList()
            },
            Warnings = warnings,
            DurationMs = sw.ElapsedMilliseconds
        };
    }

    public static string? Summary(UIApplication uiapp, McpToolRequest request)
    {
        var doc = WorksharingSupport.Workshared(uiapp, request, out _);
        if (doc == null) return null;
        var plan = WorksetEditPlanner.PlanCreate(WorksetEditSupport.Names(request), WorksetEditSupport.Infos(doc), WorksetEditSupport.IsValidName);
        var names = plan.Where(p => p.WillCreate).Select(p => p.Name).ToList();
        var hidden = ToolArguments.GetBool(request.Arguments, "visibleByDefault", true) ? string.Empty : " (hidden in all views by default)";
        return $"Create {names.Count} workset(s){hidden} in '{doc.Title}': {string.Join(", ", names.Take(10))}{(names.Count > 10 ? ", …" : string.Empty)}.";
    }
}

/// <summary>revit_preview_create_worksets: what revit_create_worksets would create, skip or refuse.</summary>
public sealed class PreviewCreateWorksetsTool : IRevitMcpTool
{
    public string Name => "revit_preview_create_worksets";
    public string Description =>
        "Previews revit_create_worksets WITHOUT changing anything. Same arguments. Per name: create | exists | invalid | " +
        "duplicate; ready is false when a name is invalid (then nothing would be created).";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Worksharing;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(CreateWorksetsExecutor.Execute(uiapp, request, apply: false, cancellationToken));
}

/// <summary>revit_create_worksets: creates user worksets in a workshared document.</summary>
public sealed class CreateWorksetsTool : IRevitMcpTool, IApprovalSummaryTool
{
    public string Name => "revit_create_worksets";
    public string Description =>
        "Creates user worksets in a workshared document. names: up to 50 new workset names; a name that already exists is " +
        "skipped, an invalid one (empty, or with one of \\:{}[]|;<>?`~) refuses the call. visibleByDefault=false clears " +
        "'Visible in all views' for them (default true). One transaction, one undo; other users see them after a sync. " +
        "Requires approval; preview with revit_preview_create_worksets.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Worksharing;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(CreateWorksetsExecutor.Execute(uiapp, request, apply: true, cancellationToken));

    public string? BuildApprovalSummary(UIApplication uiapp, McpToolRequest request) => CreateWorksetsExecutor.Summary(uiapp, request);
}

// ── Rename ───────────────────────────────────────────────────────────────────

internal static class RenameWorksetsExecutor
{
    public static List<(string Workset, string NewName)> Renames(McpToolRequest request, List<string> errors)
    {
        var list = new List<(string, string)>();
        var array = DocumentToolSupport.GetObjectArray(request.Arguments, "renames", errors);
        if (array != null)
        {
            foreach (var token in array)
            {
                if (token is not JObject o) { errors.Add("Each rename is {workset, newName}."); continue; }
                list.Add(((string?)o["workset"] ?? (string?)o["id"] ?? (string?)o["name"] ?? string.Empty, (string?)o["newName"] ?? string.Empty));
            }
        }
        var single = ToolArguments.GetString(request.Arguments, "workset");
        var newName = ToolArguments.GetString(request.Arguments, "newName");
        if (single.Trim().Length > 0 || newName.Trim().Length > 0) list.Insert(0, (single, newName));
        return list;
    }

    public static McpToolResult Execute(UIApplication uiapp, McpToolRequest request, bool apply, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var doc = WorksharingSupport.Workshared(uiapp, request, out var failure);
        if (doc == null) return failure!;

        var errors = new List<string>();
        var renames = Renames(request, errors);
        if (errors.Count > 0) return DocumentToolSupport.Fail(request, string.Join(" ", errors), "validation_failed");
        if (renames.Count == 0) return DocumentToolSupport.Fail(request, "Pass renames [{workset, newName}] (or workset and newName).", "validation_failed");
        if (renames.Count > WorksetEditPlanner.MaxNames)
            return DocumentToolSupport.Fail(request, $"At most {WorksetEditPlanner.MaxNames} renames per call; this one has {renames.Count}.", "validation_failed");

        string? user = null;
        try { user = doc.Application.Username; } catch (Exception swallowed) { Swallowed.Note(swallowed); }
        var plan = WorksetEditPlanner.PlanRename(renames, WorksetEditSupport.Infos(doc), user, WorksetEditSupport.IsValidName);
        var refused = plan.Where(p => p.Refused).ToList();
        var toRename = plan.Where(p => p.WillRename).ToList();
        object Row(WorksetRenameItem p) => new { workset = p.Workset, id = p.Id, oldName = p.OldName, newName = p.NewName, action = p.Action, reason = p.Reason };

        if (!apply || refused.Count > 0 || toRename.Count == 0)
        {
            return new McpToolResult
            {
                RequestId = request.RequestId,
                Success = !apply || refused.Count == 0,
                Status = apply && refused.Count > 0 ? "validation_failed" : null,
                Message = (apply ? (refused.Count > 0 ? "Nothing was renamed: " : "Nothing to rename: ") : "Preview: ") +
                          $"{toRename.Count} to rename, {plan.Count(p => p.Action == WorksetEditPlanner.Unchanged)} unchanged, {refused.Count} refused.",
                Data = new { document = doc.Title, ready = refused.Count == 0 && toRename.Count > 0, renames = plan.Select(Row).ToList() },
                DurationMs = sw.ElapsedMilliseconds
            };
        }

        var (success, diagnostics) = RevitTransactionRunner.Run(doc, "Revit MCP - Rename Worksets", () =>
        {
            foreach (var item in toRename)
            {
                cancellationToken.ThrowIfCancellationRequested();
                WorksetTable.RenameWorkset(doc, new WorksetId((int)item.Id!.Value), item.NewName);
            }
        });
        if (!success) return WorksetEditSupport.TransactionFailed(request, "No workset was renamed", diagnostics);

        return new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = $"Renamed {toRename.Count} workset(s) in '{doc.Title}'. Other users see the new names after you synchronize with central.",
            Data = new { document = doc.Title, renamed = toRename.Count, renames = plan.Select(Row).ToList() },
            DurationMs = sw.ElapsedMilliseconds
        };
    }

    public static string? Summary(UIApplication uiapp, McpToolRequest request)
    {
        var doc = WorksharingSupport.Workshared(uiapp, request, out _);
        if (doc == null) return null;
        var renames = Renames(request, new List<string>());
        string? user = null;
        try { user = doc.Application.Username; } catch (Exception swallowed) { Swallowed.Note(swallowed); }
        var plan = WorksetEditPlanner.PlanRename(renames, WorksetEditSupport.Infos(doc), user, WorksetEditSupport.IsValidName)
            .Where(p => p.WillRename).Select(p => $"'{p.OldName}' to '{p.NewName}'").ToList();
        return $"Rename {plan.Count} workset(s) in '{doc.Title}': {string.Join(", ", plan.Take(8))}{(plan.Count > 8 ? ", …" : string.Empty)}.";
    }
}

/// <summary>revit_preview_rename_worksets: what revit_rename_worksets would rename or refuse.</summary>
public sealed class PreviewRenameWorksetsTool : IRevitMcpTool
{
    public string Name => "revit_preview_rename_worksets";
    public string Description =>
        "Previews revit_rename_worksets WITHOUT changing anything. Same arguments. Per rename: rename | unchanged | not_found | " +
        "invalid | name_taken | owned_by_other | duplicate; ready is false when any is refused (then nothing would be renamed).";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Worksharing;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(RenameWorksetsExecutor.Execute(uiapp, request, apply: false, cancellationToken));
}

/// <summary>revit_rename_worksets: renames user worksets.</summary>
public sealed class RenameWorksetsTool : IRevitMcpTool, IApprovalSummaryTool
{
    public string Name => "revit_rename_worksets";
    public string Description =>
        "Renames user worksets of a workshared document. renames: up to 50 of {workset (name or id), newName}. A workset " +
        "owned by another user, a name another workset has, or an invalid name refuses the call, and then nothing is " +
        "renamed. One transaction, one undo. Requires approval; preview with revit_preview_rename_worksets.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Worksharing;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(RenameWorksetsExecutor.Execute(uiapp, request, apply: true, cancellationToken));

    public string? BuildApprovalSummary(UIApplication uiapp, McpToolRequest request) => RenameWorksetsExecutor.Summary(uiapp, request);
}

// ── Visibility in views ──────────────────────────────────────────────────────

internal static class WorksetVisibilityExecutor
{
    private sealed class Plan
    {
        public Document Doc = null!;
        public List<Workset> Worksets = new();
        public string? Visibility;
        public bool? VisibleByDefault;
        public List<View> Views = new();
        public List<object> SkippedViews = new();
    }

    private static Plan? Build(UIApplication uiapp, McpToolRequest request, out McpToolResult? failure)
    {
        var doc = WorksharingSupport.Workshared(uiapp, request, out failure);
        if (doc == null) return null;
        var plan = new Plan { Doc = doc };
        var args = request.Arguments;

        var selectors = ToolArguments.GetStringArray(args, "worksets").ToList();
        var single = ToolArguments.GetString(args, "workset");
        if (single.Trim().Length > 0) selectors.Insert(0, single);
        if (selectors.Count == 0) { failure = DocumentToolSupport.Fail(request, "Pass worksets (names or ids).", "validation_failed"); return null; }
        foreach (var selector in selectors.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var workset = WorksharingSupport.FindWorkset(doc, selector, out var error);
            if (workset == null) { failure = DocumentToolSupport.Fail(request, error!, "validation_failed"); return null; }
            if (plan.Worksets.All(w => w.Id != workset.Id)) plan.Worksets.Add(workset);
        }

        if (args.TryGetValue("visibleByDefault", out var rawDefault) && rawDefault != null && rawDefault.ToString()!.Trim().Length > 0)
            plan.VisibleByDefault = ToolArguments.GetBool(args, "visibleByDefault");

        var viewIds = ToolArguments.GetLongArray(args, "viewIds").Distinct().ToList();
        var visibilityText = ToolArguments.GetString(args, "visibility");
        if (viewIds.Count > 0 || visibilityText.Trim().Length > 0)
        {
            plan.Visibility = WorksetEditPlanner.ParseVisibility(visibilityText);
            if (plan.Visibility == null)
            {
                failure = DocumentToolSupport.Fail(request, "visibility must be visible, hidden or useGlobalSetting (follow the workset's 'Visible in all views').", "validation_failed");
                return null;
            }
            if (viewIds.Count == 0) { failure = DocumentToolSupport.Fail(request, "Pass viewIds (views or view templates) with visibility.", "validation_failed"); return null; }
            if (viewIds.Count > 500) { failure = DocumentToolSupport.Fail(request, $"At most 500 views per call; this one names {viewIds.Count}.", "validation_failed"); return null; }

            foreach (var id in viewIds)
            {
                if (doc.GetElement(new ElementId(id)) is not View view) { plan.SkippedViews.Add(new { viewId = id, reason = "not a view" }); continue; }
                var problem = OwnershipReader.EditProblem(doc, view.Id, out _);
                if (problem != null) { plan.SkippedViews.Add(new { viewId = id, viewName = view.Name, reason = problem }); continue; }
                if (TemplateControls(doc, view) is { } template)
                {
                    plan.SkippedViews.Add(new { viewId = id, viewName = view.Name, reason = $"its view template '{template.Name}' (id {template.Id.Value}) controls workset visibility: set it on the template" });
                    continue;
                }
                plan.Views.Add(view);
            }
        }

        if (plan.Visibility == null && plan.VisibleByDefault == null)
        {
            failure = DocumentToolSupport.Fail(request, "Pass viewIds with visibility, and/or visibleByDefault.", "validation_failed");
            return null;
        }
        return plan;
    }

    /// <summary>The view template that controls the view's workset visibility, or null.</summary>
    private static View? TemplateControls(Document doc, View view)
    {
        try
        {
            if (view.IsTemplate || view.ViewTemplateId == ElementId.InvalidElementId) return null;
            if (doc.GetElement(view.ViewTemplateId) is not View template) return null;
            var parameterId = new ElementId(BuiltInParameter.VIS_GRAPHICS_WORKSETS);
            if (!template.GetTemplateParameterIds().Contains(parameterId)) return null;
            return template.GetNonControlledTemplateParameterIds().Contains(parameterId) ? null : template;
        }
        catch (Exception swallowed)
        {
            Swallowed.Note(swallowed);
            return null;
        }
    }

    private static string Current(View view, WorksetId id)
    {
        try { return view.GetWorksetVisibility(id).ToString(); }
        catch (Exception) { return "unknown"; }
    }

    private static object Describe(Plan plan) => new
    {
        document = plan.Doc.Title,
        worksets = plan.Worksets.Select(w => new { id = w.Id.IntegerValue, name = w.Name, visibleByDefault = w.IsVisibleByDefault }).ToList(),
        visibility = plan.Visibility,
        visibleByDefault = plan.VisibleByDefault,
        views = plan.Views.Take(200).Select(v => new
        {
            viewId = v.Id.Value,
            viewName = v.Name,
            isTemplate = v.IsTemplate ? true : (bool?)null,
            current = plan.Worksets.Select(w => new { workset = w.Name, visibility = Current(v, w.Id) }).ToList()
        }).ToList(),
        viewCount = plan.Views.Count,
        skippedViews = plan.SkippedViews.Take(200).ToList(),
        skippedViewCount = plan.SkippedViews.Count
    };

    public static McpToolResult Execute(UIApplication uiapp, McpToolRequest request, bool apply, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var plan = Build(uiapp, request, out var failure);
        if (plan == null) return failure!;
        var names = string.Join(", ", plan.Worksets.Select(w => $"'{w.Name}'"));
        var defaultText = plan.VisibleByDefault == null ? string.Empty : $" 'Visible in all views' {(plan.VisibleByDefault.Value ? "on" : "off")} for {names}.";

        if (!apply)
            return new McpToolResult
            {
                RequestId = request.RequestId,
                Success = true,
                Message = $"Preview: {(plan.Visibility != null ? $"{names} would be {plan.Visibility} in {plan.Views.Count} view(s), {plan.SkippedViews.Count} skipped." : string.Empty)}{defaultText}",
                Data = Describe(plan),
                DurationMs = sw.ElapsedMilliseconds
            };

        var changed = new List<long>();
        var skipped = new List<object>(plan.SkippedViews);
        var (success, diagnostics) = RevitTransactionRunner.Run(plan.Doc, "Revit MCP - Workset Visibility", () =>
        {
            if (plan.VisibleByDefault != null)
            {
                var defaults = WorksetDefaultVisibilitySettings.GetWorksetDefaultVisibilitySettings(plan.Doc);
                foreach (var workset in plan.Worksets) defaults.SetWorksetVisibility(workset.Id, plan.VisibleByDefault.Value);
            }
            if (plan.Visibility == null) return;
            var value = (WorksetVisibility)Enum.Parse(typeof(WorksetVisibility), plan.Visibility);
            foreach (var view in plan.Views)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // One sub-transaction per view: a view Revit refuses half-way is rolled back whole, never left half-changed.
                using var sub = new SubTransaction(plan.Doc);
                sub.Start();
                try
                {
                    foreach (var workset in plan.Worksets) view.SetWorksetVisibility(workset.Id, value);
                    sub.Commit();
                    changed.Add(view.Id.Value);
                }
                catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ArgumentException or Autodesk.Revit.Exceptions.InvalidOperationException)
                {
                    // A view type without workset visibility (a schedule, a sheet): reported, the others go on.
                    sub.RollBack();
                    skipped.Add(new { viewId = view.Id.Value, viewName = view.Name, reason = ex.Message });
                }
            }
        });
        if (!success) return WorksetEditSupport.TransactionFailed(request, "No workset visibility was changed", diagnostics);

        return new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = $"{(plan.Visibility != null ? $"{names} set to {plan.Visibility} in {changed.Count} view(s), {skipped.Count} skipped." : string.Empty)}{defaultText}",
            Data = new
            {
                document = plan.Doc.Title,
                worksets = plan.Worksets.Select(w => w.Name).ToList(),
                visibility = plan.Visibility,
                visibleByDefault = plan.VisibleByDefault,
                changedViews = changed.Take(500).ToList(),
                changedCount = changed.Count,
                skippedViews = skipped.Take(200).ToList(),
                skippedViewCount = skipped.Count
            },
            DurationMs = sw.ElapsedMilliseconds
        };
    }

    public static string? Summary(UIApplication uiapp, McpToolRequest request)
    {
        var plan = Build(uiapp, request, out _);
        if (plan == null) return null;
        var names = string.Join(", ", plan.Worksets.Select(w => $"'{w.Name}'"));
        var parts = new List<string>();
        if (plan.Visibility != null) parts.Add($"Set {names} to {plan.Visibility} in {plan.Views.Count} view(s)");
        if (plan.VisibleByDefault != null) parts.Add($"turn 'Visible in all views' {(plan.VisibleByDefault.Value ? "on" : "off")} for {names}");
        return $"{string.Join("; ", parts)} in '{plan.Doc.Title}'.";
    }
}

/// <summary>revit_preview_set_workset_visibility: the current and new visibility of worksets in views.</summary>
public sealed class PreviewSetWorksetVisibilityTool : IRevitMcpTool
{
    public string Name => "revit_preview_set_workset_visibility";
    public string Description =>
        "Previews revit_set_workset_visibility WITHOUT changing anything. Same arguments. Lists each view's current " +
        "visibility of the worksets and the views that would be skipped (not a view, owned by someone else, workset " +
        "visibility controlled by its view template).";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Worksharing;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(WorksetVisibilityExecutor.Execute(uiapp, request, apply: false, cancellationToken));
}

/// <summary>revit_set_workset_visibility: hides or shows worksets in views (Visibility/Graphics > Worksets).</summary>
public sealed class SetWorksetVisibilityTool : IRevitMcpTool, IApprovalSummaryTool
{
    public string Name => "revit_set_workset_visibility";
    public string Description =>
        "Hides or shows worksets in views or view templates (Visibility/Graphics > Worksets): worksets (names or ids), " +
        "viewIds, visibility = visible | hidden | useGlobalSetting. visibleByDefault=true/false sets the workset's " +
        "'Visible in all views' instead of, or as well as, the per-view setting. A view whose template controls worksets " +
        "is skipped with the template's id: set it on the template. Requires approval; preview with " +
        "revit_preview_set_workset_visibility.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Worksharing;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(WorksetVisibilityExecutor.Execute(uiapp, request, apply: true, cancellationToken));

    public string? BuildApprovalSummary(UIApplication uiapp, McpToolRequest request) => WorksetVisibilityExecutor.Summary(uiapp, request);
}
