using System.Globalization;
using System.Text.Json.Nodes;

namespace RevitMCP.Addin.PanelSchematics;

/// <summary>
/// The order of a panel table and its renumbering, as the PanelSchematics plugin does them: rows sorted by Rea Nr with
/// the plugin's stable tie-break (RowTieKey, #87), moves that keep row groups together (docs/row-groups.md in the
/// plugin), and Rea Nr 1..n in table order after a move (ReaNrRenumber). No Revit types, so it is unit tested.
/// </summary>
public static class RowOrderPlanner
{
    public sealed class Row
    {
        public Row(string identity, int reaNr, bool isCircuit, string tieKey)
        {
            Identity = identity;
            ReaNr = reaNr;
            IsCircuit = isCircuit;
            TieKey = tieKey;
        }

        /// <summary>C:&lt;circuit UniqueId&gt; or E:&lt;empty row UniqueId&gt;.</summary>
        public string Identity { get; }
        public int ReaNr { get; }
        public bool IsCircuit { get; }
        public string TieKey { get; }
    }

    public sealed class Move
    {
        /// <summary>Identities of the rows to move. A group member brings its whole group.</summary>
        public List<string> Rows { get; set; } = new();
        /// <summary>Place the rows before this row (identity). Exactly one of Before, After, ToStart, ToEnd.</summary>
        public string? Before { get; set; }
        public string? After { get; set; }
        public bool ToStart { get; set; }
        public bool ToEnd { get; set; }
    }

    public sealed class Renumber
    {
        public string Identity { get; set; } = string.Empty;
        public bool IsCircuit { get; set; }
        public int From { get; set; }
        public int To { get; set; }
    }

    public sealed class Plan
    {
        public List<string> Order { get; } = new();
        public List<Renumber> Changes { get; } = new();
        public List<string> Errors { get; } = new();
        public bool Success => Errors.Count == 0;
    }

    /// <summary>The plugin's RowTieKey.For: real circuits by element id, then empty rows by saved UniqueId, then the rest.</summary>
    public static string TieKey(long? circuitElementId, string? uniqueId, string? groupNr, string? groupName)
    {
        if (circuitElementId.HasValue && circuitElementId.Value >= 0)
            return "0|" + circuitElementId.Value.ToString("D20", CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(uniqueId))
            return "1|" + uniqueId;
        return "2|" + (groupNr ?? string.Empty) + "_" + (groupName ?? string.Empty);
    }

