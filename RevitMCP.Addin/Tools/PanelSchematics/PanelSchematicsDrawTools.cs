using System.Diagnostics;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.PanelSchematics;
using RevitMCP.Core.Models;
using Protocol = RevitMCP.Addin.PanelSchematics.PluginAutomationProtocol;
using Support = RevitMCP.Addin.Tools.PanelSchematics.PanelSchematicsToolSupport;

namespace RevitMCP.Addin.Tools.PanelSchematics;

/// <summary>revit_panelschematics_preview_draw: what Kirjuta + Joonista / Uuenda väärtused would do, no changes.</summary>
public sealed class PanelSchematicsPreviewDrawTool : IRevitMcpTool
{
    public string Name => "revit_panelschematics_preview_draw";
    public string Description =>
        "Previews the PanelSchematics plugin's Kirjuta + Joonista (operation=draw) or Uuenda väärtused (operation=updateValues) " +
        "for a panel's rows WITHOUT changing anything. The plugin itself chooses the rows each step takes, as its buttons do, and " +
        "compares the drawing with the rows: values changed by hand on the drawing come back as conflicts. Needs the plugin loaded " +
        "and the document active.";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(PluginActionExecutor.Execute(uiapp, request, PluginActionExecutor.Kind.Draw, apply: false));
}

/// <summary>revit_panelschematics_draw: runs Kirjuta + Joonista / Uuenda väärtused through the plugin.</summary>
public sealed class PanelSchematicsDrawTool : IRevitMcpTool
{
    public string Name => "revit_panelschematics_draw";
    public string Description =>
        "Runs the PanelSchematics plugin's Kirjuta + Joonista (operation=draw) or Uuenda väärtused (operation=updateValues) on a " +
        "panel's rows (requires approval): writes the rows' values to the circuits, then places or updates the schematic's detail " +
        "items, as the plugin's buttons do. One Undo step in Revit. Stops on drawing conflicts unless onDrawingConflict=useTable; " +
        "useTable over breaker, kW, Lisa kW or wire type conflicts also needs overwriteFields naming the fields the user chose. " +
        "Refused while the plugin's table window is open. Run the preview first.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(PluginActionExecutor.Execute(uiapp, request, PluginActionExecutor.Kind.Draw, apply: true));
}

/// <summary>revit_panelschematics_preview_create_pages: the pages a panel's schematic lacks, no changes.</summary>
public sealed class PanelSchematicsPreviewCreatePagesTool : IRevitMcpTool
{
    public string Name => "revit_panelschematics_preview_create_pages";
    public string Description =>
        "Previews the PanelSchematics plugin's Kilbiskeemide haldus → Loo puuduvad for one panel WITHOUT changing anything: how many " +
        "pages its rows need (21 rows per page) and which page views and sheets are missing. Needs the plugin loaded and the document active.";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(PluginActionExecutor.Execute(uiapp, request, PluginActionExecutor.Kind.Pages, apply: false));
}

/// <summary>revit_panelschematics_create_pages: creates a panel's missing schematic pages through the plugin.</summary>
public sealed class PanelSchematicsCreatePagesTool : IRevitMcpTool
{
    public string Name => "revit_panelschematics_create_pages";
    public string Description =>
        "Creates the missing schematic page views and sheets of one panel through the PanelSchematics plugin (requires approval), " +
        "like Kilbiskeemide haldus → Loo puuduvad. Needs the project calibrated in the plugin. One Undo step in Revit. Refused while " +
        "the plugin's table window is open. Run the preview first.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(PluginActionExecutor.Execute(uiapp, request, PluginActionExecutor.Kind.Pages, apply: true));
}

internal static class PluginActionExecutor
{
    public enum Kind { Draw, Pages }

