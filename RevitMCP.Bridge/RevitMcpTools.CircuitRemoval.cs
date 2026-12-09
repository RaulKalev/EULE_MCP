using System.ComponentModel;
using ModelContextProtocol.Server;

namespace RevitMCP.Bridge;

/// <summary>Taking devices off circuits and circuits off panels (docs/circuit-removal.md).</summary>
internal sealed partial class RevitMcpTools
{
    [McpServerTool(Name = "revit_remove_elements_from_circuit"),
     Description("Removes elements from the circuit(s) they are on and leaves them uncircuited (to put them on another circuit, use revit_move_elements_between_circuits). Requires approval. Source: useSelection, elementIds, or category+filters. Optional circuitId removes only that membership. Elements already off the circuit are skipped, so a repeat is harmless. A circuit that loses its last element is removed by Revit: such a removal is refused unless allowCircuitDeletion=true, and circuits that went are returned in the result.")]
    public async Task<string> RemoveElementsFromCircuit(
        [Description("If true, use current Revit selection")] bool useSelection = false,
        [Description("Explicit element IDs to remove")] long[]? elementIds = null,
        [Description("Category name for query")] string? category = null,
        [Description(FiltersDescription)] string? filters = null,
        [Description("Only remove the elements from this circuit (0 = every circuit each element is on)")] long circuitId = 0,
        [Description("Allow taking the last element off a circuit; Revit then removes the circuit itself. Default false.")] bool allowCircuitDeletion = false,
        [Description("Max elements (default 500)")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(filters, "filters", out var parsedFilters, out var filtersError))
            return FormatBridgeError(filtersError!);

        var args = new Dictionary<string, object?>
        {
            ["useSelection"] = useSelection,
            ["elementIds"] = elementIds ?? [],
            ["category"] = category ?? string.Empty,
            ["filters"] = parsedFilters,
            ["circuitId"] = circuitId,
            ["allowCircuitDeletion"] = allowCircuitDeletion,
            ["limit"] = limit,
            ["document"] = document ?? string.Empty
        };
        var result = await pipeClient.SendAsync("revit_remove_elements_from_circuit", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_disconnect_circuit_panel"),
     Description("Disconnects electrical circuits from their panel (Revit's Disconnect Panel). Each circuit keeps its elements but loses its panel and circuit number; the result lists the old panel and number per circuit. Circuits with no panel are skipped. Requires approval. To move a circuit to another panel instead, use revit_reassign_circuit_panel.")]
    public async Task<string> DisconnectCircuitPanel(
        [Description("Circuit element IDs to disconnect")] long[] circuitIds,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["circuitIds"] = circuitIds ?? [],
            ["document"] = document ?? string.Empty
        };
        var result = await pipeClient.SendAsync("revit_disconnect_circuit_panel", args, cancellationToken);
        return FormatResult(result);
    }
}
