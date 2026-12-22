using Autodesk.Revit.UI;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.LightCalcs;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools.LightCalcs;

/// <summary>revit_lightcalcs_run: starts a lighting calculation of rooms or of an existing LightCalcs area.</summary>
public sealed class LightCalcsRunTool : IRevitMcpTool
{
    public string Name => "revit_lightcalcs_run";
    public string Description =>
        "Starts a lighting calculation in the LightCalcs plugin for rooms (a new LightCalcs area) or an existing area, with the " +
        "settings given. Saves the area in the plugin; the model does not change. Refuses and lists what only the user can decide.";
    // The area is the plugin's own file, not the model
    public ToolPermission Permission => ToolPermission.DirectEdit;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(LightCalcsExecutor.Run(uiapp, request, LightCalcsProtocol.RunRequest(request.Arguments), LightCalcsProtocol.RunApiVersion));
}

/// <summary>revit_lightcalcs_job: the state of a started calculation, or its cancellation.</summary>
public sealed class LightCalcsJobTool : IRevitMcpTool
{
    public string Name => "revit_lightcalcs_job";
    public string Description => "The state of a LightCalcs calculation started with revit_lightcalcs_run, or its cancellation. The model does not change.";
    public ToolPermission Permission => ToolPermission.DirectEdit;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(LightCalcsExecutor.Run(uiapp, request, LightCalcsProtocol.JobRequest(
            ToolArguments.GetString(request.Arguments, "jobId"),
            ToolArguments.GetBool(request.Arguments, "cancel")), LightCalcsProtocol.RunApiVersion));
}

/// <summary>revit_lightcalcs_get_results: the values and verdicts of a calculation, per room and zone.</summary>
public sealed class LightCalcsGetResultsTool : IRevitMcpTool
{
    public string Name => "revit_lightcalcs_get_results";
    public string Description => "The results of a LightCalcs calculation per room and zone, with the plugin's own verdicts. Changes nothing.";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(LightCalcsExecutor.Run(uiapp, request, LightCalcsProtocol.GetResultsRequest(
            ToolArguments.GetString(request.Arguments, "jobId"),
            ToolArguments.GetString(request.Arguments, "area"),
            ToolArguments.GetString(request.Arguments, "mode")), LightCalcsProtocol.RunApiVersion));
}
