using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.UI;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Electrical;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.Query;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools;

/// <summary>
/// Takes elements off their circuit(s) without putting them on another one. Revit deletes a circuit that loses its
/// last element, so that is refused unless allowCircuitDeletion is true.
/// </summary>
public class RemoveElementsFromCircuitTool : IRevitMcpTool
{
    public const string ToolName = "revit_remove_elements_from_circuit";
    public string Name => ToolName;
    public string Description => "Removes elements from the circuit(s) they are on, leaving them uncircuited, from current selection, explicit element IDs, or a query. Optional circuitId limits it to that circuit. A removal that would leave a circuit empty (Revit then deletes the circuit) is refused unless allowCircuitDeletion=true. Requires approval. Transaction-wrapped and reversible via Revit Undo.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Electrical;

    private readonly CircuitElementResolver _elementResolver = new();

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var documentTarget = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (documentTarget == null) return Task.FromResult(documentFailure!);
        var uidoc = ToolDocument.UiDocumentOf(uiapp, documentTarget);
        var useSelection = ToolArguments.GetBool(request.Arguments, "useSelection");
        if (useSelection && uidoc == null)
            return Task.FromResult(ToolDocument.ActiveRequired(request, "useSelection", documentTarget.Document.Title));
        var doc = documentTarget.Document;

        var onlyCircuitId = ToolArguments.GetLong(request.Arguments, "circuitId");
        if (onlyCircuitId > 0 && doc.GetElement(new ElementId(onlyCircuitId)) is not ElectricalSystem)
            return Task.FromResult(Fail(request, $"No electrical circuit found with ID {onlyCircuitId}."));
        var allowCircuitDeletion = ToolArguments.GetBool(request.Arguments, "allowCircuitDeletion");

        var elementIds = ToolArguments.GetLongArray(request.Arguments, "elementIds");
        var filtersParsed = ToolArguments.GetFiltersWithWarnings(request.Arguments);
        var category = ToolArguments.GetString(request.Arguments, "category");
        var limit = ToolArguments.GetInt(request.Arguments, "limit", 500);

        if (!useSelection && elementIds.Length == 0 && string.IsNullOrWhiteSpace(category))
            return Task.FromResult(Fail(request, "Provide useSelection=true, elementIds, or category."));

        ElementQueryOptions? queryOptions = null;
        if (!useSelection && elementIds.Length == 0)
            queryOptions = new ElementQueryOptions { Category = category, Filters = filtersParsed.Items, Limit = limit };

        var (ids, resolveError) = _elementResolver.ResolveElementIds(doc, uidoc, useSelection, elementIds, queryOptions, limit);
        if (!string.IsNullOrEmpty(resolveError))
            return Task.FromResult(Fail(request, resolveError));
        if (ids.Count == 0)
            return Task.FromResult(Fail(request, "No elements resolved."));

        // The compatibility check reports each element's current circuits (it is a load of them) and refuses
        // elements that cannot be on a circuit at all.
        var states = _elementResolver.CheckCompatibility(doc, ids)
            .Select(r => new CircuitRemovalPlanner.ElementState(
                r.ElementId, r.CurrentCircuitIds, r.IsCompatible ? null : r.IncompatibilityReason ?? "Not compatible"))
            .ToList();

        var loadCounts = new Dictionary<long, int>();
        foreach (var circuitId in states.SelectMany(s => s.CurrentCircuitIds).Distinct())
            if (doc.GetElement(new ElementId(circuitId)) is ElectricalSystem c)
                loadCounts[circuitId] = c.Elements?.Size ?? 0;

        var plan = CircuitRemovalPlanner.PlanRemoval(states, loadCounts, onlyCircuitId, allowCircuitDeletion);
        var skipped = plan.Elements.Where(e => e.Status == CircuitRemovalPlanner.Skip)
            .Select(e => new { elementId = e.ElementId, reason = e.Reason }).ToList<object>();
        var preRejected = plan.Elements.Where(e => e.Status == CircuitRemovalPlanner.Reject)
            .Select(e => (e.ElementId, e.Reason ?? "Refused")).ToList();
        var notes = plan.Elements.Where(e => e.Status == CircuitRemovalPlanner.Remove && e.Reason != null)
            .Select(e => $"Element {e.ElementId}: {e.Reason}");
        var warnings = filtersParsed.Warnings.Concat(notes).ToList();

        var toRemove = plan.Elements.Where(e => e.Status == CircuitRemovalPlanner.Remove)
            .Select(e => (new ElementId(e.ElementId), e.RemoveFromCircuitIds)).ToList();

        if (toRemove.Count == 0)
        {
            sw.Stop();
            // Everything already off its circuit is a harmless repeat, not a failure.
            var nothingRefused = preRejected.Count == 0;
            return Task.FromResult(new McpToolResult
            {
                RequestId = request.RequestId,
                Success = nothingRefused,
                Message = nothingRefused
                    ? "Nothing to remove: no element is on the circuit(s) asked for."
                    : "No elements removed: " + string.Join("; ", preRejected.Select(r => r.Item2).Distinct()),
                Data = new
                {
                    removedCount = 0,
                    skippedCount = skipped.Count,
                    rejectedCount = preRejected.Count,
                    removed = Array.Empty<object>(),
                    skippedElements = skipped,
                    rejectedElements = preRejected.Select(r => new { elementId = r.Item1, reason = r.Item2 }).ToList(),
                    deletedCircuitIds = Array.Empty<long>()
                },
                Warnings = warnings,
                DurationMs = sw.ElapsedMilliseconds
            });
        }

