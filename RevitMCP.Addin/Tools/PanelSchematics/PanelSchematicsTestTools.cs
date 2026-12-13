using System.Diagnostics;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Checkpoints;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.PanelSchematics;
using RevitMCP.Core.Models;
using Protocol = RevitMCP.Addin.PanelSchematics.PluginAutomationProtocol;
using Support = RevitMCP.Addin.Tools.PanelSchematics.PanelSchematicsToolSupport;

namespace RevitMCP.Addin.Tools.PanelSchematics;

/// <summary>revit_panelschematics_snapshot: the plugin's read-only data snapshot (Andmete koopia), plugin API 2.</summary>
public sealed class PanelSchematicsSnapshotTool : IRevitMcpTool
{
    public string Name => "revit_panelschematics_snapshot";
    public string Description =>
        "Takes the PanelSchematics plugin's data snapshot (Seaded → Andmed → Andmete koopia) of the active document WITHOUT changing " +
        "the model: every plugin Extensible Storage schema and entity, with counts and the data the plugin cannot read (problems). " +
        "path (absolute .json) also saves the same file Andmete koopia writes (an existing file only with overwrite=true); " +
        "includeSnapshot=false leaves the body out of the result. requireDocument: the plugin refuses unless the active document's " +
        "title or path contains it. Needs plugin automation API version 2.";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(PluginTestExecutor.Snapshot(uiapp, request));
}

/// <summary>revit_panelschematics_self_test: the plugin's storage self test, always rolled back, plugin API 2.</summary>
public sealed class PanelSchematicsSelfTestTool : IRevitMcpTool
{
    public string Name => "revit_panelschematics_self_test";
    public string Description =>
        "Runs the PanelSchematics plugin's selfTest (requires approval) ONLY on a copy of the test project, never on a live project: " +
        "each Extensible Storage service writes a test entry through its own save method and reads it back, inside one " +
        "TransactionGroup that is always rolled back, then a before/after snapshot proves nothing persisted. It changes nothing that " +
        "persists, but it runs real transactions that are rolled back. requireDocument (mandatory) is a part of the test copy's file " +
        "name, e.g. _AITEST; the plugin refuses when the active document does not contain it, and refuses read-only or workshared " +
        "projects (allowWorkshared=true only for a detached copy). If rollBack is not rolledBack or persisted.unchanged is false, " +
        "close the project without saving. Needs plugin automation API version 2.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(PluginTestExecutor.SelfTest(uiapp, request));
}

internal static class PluginTestExecutor
{
    public static McpToolResult Snapshot(UIApplication uiapp, McpToolRequest request)
    {
        var sw = Stopwatch.StartNew();
        var doc = ActiveProject(uiapp, request, out var failure);
        if (doc == null) return failure!;

        var requireDocument = ToolArguments.GetString(request.Arguments, "requireDocument").Trim();
        if (Protocol.CheckRequireDocument(requireDocument, required: false) is { } requireProblem)
            return Support.Fail(request, requireProblem);

        var entry = PluginAutomation.Find(out var findError, out var findStatus, Protocol.TestApiVersion,
            "take the plugin's data snapshot", "save Seaded → Andmed → Andmete koopia in the plugin");
        if (entry == null) return Support.Fail(request, findError!, findStatus);

        var requestJson = Protocol.BuildSnapshotRequest(requireDocument,
            ToolArguments.GetString(request.Arguments, "path"),
            ToolArguments.GetBool(request.Arguments, "overwrite"),
            ToolArguments.GetBool(request.Arguments, "includeSnapshot", true));
        var answer = PluginAutomation.Call(entry, uiapp, requestJson);

        var warnings = new List<string>();
        Support.AddPluginWindowWarnings(warnings);
        return Result(request, entry, answer, warnings, sw);
    }

    public static McpToolResult SelfTest(UIApplication uiapp, McpToolRequest request)
    {
        var sw = Stopwatch.StartNew();
        var doc = ActiveProject(uiapp, request, out var failure);
        if (doc == null) return failure!;

        var requireDocument = ToolArguments.GetString(request.Arguments, "requireDocument").Trim();
        if (Protocol.CheckRequireDocument(requireDocument, required: true) is { } requireProblem)
            return Support.Fail(request, requireProblem);

        if (Support.WriteGuard(doc, request) is { } blocked) return blocked;

        string? panelId = null;
        var selector = ToolArguments.GetString(request.Arguments, "panel");
        if (!string.IsNullOrWhiteSpace(selector))
        {
            var panel = PanelSchematicsModel.ResolvePanel(doc, selector, out var panelError);
            if (panel == null) return Support.Fail(request, panelError!);
            panelId = panel.Id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var entry = PluginAutomation.Find(out var findError, out var findStatus, Protocol.TestApiVersion,
            "run its self test", "test the plugin by hand");
        if (entry == null) return Support.Fail(request, findError!, findStatus);

        var requestJson = Protocol.BuildSelfTestRequest(requireDocument, panelId,
            ToolArguments.GetBool(request.Arguments, "allowWorkshared"));

        // The plugin commits inside a TransactionGroup it always rolls back: keep that net-zero change out of the
        // checkpoint, plan and graph trackers, as revit_export_view_image does.
        PluginAutomationProtocol.Answer answer;
        using (TemporaryModelChanges.Begin())
            answer = PluginAutomation.Call(entry, uiapp, requestJson);

        var warnings = Protocol.SelfTestWarnings(answer);
        return Result(request, entry, answer, warnings, sw);
    }

    /// <summary>The request's project document, which must be the active one: the plugin works on the active document.</summary>
    private static Autodesk.Revit.DB.Document? ActiveProject(UIApplication uiapp, McpToolRequest request, out McpToolResult? failure)
    {
        var target = ToolDocument.Resolve(uiapp, request, out failure);
        if (target == null) return null;
        var doc = target.Document;
        if (doc.IsFamilyDocument)
        {
            failure = Support.Fail(request, "The document is a family; open the project.", null);
            return null;
        }
        if (!target.IsActive)
        {
            failure = ToolDocument.ActiveRequired(request, "Testing through the PanelSchematics plugin", doc.Title);
            return null;
        }
        return doc;
    }

    private static McpToolResult Result(McpToolRequest request, PluginAutomation.Entry entry, PluginAutomationProtocol.Answer answer,
        List<string> warnings, Stopwatch sw)
    {
        if (answer.ApiVersion is { } reported && reported != entry.ApiVersion)
            warnings.Add($"The plugin reported API version {reported}, its type says {entry.ApiVersion}.");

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