    public static McpToolResult Execute(UIApplication uiapp, McpToolRequest request, Kind kind, bool apply)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var failure);
        if (target == null) return failure!;
        var doc = target.Document;
        if (doc.IsFamilyDocument)
            return Support.Fail(request, "The document is a family; open the project.", null);
        if (!target.IsActive)
            return ToolDocument.ActiveRequired(request, "Drawing through the PanelSchematics plugin", doc.Title);

        if (apply && Support.WriteGuard(doc, request) is { } blocked) return blocked;

        var panel = PanelSchematicsModel.ResolvePanel(doc, ToolArguments.GetString(request.Arguments, "panel"), out var panelError);
        if (panel == null) return Support.Fail(request, panelError!);

        string operation;
        JToken? rows = null;
        string? onConflict = null;
        if (kind == Kind.Draw)
        {
            var op = Protocol.NormaliseOperation(ToolArguments.GetString(request.Arguments, "operation"), Protocol.DrawOperations, Protocol.OpDraw);
            if (op == null)
                return Support.Fail(request, "operation must be draw (Kirjuta + Joonista) or updateValues (Uuenda väärtused).");
            operation = op;

            onConflict = Protocol.NormaliseConflict(ToolArguments.GetString(request.Arguments, "onDrawingConflict"));
            if (onConflict == null)
                return Support.Fail(request, "onDrawingConflict must be stop or useTable.");

            var errors = new List<string>();
            if (ToolArguments.GetString(request.Arguments, "rows").Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
                rows = null;
            else
            {
                rows = Support.GetArray(request.Arguments, "rows", errors);
                if (errors.Count > 0) return Support.Fail(request, errors[0], errors: errors);
                if (rows is JArray { Count: 0 }) rows = null;
            }
        }
        else
            operation = Protocol.OpCreatePages;

        // Optional guard (plugin API 2): the plugin refuses when the active document's title/path does not contain it.
        // A version-1 plugin would ignore it, so a request that carries it needs version 2.
        var requireDocument = ToolArguments.GetString(request.Arguments, "requireDocument").Trim();
        if (Protocol.CheckRequireDocument(requireDocument, required: false) is { } requireProblem)
            return Support.Fail(request, requireProblem);

        var entry = PluginAutomation.Find(out var findError, out var findStatus,
            requireDocument.Length > 0 ? Protocol.TestApiVersion : Protocol.RequiredApiVersion);
        if (entry == null) return Support.Fail(request, findError!, findStatus);

        var panelKey = panel.Id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // useTable overwrites hand edits on the drawing. Breaker, kW, Lisa kW and wire type are overwritten only when the
        // user named them in overwriteFields: a dry run with stop lists the conflicts first (issue #191).
        if (apply && onConflict == "useTable")
        {
            var overwriteFields = ReadOverwriteFields(request.Arguments, out var fieldError);
            if (fieldError != null) return Support.Fail(request, fieldError);

            var check = PluginAutomation.Call(entry, uiapp, Protocol.BuildRequest(operation, panelKey, rows, "stop", dryRun: true,
                requireDocument: requireDocument));
            if (check.Status != "conflicts" && Protocol.ToolStatus(check) != null)
                return Result(request, sw, entry, check, new List<string> { "The check before useTable did not pass; nothing was written." });
            var unconfirmed = Protocol.UnconfirmedProtectedFields(Protocol.ReadConflicts(check), overwriteFields);
            if (unconfirmed.Count > 0)
            {
                var refusal = Result(request, sw, entry, check, new List<string>());
                refusal.Success = false;
                refusal.Status = "drawing_conflicts";
                refusal.Message = $"Not written: onDrawingConflict=useTable would overwrite hand-edited {string.Join(", ", unconfirmed)} " +
                                  "values on the drawing, and overwriteFields does not name them. Show result.conflictTable to the user; " +
                                  "only when the user chooses the rows' values for these fields, run again with overwriteFields=[" +
                                  string.Join(", ", unconfirmed.Select(f => "\"" + f + "\"")) + "].";
                return refusal;
            }
        }

        var requestJson = Protocol.BuildRequest(operation, panelKey, rows, onConflict, dryRun: !apply, requireDocument: requireDocument);
        var answer = PluginAutomation.Call(entry, uiapp, requestJson);

        var warnings = new List<string>();
        if (!apply) Support.AddPluginWindowWarnings(warnings);
        if (apply && answer.Status == "done")
            warnings.Add("Done by the plugin as one Undo step. If the Kilbiskeemid window is opened later it loads these values.");
        return Result(request, sw, entry, answer, warnings);
    }

    /// <summary>The fields the user chose to overwrite with onDrawingConflict=useTable: a list or comma-separated text.</summary>
    private static List<string> ReadOverwriteFields(Dictionary<string, object?> args, out string? error)
    {
        error = null;
        var typed = new List<string>();
        if (args.TryGetValue("overwriteFields", out var raw) && raw != null)
        {
            if (raw is string text && !text.TrimStart().StartsWith("[", StringComparison.Ordinal))
                typed.AddRange(text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).Where(t => t.Length > 0));
            else
            {
                var errors = new List<string>();
                var array = Support.GetArray(args, "overwriteFields", errors);
                if (errors.Count > 0) { error = errors[0]; return typed; }
                if (array != null) typed.AddRange(array.Select(t => t.Type == JTokenType.String ? (string)t! : t.ToString()));
            }
        }
        var fields = new List<string>();
        foreach (var value in typed)
        {
            var field = Protocol.NormaliseConflictField(value);
            if (field == null)
            {
                error = $"overwriteFields: '{value}' is not a conflict field. Use {string.Join(", ", Protocol.ConflictFields)}.";
                return fields;
            }
            fields.Add(field);
        }
        return fields;
    }

    private static McpToolResult Result(McpToolRequest request, Stopwatch sw, PluginAutomation.Entry entry,
        Protocol.Answer answer, List<string> warnings)
    {
        if (answer.ApiVersion is { } reported && reported != entry.ApiVersion)
            warnings.Add($"The plugin reported API version {reported}, its type says {entry.ApiVersion}.");

        var data = new JObject
        {
            ["plugin"] = new JObject { ["assemblyVersion"] = entry.AssemblyVersion, ["apiVersion"] = entry.ApiVersion },
            ["result"] = answer.Data
        };
        var conflicts = Protocol.ReadConflicts(answer);
        if (conflicts.Count > 0)
        {
            data["conflictTable"] = Protocol.ConflictTable(conflicts);
            if (answer.Status == "conflicts")
                warnings.AddRange(Protocol.ConflictWarnings(conflicts));
            else
                warnings.Add($"With onDrawingConflict=useTable the rows' values overwrite {conflicts.Count} hand-edited value(s) on the " +
                             "drawing (result.conflictTable)" + (conflicts.Any(c => c.DrawingHasInvisibleCharacters)
                                 ? ", some of them with invisible characters (deliberate hand edits)" : "") + ".");
        }

        // Circuits moved to another panel (PanelSchematics #92): the plugin leaves their symbols on the drawing; the user decides
        var moved = PanelSchematicsMovedRows.Read(answer.Data);
        if (moved.Count > 0)
        {
            data["movedAway"] = answer.Data["movedAway"]!.DeepClone();
            warnings.Add(PanelSchematicsMovedRows.Warning(moved)!);
        }

        sw.Stop();
        var status = Protocol.ToolStatus(answer);
        return new McpToolResult
        {
            RequestId = request.RequestId,
            Success = status == null,
            Status = status,
            Message = answer.Message,
            Data = data,
            Warnings = warnings,
            DurationMs = sw.ElapsedMilliseconds
        };
    }
}
