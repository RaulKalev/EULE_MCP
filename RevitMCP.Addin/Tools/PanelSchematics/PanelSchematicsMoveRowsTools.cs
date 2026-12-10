using System.Diagnostics;
using System.Globalization;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.PanelSchematics;
using RevitMCP.Addin.Transactions;
using RevitMCP.Core.Models;
using Contract = RevitMCP.Addin.PanelSchematics.PanelSchematicsContract;
using Support = RevitMCP.Addin.Tools.PanelSchematics.PanelSchematicsToolSupport;

namespace RevitMCP.Addin.Tools.PanelSchematics;

/// <summary>revit_panelschematics_preview_move_rows: the new order and Rea Nr of a panel's rows after a move, no changes.</summary>
public sealed class PanelSchematicsPreviewMoveRowsTool : IRevitMcpTool
{
    public string Name => "revit_panelschematics_preview_move_rows";
    public string Description =>
        "Previews moving or renumbering PanelSchematics rows of a panel WITHOUT changing anything, the way dragging rows in the " +
        "plugin does: groups move as one block, then every row is numbered 1..n in table order. Returns the new order, each Rea Nr " +
        "change, the drawn rows that then need Kirjuta + Joonista, and a state token. With no moves it only renumbers.";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(MoveRowsExecutor.Execute(uiapp, request, apply: false, cancellationToken));
}

/// <summary>revit_panelschematics_move_rows: reorders and renumbers a panel's rows.</summary>
public sealed class PanelSchematicsMoveRowsTool : IRevitMcpTool
{
    public string Name => "revit_panelschematics_move_rows";
    public string Description =>
        "Moves or renumbers PanelSchematics rows of a panel (requires approval), like dragging rows in the plugin: groups stay " +
        "together and every row gets Rea Nr 1..n in the new order. Only Rea Nr is written: to the circuits and their connected " +
        "elements, and to the panel's stored empty rows. Detail items are left for Kirjuta + Joonista. Backup first; refused while " +
        "the plugin's table window is open. Run the preview first.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(MoveRowsExecutor.Execute(uiapp, request, apply: true, cancellationToken));
}

