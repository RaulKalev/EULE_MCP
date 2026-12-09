using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.Parameters;
using RevitMCP.Addin.Transactions;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools.Parameters;

/// <summary>revit_preview_delete_parameters: what revit_delete_parameters would delete, and what uses each parameter.</summary>
public sealed class PreviewDeleteParametersTool : IRevitMcpTool
{
    public string Name => "revit_preview_delete_parameters";

    public string Description =>
        "Previews revit_delete_parameters without changing the model. Same arguments. Per parameter: action (delete | " +
        "not_found | ambiguous | duplicate), method (deleteParameter | removeBinding for a shared one), binding, categories, elementsWithValue (elements whose value would be lost), " +
        "schedules and view filters that use it; ready is false when anything is refused (then nothing is deleted).";

    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Parameters;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(DeleteParametersExecutor.Execute(uiapp, request, apply: false, cancellationToken));
}

/// <summary>revit_delete_parameters. DESTRUCTIVE: always asks for manual approval.</summary>
public sealed class DeleteParametersTool : IRevitMcpTool, IApprovalSummaryTool, IApprovalRevalidatesTargets
{
    public string Name => "revit_delete_parameters";

    public string Description =>
        "DESTRUCTIVE: permanently removes project parameters like Manage > Project Parameters > Remove, with every " +
        "element's value of them. A project (non-shared) parameter is deleted, with the schedule columns and view filter " +
        "rules that use it; a shared parameter only loses its project binding (method=removeBinding), so it stays in the " +
        "project and in the families that carry it. Always " +
        "requires manual approval, which Direct Edit does not bypass. parameters: up to 50 names, shared-parameter GUIDs " +
        "or parameterElementIds (as revit_list_project_parameters gives them). An unknown or ambiguous name refuses the " +
        "call, and then nothing is deleted. Built-in and family parameters are out of scope; the shared parameter file is " +
        "never changed. One transaction, one undo. Run revit_preview_delete_parameters first and show its list.";

    public ToolPermission Permission => ToolPermission.DestructiveRequiresManualApproval;
    public ToolCategory Category => ToolCategory.Parameters;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(DeleteParametersExecutor.Execute(uiapp, request, apply: true, cancellationToken));

    public string? BuildApprovalSummary(UIApplication uiapp, McpToolRequest request) => DeleteParametersExecutor.Summary(uiapp, request);
}

internal static class DeleteParametersExecutor
{
    private sealed class Usage
    {
        public int ElementsWithValue;
        public int ElementsScanned;
        public List<object> Schedules = new();
        public List<object> Filters = new();
    }

    private sealed class Planned
    {
        public Document Doc = null!;
        public List<BindingRow> Bindings = new();
        public List<ParameterDeleteItem> Items = new();
        public Dictionary<ParameterDeleteItem, BindingRow> Rows = new();
    }

    private static Planned? Build(UIApplication uiapp, McpToolRequest request, out McpToolResult? failure)
    {
        var target = ToolDocument.Resolve(uiapp, request, out failure);
        if (target == null) return null;
        var doc = target.Document;
        if (doc.IsFamilyDocument)
        {
            failure = Fail(request, "This is a family document: family parameters are edited with revit_edit_model_family_parameters or revit_edit_detail_family.");
            return null;
        }

        var selectors = ToolArguments.GetStringArray(request.Arguments, "parameters").ToList();
        var single = ToolArguments.GetString(request.Arguments, "parameter");
        if (single.Trim().Length > 0) selectors.Insert(0, single);
        if (selectors.Count == 0) { failure = Fail(request, "Pass parameters: names, GUIDs or parameterElementIds of project parameters."); return null; }
        if (selectors.Count > ParameterDeletePlanner.MaxParameters)
        {
            failure = Fail(request, $"At most {ParameterDeletePlanner.MaxParameters} parameters per call; this one names {selectors.Count}.");
            return null;
        }

        var planned = new Planned { Doc = doc, Bindings = ParameterBindingReader.Read(doc) };
        var deletable = planned.Bindings.Select(b => new DeletableParameter
        {
            Name = b.Name, Guid = b.Guid, ParameterElementId = b.ParameterElementId, IsShared = b.IsShared
        }).ToList();
        planned.Items = ParameterDeletePlanner.Plan(selectors, deletable);
        foreach (var item in planned.Items.Where(i => i.Target != null))
            planned.Rows[item] = planned.Bindings[deletable.IndexOf(item.Target!)];
        return planned;
    }

