using System.Diagnostics;
using System.Reflection;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.LightCalcs;
using RevitMCP.Addin.PanelSchematics;
using RevitMCP.Core.Models;
using Protocol = RevitMCP.Addin.LightCalcs.LightCalcsProtocol;

namespace RevitMCP.Addin.Tools.LightCalcs;

/// <summary>revit_lightcalcs_status: whether the plugin answers, and the areas it has stored for the project.</summary>
public sealed class LightCalcsStatusTool : IRevitMcpTool
{
    public string Name => "revit_lightcalcs_status";
    public string Description =>
        "Whether the LightCalcs plugin (lighting calculations) is loaded, which build answers, whether its window is open, and the " +
        "project's areas with the state of their results. Changes nothing.";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(LightCalcsExecutor.Run(uiapp, request, Protocol.StatusRequest()));
}

/// <summary>revit_lightcalcs_list_rooms: a level's rooms as LightCalcs reads them, with their luminaire counts.</summary>
public sealed class LightCalcsListRoomsTool : IRevitMcpTool
{
    public string Name => "revit_lightcalcs_list_rooms";
    public string Description =>
        "Lists the Revit rooms of a level (open model and loaded links) as LightCalcs reads them: key, number, name, area, luminaire " +
        "count. Changes nothing.";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(LightCalcsExecutor.Run(uiapp, request, Protocol.ListRoomsRequest(
            ToolArguments.GetString(request.Arguments, "level"),
            ToolArguments.GetString(request.Arguments, "find"),
            ToolArguments.GetString(request.Arguments, "category"))));
}

/// <summary>revit_lightcalcs_list_luminaires: the luminaire types in rooms and their light files.</summary>
public sealed class LightCalcsListLuminairesTool : IRevitMcpTool
{
    public string Name => "revit_lightcalcs_list_luminaires";
    public string Description =>
        "Lists the luminaire types in rooms with their count and light file (IES or LDT) as LightCalcs has them, and the types " +
        "without a usable file. Changes nothing.";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(LightCalcsExecutor.Run(uiapp, request, Protocol.ListLuminairesRequest(
            ToolArguments.GetStringArray(request.Arguments, "rooms"),
            ToolArguments.GetString(request.Arguments, "level"),
            ToolArguments.GetString(request.Arguments, "category"),
            ToolArguments.GetBool(request.Arguments, "includeElementIds"))));
}

internal static class LightCalcsExecutor
{
    /// <summary>Sends one request to the newest loaded LightCalcs build. It works on the active document, so another one is refused.</summary>
    public static McpToolResult Run(UIApplication uiapp, McpToolRequest request, string requestJson, int apiVersion = Protocol.RequiredApiVersion)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var failure);
        if (target == null) return failure!;
        if (!target.IsActive) return ToolDocument.ActiveRequired(request, "Working through the LightCalcs plugin", target.Document.Title);

        var candidates = LoadedPluginScan.Find(Protocol.AssemblyName, Protocol.TypeName, Protocol.RunMethod, Protocol.ApiVersionField,
            out var runs, out var pluginLoaded);
        var build = PluginCandidates.Choose(candidates, out var chosenBy);
        var problem = build == null ? Protocol.Unavailable(pluginLoaded) : Protocol.CheckApiVersion(build.ApiVersion, apiVersion);
        if (build == null || problem != null)
            return new McpToolResult { RequestId = request.RequestId, Success = false, Status = "plugin_unavailable", Message = problem! };

        string? answer;
        try
        {
            answer = runs[build].Invoke(null, new object[] { uiapp, requestJson }) as string;
        }
        catch (TargetInvocationException ex)
        {
            return new McpToolResult
            {
                RequestId = request.RequestId, Success = false, Status = "plugin_failed",
                Message = "The LightCalcs plugin failed: " + (ex.InnerException ?? ex).Message
            };
        }

        var (data, message, status) = Protocol.ParseAnswer(answer);
        var warnings = Protocol.Warnings(data);
        if (PluginCandidates.Warning(build, candidates, Protocol.AssemblyName) is { } several) warnings.Add(several);
        return new McpToolResult
        {
            RequestId = request.RequestId,
            Success = status == null,
            Status = status,
            Message = message,
            Data = new JObject { ["plugin"] = PluginCandidates.Describe(build, candidates, chosenBy), ["result"] = data },
            Warnings = warnings,
            DurationMs = sw.ElapsedMilliseconds
        };
    }
}
