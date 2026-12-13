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
        "items, as the plugin's buttons do. One Undo step in Revit. Stops on drawing conflicts unless onDrawingConflict=useTable. " +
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

        var requestJson = Protocol.BuildRequest(operation, panel.Id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            rows, onConflict, dryRun: !apply, requireDocument: requireDocument);
        var answer = PluginAutomation.Call(entry, uiapp, requestJson);

        var warnings = new List<string>();
        if (!apply) Support.AddPluginWindowWarnings(warnings);
        if (answer.ApiVersion is { } reported && reported != entry.ApiVersion)
            warnings.Add($"The plugin reported API version {reported}, its type says {entry.ApiVersion}.");
        if (answer.Status == "conflicts")
            warnings.Add($"{answer.ConflictCount} value(s) on the drawing differ from the rows. Show them to the user and ask which to keep: " +
                         "run again with onDrawingConflict=useTable to write the rows' values, or change the rows first.");
        if (apply && answer.Status == "done")
            warnings.Add("Done by the plugin as one Undo step. If the Kilbiskeemid window is opened later it loads these values.");

        sw.Stop();
        var status = Protocol.ToolStatus(answer);
        return new McpToolResult
        {
            RequestId = request.RequestId,
            Success = status == null,
            Status = status,
            Message = answer.Message,
            Data = new JObject
            {
                ["plugin"] = new JObject { ["assemblyVersion"] = entry.AssemblyVersion, ["apiVersion"] = entry.ApiVersion },
                ["result"] = answer.Data
            },
            Warnings = warnings,
            DurationMs = sw.ElapsedMilliseconds
        };
    }
}