internal static class MoveRowsExecutor
{
    public static McpToolResult Execute(UIApplication uiapp, McpToolRequest request, bool apply, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var doc = Support.ActiveDocument(uiapp, request, out var failure);
        if (doc == null) return failure!;

        if (apply && Support.WriteGuard(doc, request) is { } blocked) return blocked;

        var panel = PanelSchematicsModel.ResolvePanel(doc, ToolArguments.GetString(request.Arguments, "panel"), out var panelError);
        if (panel == null) return Support.Fail(request, panelError!);

        var table = PanelTable.Read(doc, panel);
        if (table.EmptyRowsProblem != null)
            return Support.Fail(request, table.EmptyRowsProblem + " Nothing was written: the stored rows would be lost.", "stored_data_unreadable");

        var groupsState = PanelSchematicsStorage.Read(panel, Contract.GetStore(Contract.RowGroupsKey));
        var groupsJson = groupsState.Exists ? groupsState.Text("RowGroupsJson") : null;
        var groups = new List<RowGroupsPayload.Group>();
        if (!groupsState.Readable || (groupsState.Exists && RowGroupsPayload.TryParse(groupsJson, out groups) != RowGroupsPayload.ParseStatus.Ok))
            return Support.Fail(request,
                $"The row groups of '{panel.Name}' cannot be read, so rows cannot be moved without splitting a group. Nothing was written.",
                "stored_data_unreadable");

        var errors = new List<string>();
        var moves = ParseMoves(request.Arguments, table, errors);
        if (errors.Count > 0)
            return Support.Fail(request, "Nothing was written. " + errors[0] + " Row identities are in revit_panelschematics_get_panel_table.", errors: errors);

        var plan = RowOrderPlanner.Apply(
            table.Rows.Select(r => new RowOrderPlanner.Row(r.Identity, r.ReaNr, r.IsCircuit, r.TieKey)).ToList(), groups, moves);
        if (!plan.Success)
            return Support.Fail(request, "Nothing was written. " + plan.Errors[0], errors: plan.Errors);

        var rowsByIdentity = table.Rows.ToDictionary(r => r.Identity, StringComparer.Ordinal);
        var circuitsById = table.Circuits.ToDictionary(c => c.Id.Value);
        var emptyNumbers = plan.Changes.Where(c => !c.IsCircuit)
            .ToDictionary(c => rowsByIdentity[c.Identity].UniqueId, c => c.To, StringComparer.Ordinal);
        var newJson = RowOrderPlanner.SetEmptyRowNumbers(table.EmptyRowsJson, emptyNumbers, out var jsonError);
        if (jsonError != null)
            return Support.Fail(request, "Nothing was written. " + jsonError, "stored_data_unreadable");

        var warnings = new List<string>();
        List<PanelSchematicsModel.ParameterWrite> Follow(bool write)
        {
            var options = new PanelSchematicsModel.RowWriteOptions { Apply = write, DetailItems = false };
            var writes = new List<PanelSchematicsModel.ParameterWrite>();
            foreach (var change in plan.Changes.Where(c => c.IsCircuit))
                writes.AddRange(PanelSchematicsModel.WriteCircuitRow(doc, circuitsById[rowsByIdentity[change.Identity].CircuitId!.Value],
                    new Dictionary<string, object?> { ["ReaNr"] = change.To }, table.DetailItems, options, warnings));
            return writes;
        }

        var planned = Follow(write: false);
        var stuck = plan.Changes.Where(c => c.IsCircuit)
            .Select(c => rowsByIdentity[c.Identity].CircuitId!.Value)
            .Where(id => !planned.Any(w => w.Target == "circuit" && w.ElementId == id && w.Field == "ReaNr" && w.Status == "set"))
            .Select(id => $"Circuit {id}: its 'Rea Nr' parameter is missing or read-only, so it cannot be renumbered.")
            .ToList();
        if (stuck.Count > 0)
            return Support.Fail(request, "Nothing was written. " + stuck[0], errors: stuck);
        Support.AddMirrorWarnings(planned, warnings);

        var needsRedraw = Support.RedrawRows(plan.Changes.Select(c => new Support.RedrawRow
        {
            Row = c.Identity,
            RowId = rowsByIdentity[c.Identity].RowId,
            ReaNr = c.To,
            Fields = new List<string> { "ReaNr" }
        }), table.DetailItems, warnings);

        var token = EmptyRowsEditor.StateToken(table.EmptyRowsToken, groupsJson);
        const int rowsPerPage = 21;
        object Summary(IEnumerable<PanelSchematicsModel.ParameterWrite> writes) => new
        {
            panel = Support.DescribePanel(panel),
            order = plan.Order.Select((identity, i) => new
            {
                reaNr = i + 1,
                identity,
                circuitId = rowsByIdentity[identity].CircuitId,
                groupNr = GroupNrOf(rowsByIdentity[identity]),
                was = rowsByIdentity[identity].ReaNr
            }),
            renumbered = plan.Changes.Select(c => new { identity = c.Identity, circuit = c.IsCircuit, from = c.From, to = c.To }),
            pages = (plan.Order.Count + rowsPerPage - 1) / rowsPerPage,
            parameterWrites = writes.Where(w => w.Status != "unchanged").Select(EmptyRowsExecutor.Describe),
            needsRedraw,
            stateToken = token
        };

        if (!apply)
        {
            Support.AddPluginWindowWarnings(warnings);
            sw.Stop();
            return new McpToolResult
            {
                RequestId = request.RequestId,
                Success = true,
                Message = plan.Changes.Count == 0
                    ? $"The rows of '{panel.Name}' would keep their Rea Nr."
                    : $"Would renumber {plan.Changes.Count} row(s) of '{panel.Name}' ({plan.Changes.Count(c => c.IsCircuit)} circuit(s), {emptyNumbers.Count} empty row(s)).",
                Data = Summary(planned),
                Warnings = warnings,
                DurationMs = sw.ElapsedMilliseconds
            };
        }

        if (plan.Changes.Count == 0)
            return new McpToolResult
            {
                RequestId = request.RequestId, Success = true, Message = $"The rows of '{panel.Name}' are already in that order.",
                Data = Summary(planned), DurationMs = sw.ElapsedMilliseconds
            };

        if (Support.CheckToken(request, token) is { } stale)
            return Support.Fail(request, stale, "state_changed");

        var notEditable = new List<string>();
        if (emptyNumbers.Count > 0 && PanelSchematicsStorage.WhyNotEditable(doc, panel) is { } panelBlocked) notEditable.Add(panelBlocked);
        foreach (var elementId in planned.Where(w => w.Status == "set").Select(w => w.ElementId).Distinct())
            if (doc.GetElement(new ElementId(elementId)) is { } element && PanelSchematicsStorage.WhyNotEditable(doc, element) is { } why)
                notEditable.Add(why);
        if (notEditable.Count > 0)
            return Support.Fail(request, "Nothing was written. " + notEditable[0], "not_editable", errors: notEditable);

        string backupPath;
        try
        {
            backupPath = PanelSchematicsModel.WriteBackup(doc, "move-rows_" + panel.Name, new JObject
            {
                ["panelId"] = panel.Id.Value,
                ["panelName"] = panel.Name,
                ["emptyRowsJson"] = table.EmptyRowsJson,
                ["circuitReaNr"] = new JObject(table.Circuits.Select(c => new JProperty(c.Id.Value.ToString(CultureInfo.InvariantCulture), PanelSchematicsModel.ReaNrOf(c)))),
                ["parameterWrites"] = JArray.FromObject(planned.Where(w => w.Status == "set").Select(EmptyRowsExecutor.Describe))
            });
        }
        catch (Exception ex)
        {
            return Support.Fail(request, $"The backup could not be written ({ex.Message}), so nothing was changed.", "backup_failed");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var store = Contract.GetStore(Contract.EmptyRowsKey);
        var written = new List<PanelSchematicsModel.ParameterWrite>();
        var transaction = RevitTransactionRunner.Run(doc, "Revit MCP - PanelSchematics move rows", () =>
        {
            if (emptyNumbers.Count > 0)
            {
                var state = new PanelSchematicsStorage.StoreState();
                state.Texts["EmptyRowsJson"] = newJson!;
                PanelSchematicsStorage.Write(panel, store, state);
                var after = PanelSchematicsStorage.Read(panel, store);
                if (!after.Readable || !string.Equals(after.Text("EmptyRowsJson"), newJson, StringComparison.Ordinal))
                    throw new InvalidOperationException("The stored empty rows do not match what was written.");
            }
            written = Follow(write: true);
            foreach (var change in plan.Changes.Where(c => c.IsCircuit))
            {
                var circuit = circuitsById[rowsByIdentity[change.Identity].CircuitId!.Value];
                if (PanelSchematicsModel.ReaNrOf(circuit) != change.To)
                    throw new InvalidOperationException($"Circuit {circuit.Id.Value} did not take Rea Nr {change.To}.");
            }
        });

        sw.Stop();
        return new McpToolResult
        {
            RequestId = request.RequestId,
            Success = transaction.Success,
            Status = transaction.Success ? null : "transaction_failed",
            Message = transaction.Success
                ? $"Renumbered {plan.Changes.Count} row(s) of '{panel.Name}'."
                : $"Moving the rows failed and was rolled back: {transaction.Diagnostics.OriginalError ?? "unknown transaction failure"}",
            Data = new
            {
                result = Summary(transaction.Success ? written : planned),
                backupFile = backupPath,
                transaction = transaction.Diagnostics
            },
            Warnings = warnings,
            DurationMs = sw.ElapsedMilliseconds
        };
    }

    private static string? GroupNrOf(PanelTable.Row row) => row.Values switch
    {
        Dictionary<string, object?> values => values.TryGetValue("GroupNr", out var nr) ? nr as string : null,
        JObject stored => stored.Value<string>("GroupNr"),
        _ => null
    };

    /// <summary>moves: [{ rows: [row…], before?: row, after?: row, to?: "start" | "end" }]; a row is an identity, a circuit id, an empty row's uniqueId or "#&lt;Rea Nr&gt;".</summary>
    private static List<RowOrderPlanner.Move> ParseMoves(Dictionary<string, object?> args, PanelTable table, List<string> errors)
    {
        var moves = new List<RowOrderPlanner.Move>();
        var array = Support.GetArray(args, "moves", errors);
        if (array == null) return moves;

        for (int i = 0; i < array.Count; i++)
        {
            var where = $"Move {i + 1}";
            if (array[i] is not JObject item)
            {
                errors.Add($"{where} must be an object.");
                continue;
            }

            var move = new RowOrderPlanner.Move();
            var rows = item["rows"] as JArray ?? (item["rows"] is { Type: not JTokenType.Null } single ? new JArray(single) : new JArray());
            foreach (var row in rows)
                if (ResolveRow(Support.Text(row), table, where, errors) is { } identity)
                    move.Rows.Add(identity);

            if (item["before"] is { Type: not JTokenType.Null } before)
                move.Before = ResolveRow(Support.Text(before), table, where + " before", errors) ?? string.Empty;
            if (item["after"] is { Type: not JTokenType.Null } after)
                move.After = ResolveRow(Support.Text(after), table, where + " after", errors) ?? string.Empty;
            switch (Support.Text(item["to"]).Trim().ToLowerInvariant())
            {
                case "": break;
                case "start": move.ToStart = true; break;
                case "end": move.ToEnd = true; break;
                default: errors.Add($"{where}: to must be start or end."); break;
            }
            moves.Add(move);
        }
        return moves;
    }

    private static string? ResolveRow(string text, PanelTable table, string where, List<string> errors)
    {
        text = text.Trim();
        PanelTable.Row? row = null;
        if (RowGroupsPayload.IsIdentity(text))
            row = table.Rows.FirstOrDefault(r => r.Identity == text);
        else if (text.StartsWith("#", StringComparison.Ordinal)
                 && int.TryParse(text.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var reaNr))
        {
            var matches = table.Rows.Where(r => r.ReaNr == reaNr).ToList();
            if (matches.Count > 1)
            {
                errors.Add($"{where}: {matches.Count} rows have Rea Nr {reaNr}; name the row by identity instead.");
                return null;
            }
            row = matches.FirstOrDefault();
        }
        else if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var circuitId))
            row = table.Rows.FirstOrDefault(r => r.CircuitId == circuitId);
        else if (text.Length > 0)
            row = table.Rows.FirstOrDefault(r => !r.IsCircuit && string.Equals(r.UniqueId, text, StringComparison.OrdinalIgnoreCase));

        if (row == null)
        {
            errors.Add($"{where}: '{text}' is not a row of this panel. Use a row's identity, a circuit's element id, an empty row's uniqueId or #<Rea Nr>.");
            return null;
        }
        return row.Identity;
    }
}