    /// <summary>Elements of the bound categories with a value, and the schedules and view filters that use the parameter.</summary>
    private static Usage UsageOf(Document doc, BindingRow row, CancellationToken cancellationToken)
    {
        var usage = new Usage();
        var categoryIds = new List<ElementId>();
        try
        {
            foreach (Category category in row.Binding.Categories) categoryIds.Add(category.Id);
        }
        catch (Exception swallowed) { Swallowed.Note(swallowed); }

        if (categoryIds.Count > 0)
        {
            var collector = new FilteredElementCollector(doc).WherePasses(new ElementMulticategoryFilter(categoryIds));
            collector = row.IsInstance ? collector.WhereElementIsNotElementType() : collector.WhereElementIsElementType();
            foreach (var element in collector)
            {
                cancellationToken.ThrowIfCancellationRequested();
                usage.ElementsScanned++;
                try
                {
                    var parameter = element.get_Parameter(row.Definition);
                    if (parameter == null || !parameter.HasValue) continue;
                    if (parameter.StorageType == StorageType.String && string.IsNullOrEmpty(parameter.AsString())) continue;
                    usage.ElementsWithValue++;
                }
                catch (Exception swallowed) { Swallowed.Note(swallowed); }
            }
        }

        if (row.ParameterElementId is long parameterElementId)
        {
            var id = new ElementId(parameterElementId);
            foreach (var schedule in new FilteredElementCollector(doc).OfClass(typeof(ViewSchedule)).Cast<ViewSchedule>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var definition = schedule.Definition;
                    for (var i = 0; i < definition.GetFieldCount(); i++)
                    {
                        if (definition.GetField(i).ParameterId != id) continue;
                        usage.Schedules.Add(new { id = schedule.Id.Value, name = schedule.Name, isTemplate = schedule.IsTemplate ? true : (bool?)null });
                        break;
                    }
                }
                catch (Exception swallowed) { Swallowed.Note(swallowed); }
            }
            foreach (var filter in new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)).Cast<ParameterFilterElement>())
            {
                try
                {
                    if (filter.GetElementFilterParameters().Contains(id))
                        usage.Filters.Add(new { id = filter.Id.Value, name = filter.Name });
                }
                catch (Exception swallowed) { Swallowed.Note(swallowed); }
            }
        }
        return usage;
    }

    public static McpToolResult Execute(UIApplication uiapp, McpToolRequest request, bool apply, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var planned = Build(uiapp, request, out var failure);
        if (planned == null) return failure!;
        var doc = planned.Doc;
        var ready = ParameterDeletePlanner.Ready(planned.Items);
        var usages = planned.Items.Where(i => i.WillDelete).ToDictionary(i => i, i => UsageOf(doc, planned.Rows[i], cancellationToken));

        object Row(ParameterDeleteItem item)
        {
            planned.Rows.TryGetValue(item, out var row);
            usages.TryGetValue(item, out var usage);
            return new
            {
                selector = item.Selector,
                action = item.Action,
                reason = item.Reason,
                name = row?.Name,
                parameterElementId = row?.ParameterElementId,
                guid = row?.Guid,
                isShared = row?.IsShared,
                binding = row == null ? null : row.IsInstance ? "instance" : "type",
                method = row == null ? null : MethodOf(row),
                categories = row?.Categories,
                elementsWithValue = usage?.ElementsWithValue,
                elementsScanned = usage?.ElementsScanned,
                schedules = usage?.Schedules,
                viewFilters = usage?.Filters,
                matches = item.Matches.Count > 0
                    ? item.Matches.Select(m => new { name = m.Name, guid = m.Guid, parameterElementId = m.ParameterElementId }).ToList()
                    : null
            };
        }

        if (!apply || !ready)
        {
            var toDelete = planned.Items.Count(i => i.WillDelete);
            var refused = planned.Items.Count(i => i.Refused);
            return new McpToolResult
            {
                RequestId = request.RequestId,
                Success = !apply,
                Status = apply ? "validation_failed" : null,
                Message = (apply ? "Nothing was deleted: " : "Preview: ") +
                          $"{toDelete} parameter(s) to delete, {refused} refused" +
                          (usages.Count > 0 ? $"; values on {usages.Values.Sum(u => u.ElementsWithValue)} element(s) would be lost." : "."),
                Data = new { documentTitle = doc.Title, ready, parameters = planned.Items.Select(Row).ToList() },
                DurationMs = sw.ElapsedMilliseconds
            };
        }

        var deleted = new List<string>();
        var deletedElementCount = 0;
        var (success, diagnostics) = RevitTransactionRunner.Run(doc, "Revit MCP - Delete Parameters", () =>
        {
            foreach (var item in planned.Items.Where(i => i.WillDelete))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = planned.Rows[item];
                // A shared parameter loses only its project binding, as Manage > Project Parameters > Remove does: deleting
                // its SharedParameterElement would purge it from the whole project, families that carry it included.
                if (!row.IsShared && row.ParameterElementId is long elementId)
                {
                    var removed = doc.Delete(new ElementId(elementId));
                    deletedElementCount += removed?.Count ?? 0;
                }
                else if (!doc.ParameterBindings.Remove(row.Definition))
                {
                    throw new InvalidOperationException($"Revit refused to remove the binding of '{row.Name}'.");
                }
                deleted.Add(row.Name);
            }
        });
        if (!success)
            return new McpToolResult
            {
                RequestId = request.RequestId,
                Success = false,
                Status = "transaction_failed",
                Message = $"No parameter was deleted: {diagnostics.OriginalError}",
                Errors = diagnostics.ToErrorLines()
            };

        return new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = $"Deleted {deleted.Count} project parameter(s) from '{doc.Title}': {string.Join(", ", deleted)}. " +
                      $"Values on {usages.Values.Sum(u => u.ElementsWithValue)} element(s) are gone; Undo in Revit restores them.",
            Data = new
            {
                documentTitle = doc.Title,
                deleted,
                deletedElementCount,
                parameters = planned.Items.Select(Row).ToList()
            },
            DurationMs = sw.ElapsedMilliseconds
        };
    }

    public static string? Summary(UIApplication uiapp, McpToolRequest request)
    {
        var planned = Build(uiapp, request, out _);
        if (planned == null) return null;
        var items = planned.Items.Where(i => i.WillDelete).ToList();
        var usages = items.Select(i => UsageOf(planned.Doc, planned.Rows[i], CancellationToken.None)).ToList();
        var names = string.Join(", ", items.Select(i => $"'{planned.Rows[i].Name}'").Take(10)) + (items.Count > 10 ? ", …" : string.Empty);
        var refused = ParameterDeletePlanner.Ready(planned.Items) ? string.Empty : " The request is refused as it stands: nothing would be deleted.";
        return $"DESTRUCTIVE: Delete {items.Count} project parameter(s) from '{planned.Doc.Title}': {names}. " +
               $"Values on {usages.Sum(u => u.ElementsWithValue)} element(s) are lost; used in {usages.Sum(u => u.Schedules.Count)} schedule(s) " +
               $"and {usages.Sum(u => u.Filters.Count)} view filter(s).{refused} Manual approval required.";
    }

    /// <summary>removeBinding for a shared parameter (it stays in the project and its families), deleteParameter otherwise.</summary>
    private static string MethodOf(BindingRow row) => row.IsShared || row.ParameterElementId == null ? "removeBinding" : "deleteParameter";

    private static McpToolResult Fail(McpToolRequest request, string message) => new()
    {
        RequestId = request.RequestId,
        Success = false,
        Status = "validation_failed",
        Message = message
    };
}
