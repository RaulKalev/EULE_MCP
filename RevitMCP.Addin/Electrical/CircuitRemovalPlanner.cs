namespace RevitMCP.Addin.Electrical;

/// <summary>
/// Decides what <c>revit_remove_elements_from_circuit</c> and <c>revit_disconnect_circuit_panel</c> do before any
/// transaction starts: which (element, circuit) pairs to break, which are already done (a repeat call is harmless),
/// and which are refused. Revit deletes a circuit that loses its last element, so a removal that would empty a
/// circuit is refused unless the caller passes allowCircuitDeletion. Pure: no Revit types, unit tested.
/// </summary>
public static class CircuitRemovalPlanner
{
    /// <summary>One element as the add-in read it: the circuits it is a load of, or why it cannot be on one.</summary>
    public sealed record ElementState(long ElementId, IReadOnlyList<long> CurrentCircuitIds, string? IneligibleReason = null);

    public sealed record ElementPlan(
        long ElementId,
        string Status,
        List<long> RemoveFromCircuitIds,
        string? Reason);

    public sealed record RefusedPair(long ElementId, long CircuitId, string Reason);

    public sealed record RemovalPlan(
        List<ElementPlan> Elements,
        List<long> CircuitsEmptied,
        List<RefusedPair> RefusedPairs)
    {
        public int RemoveCount => Elements.Count(e => e.Status == Remove);
        public int SkipCount => Elements.Count(e => e.Status == Skip);
        public int RejectCount => Elements.Count(e => e.Status == Reject);
    }

    public const string Remove = "remove";
    public const string Skip = "skip";
    public const string Reject = "reject";
    public const string Disconnect = "disconnect";

    /// <param name="elements">The resolved elements, in request order (duplicates are dropped).</param>
    /// <param name="circuitLoadCounts">Load count of every circuit any element is on (circuit id → loads).</param>
    /// <param name="onlyCircuitId">When &gt; 0, only membership of this circuit is removed.</param>
    /// <param name="allowCircuitDeletion">Allow a removal that leaves a circuit with no loads (Revit then deletes it).</param>
    public static RemovalPlan PlanRemoval(
        IEnumerable<ElementState> elements,
        IReadOnlyDictionary<long, int> circuitLoadCounts,
        long onlyCircuitId,
        bool allowCircuitDeletion)
    {
        var ordered = new List<ElementState>();
        var seen = new HashSet<long>();
        foreach (var e in elements)
            if (seen.Add(e.ElementId)) ordered.Add(e);

        // First pass: the circuits each eligible element would leave.
        var wanted = new Dictionary<long, List<long>>();
        var plans = new Dictionary<long, ElementPlan>();
        foreach (var e in ordered)
        {
            if (!string.IsNullOrEmpty(e.IneligibleReason))
            {
                plans[e.ElementId] = new ElementPlan(e.ElementId, Reject, new List<long>(), e.IneligibleReason);
                continue;
            }

            var current = e.CurrentCircuitIds.Distinct().ToList();
            if (onlyCircuitId > 0)
            {
                if (!current.Contains(onlyCircuitId))
                {
                    plans[e.ElementId] = new ElementPlan(e.ElementId, Skip, new List<long>(),
                        $"Not on circuit {onlyCircuitId}" + (current.Count == 0 ? " (on no circuit)." : $" (on {Ids(current)})."));
                    continue;
                }
                current = new List<long> { onlyCircuitId };
            }
            else if (current.Count == 0)
            {
                plans[e.ElementId] = new ElementPlan(e.ElementId, Skip, new List<long>(), "Not on any circuit.");
                continue;
            }

            wanted[e.ElementId] = current;
        }

        // Second pass: circuits that would be left with no loads.
        var leaving = new Dictionary<long, int>();
        foreach (var circuits in wanted.Values)
            foreach (var c in circuits)
                leaving[c] = leaving.TryGetValue(c, out var n) ? n + 1 : 1;

        var emptied = leaving
            .Where(kv => circuitLoadCounts.TryGetValue(kv.Key, out var loads) && kv.Value >= loads)
            .Select(kv => kv.Key)
            .OrderBy(id => id)
            .ToList();
        var emptiedSet = new HashSet<long>(emptied);

        var refused = new List<RefusedPair>();
        foreach (var e in ordered)
        {
            if (!wanted.TryGetValue(e.ElementId, out var circuits)) continue;

            var keep = circuits;
            if (!allowCircuitDeletion)
            {
                keep = circuits.Where(c => !emptiedSet.Contains(c)).ToList();
                foreach (var c in circuits.Where(emptiedSet.Contains))
                    refused.Add(new RefusedPair(e.ElementId, c, EmptiedReason(c)));
            }

            if (keep.Count == 0)
            {
                plans[e.ElementId] = new ElementPlan(e.ElementId, Reject, new List<long>(),
                    string.Join(" ", circuits.Select(EmptiedReason)));
                continue;
            }

            var note = keep.Count < circuits.Count
                ? "Kept on " + Ids(circuits.Except(keep)) + ": removing would leave that circuit empty."
                : null;
            plans[e.ElementId] = new ElementPlan(e.ElementId, Remove, keep, note);
        }

        return new RemovalPlan(
            ordered.Select(e => plans[e.ElementId]).ToList(),
            allowCircuitDeletion ? emptied : new List<long>(),
            refused);
    }

    private static string EmptiedReason(long circuitId) =>
        $"Removing it would leave circuit {circuitId} with no elements, and Revit deletes an empty circuit. " +
        "Pass allowCircuitDeletion=true to accept that, or keep one element on it.";

    private static string Ids(IEnumerable<long> ids) => string.Join(", ", ids.Select(i => "circuit " + i));

    // ── Disconnect panel ────────────────────────────────────────────────

    /// <summary>One requested circuit as the add-in read it.</summary>
    public sealed record CircuitState(long CircuitId, bool Exists, string? PanelName);

    public sealed record DisconnectPlan(long CircuitId, string Status, string? Reason);

    /// <summary>Disconnect circuits that have a panel; skip those that have none; reject ids that are not circuits.</summary>
    public static List<DisconnectPlan> PlanDisconnect(IEnumerable<CircuitState> circuits)
    {
        var result = new List<DisconnectPlan>();
        var seen = new HashSet<long>();
        foreach (var c in circuits)
        {
            if (!seen.Add(c.CircuitId)) continue;
            if (!c.Exists)
                result.Add(new DisconnectPlan(c.CircuitId, Reject, $"No electrical circuit found with ID {c.CircuitId}."));
            else if (string.IsNullOrEmpty(c.PanelName))
                result.Add(new DisconnectPlan(c.CircuitId, Skip, "Circuit has no panel."));
            else
                result.Add(new DisconnectPlan(c.CircuitId, Disconnect, null));
        }
        return result;
    }
}