    /// <summary>The plugin's table order: Rea Nr 1..99999 ascending (0, negatives and larger at the bottom), then the tie key.</summary>
    public static List<Row> Order(IEnumerable<Row> rows)
        => rows.OrderBy(r => r.ReaNr <= 0 || r.ReaNr > 99999 ? int.MaxValue : r.ReaNr)
            .ThenBy(r => r.TieKey, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Applies the moves in turn to the table order, then numbers every row 1..n in the new order. With no moves it
    /// only renumbers (closes gaps and settles duplicate numbers in table order). Groups move as one block, in their
    /// table order; a drop next to another group lands outside that group, so groups are never split.
    /// </summary>
    public static Plan Apply(IReadOnlyList<Row> rows, IReadOnlyList<RowGroupsPayload.Group> groups, IReadOnlyList<Move> moves)
    {
        var plan = new Plan();
        var ordered = Order(rows);
        var order = ordered.Select(r => r.Identity).ToList();
        if (order.Distinct(StringComparer.Ordinal).Count() != order.Count)
        {
            plan.Errors.Add("Two rows of this panel have the same identity, so it cannot be reordered (the plugin disables grouping there too).");
            return plan;
        }

        // Only groups the plugin treats as live (RowGroupsModel.ResolveEffective): the parent is in the table and at
        // least one dependent is, or the group has links. Rows of any other stored group move on their own.
        var present = new HashSet<string>(order, StringComparer.Ordinal);
        var groupOf = new Dictionary<string, RowGroupsPayload.Group>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            if (!present.Contains(group.Parent)) continue;
            var deps = group.Dependents.Where(present.Contains).ToList();
            if (deps.Count == 0 && group.Links.Count == 0) continue;
            foreach (var member in deps.Prepend(group.Parent))
                groupOf[member] = group;
        }

        List<string> Block(string identity) => groupOf.TryGetValue(identity, out var group)
            ? order.Where(id => groupOf.TryGetValue(id, out var g) && ReferenceEquals(g, group)).ToList()
            : new List<string> { identity };

        for (int i = 0; i < moves.Count; i++)
        {
            var move = moves[i];
            var where = $"Move {i + 1}";
            int targets = (move.Before != null ? 1 : 0) + (move.After != null ? 1 : 0) + (move.ToStart ? 1 : 0) + (move.ToEnd ? 1 : 0);
            if (targets != 1)
            {
                plan.Errors.Add($"{where}: give exactly one of before, after or to (start / end).");
                continue;
            }
            if (move.Rows.Count == 0)
            {
                plan.Errors.Add($"{where}: rows is empty.");
                continue;
            }

            var unknown = move.Rows.Where(r => !order.Contains(r, StringComparer.Ordinal)).ToList();
            if (unknown.Count > 0)
            {
                plan.Errors.Add($"{where}: {unknown[0]} is not a row of this panel.");
                continue;
            }

            var moving = new HashSet<string>(move.Rows.SelectMany(Block), StringComparer.Ordinal);
            var block = order.Where(moving.Contains).ToList();
            var rest = order.Where(id => !moving.Contains(id)).ToList();

            int index;
            if (move.ToStart) index = 0;
            else if (move.ToEnd) index = rest.Count;
            else
            {
                var target = move.Before ?? move.After!;
                if (!order.Contains(target, StringComparer.Ordinal))
                {
                    plan.Errors.Add($"{where}: target {target} is not a row of this panel.");
                    continue;
                }
                if (moving.Contains(target))
                {
                    plan.Errors.Add($"{where}: target {target} is one of the rows being moved (or in their group).");
                    continue;
                }
                var targetBlock = Block(target);
                index = move.Before != null
                    ? rest.IndexOf(targetBlock[0])
                    : rest.IndexOf(targetBlock[targetBlock.Count - 1]) + 1;
            }

            rest.InsertRange(index, block);
            order = rest;
        }
        if (plan.Errors.Count > 0)
            return plan;

        var byIdentity = ordered.ToDictionary(r => r.Identity, StringComparer.Ordinal);
        for (int n = 0; n < order.Count; n++)
        {
            var row = byIdentity[order[n]];
            plan.Order.Add(row.Identity);
            if (row.ReaNr != n + 1)
                plan.Changes.Add(new Renumber { Identity = row.Identity, IsCircuit = row.IsCircuit, From = row.ReaNr, To = n + 1 });
        }
        return plan;
    }

    /// <summary>
    /// The stored empty-row JSON with new Rea Nr values for the rows named by UniqueId; every other row and field
    /// stays exactly as stored. Null with <paramref name="error"/> when the JSON cannot be read or a row is missing.
    /// </summary>
    public static string? SetEmptyRowNumbers(string? storedJson, IReadOnlyDictionary<string, int> numbersByUniqueId, out string? error)
    {
        error = null;
        if (numbersByUniqueId.Count == 0) return storedJson;
        if (!EmptyRowsEditor.TryReadRows(storedJson, out var rows, out var readError))
        {
            error = readError;
            return null;
        }

        var done = new HashSet<string>(StringComparer.Ordinal);
        var array = new JsonArray();
        foreach (var row in rows)
        {
            var id = EmptyRowsEditor.UniqueIdOf(row);
            if (id != null && numbersByUniqueId.TryGetValue(id, out var number))
            {
                row["ReaNr"] = JsonValue.Create(number);
                done.Add(id);
            }
            row.Parent?.AsArray().Remove(row);
            array.Add(row);
        }

        var missing = numbersByUniqueId.Keys.FirstOrDefault(k => !done.Contains(k));
        if (missing != null)
        {
            error = $"Empty row {missing} is not in the stored rows.";
            return null;
        }
        return array.ToJsonString(EmptyRowsEditor.WriteOptions);
    }
}