        var result = CircuitMutationService.RemoveFromCircuits(doc, toRemove);
        var allRejected = preRejected.Concat(result.Rejected)
            .Select(r => new { elementId = r.Item1, reason = r.Item2 }).ToList<object>();
        warnings.AddRange(result.Warnings);

        sw.Stop();
        return Task.FromResult(new McpToolResult
        {
            RequestId = request.RequestId,
            Success = result.Success,
            Message = result.Message,
            Data = new
            {
                circuitId = onlyCircuitId > 0 ? onlyCircuitId : (long?)null,
                removedCount = result.Removed.Count,
                skippedCount = skipped.Count,
                rejectedCount = allRejected.Count,
                removed = result.Removed.Select(r => new { elementId = r.Id, circuitIds = r.CircuitIds }).ToList(),
                skippedElements = skipped,
                rejectedElements = allRejected,
                deletedCircuitIds = result.DeletedCircuitIds
            },
            Warnings = warnings,
            DurationMs = sw.ElapsedMilliseconds
        });
    }

    private static McpToolResult Fail(McpToolRequest r, string msg) =>
        new() { RequestId = r.RequestId, Success = false, Message = msg };
}

/// <summary>Disconnects circuits from their panel; the circuits and their elements stay.</summary>
public class DisconnectCircuitPanelTool : IRevitMcpTool
{
    public const string ToolName = "revit_disconnect_circuit_panel";
    public string Name => ToolName;
    public string Description => "Disconnects electrical circuits from their panel (Revit's Disconnect Panel): each circuit keeps its elements but loses its panel and circuit number. Circuits with no panel are skipped. Requires approval. Transaction-wrapped and reversible via Revit Undo.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (target == null) return Task.FromResult(documentFailure!);
        var doc = target.Document;

        var circuitIds = ToolArguments.GetLongArray(request.Arguments, "circuitIds").ToList();
        if (circuitIds.Count == 0)
            return Task.FromResult(Fail(request, "circuitIds is required."));

        var circuits = new Dictionary<long, ElectricalSystem>();
        var states = circuitIds.Select(id =>
        {
            var c = doc.GetElement(new ElementId(id)) as ElectricalSystem;
            if (c != null) circuits[id] = c;
            return new CircuitRemovalPlanner.CircuitState(id, c != null,
                c == null ? null : CircuitDtoBuilder.TryGetPanel(c)?.Name);
        }).ToList();

        var plan = CircuitRemovalPlanner.PlanDisconnect(states);
        var skipped = plan.Where(p => p.Status == CircuitRemovalPlanner.Skip)
            .Select(p => new { circuitId = p.CircuitId, reason = p.Reason }).ToList<object>();
        var preRejected = plan.Where(p => p.Status == CircuitRemovalPlanner.Reject)
            .Select(p => (p.CircuitId, p.Reason ?? "Refused")).ToList();
        var toDisconnect = plan.Where(p => p.Status == CircuitRemovalPlanner.Disconnect)
            .Select(p => circuits[p.CircuitId]).ToList();

        if (toDisconnect.Count == 0)
        {
            sw.Stop();
            var nothingRefused = preRejected.Count == 0;
            return Task.FromResult(new McpToolResult
            {
                RequestId = request.RequestId,
                Success = nothingRefused,
                Message = nothingRefused
                    ? "Nothing to disconnect: no circuit asked for has a panel."
                    : "No circuits disconnected: " + string.Join("; ", preRejected.Select(r => r.Item2)),
                Data = new
                {
                    disconnectedCount = 0,
                    skippedCount = skipped.Count,
                    rejectedCount = preRejected.Count,
                    disconnected = Array.Empty<object>(),
                    skippedCircuits = skipped,
                    rejectedCircuits = preRejected.Select(r => new { circuitId = r.Item1, reason = r.Item2 }).ToList()
                },
                DurationMs = sw.ElapsedMilliseconds
            });
        }

        var result = CircuitMutationService.DisconnectPanels(doc, toDisconnect);
        var allRejected = preRejected.Concat(result.Rejected)
            .Select(r => new { circuitId = r.Item1, reason = r.Item2 }).ToList<object>();

        sw.Stop();
        return Task.FromResult(new McpToolResult
        {
            RequestId = request.RequestId,
            Success = result.Success,
            Message = result.Message,
            Data = new
            {
                disconnectedCount = result.Disconnected.Count,
                skippedCount = skipped.Count,
                rejectedCount = allRejected.Count,
                disconnected = result.Disconnected.Select(d => new
                {
                    circuitId = d.CircuitId,
                    oldPanel = d.OldPanel,
                    oldCircuitNumber = d.OldCircuitNumber
                }).ToList(),
                skippedCircuits = skipped,
                rejectedCircuits = allRejected
            },
            DurationMs = sw.ElapsedMilliseconds
        });
    }

    private static McpToolResult Fail(McpToolRequest r, string msg) =>
        new() { RequestId = r.RequestId, Success = false, Message = msg };
}
