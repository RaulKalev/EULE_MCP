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
        => Task.FromResult(LightCalcsExecutor.Run(uiapp, request, LightCalcsProtocol.RunRequest(request.Arguments), LightCalcsProtocol.RunVersionFor(request.Arguments)));
}

/// <summary>revit_lightcalcs_set_zones: the escape routes and open areas that emergency lighting is judged on.</summary>
public sealed class LightCalcsSetZonesTool : IRevitMcpTool
{
    public string Name => "revit_lightcalcs_set_zones";
    public string Description =>
        "Adds, changes, removes or lists the escape routes and open areas (EN 1838) of a LightCalcs area. Saved in the plugin; the model does not change.";
    // The zones are in the plugin's own area file, not in the model
    public ToolPermission Permission => ToolPermission.DirectEdit;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(LightCalcsExecutor.Run(uiapp, request, LightCalcsProtocol.SetZonesRequest(request.Arguments), LightCalcsProtocol.ZonesApiVersion));
}

/// <summary>revit_lightcalcs_try_layout: calculates ways to place a luminaire type in a room without placing anything.</summary>
public sealed class LightCalcsTryLayoutTool : IRevitMcpTool
{
    public string Name => "revit_lightcalcs_try_layout";
    public string Description =>
        "Calculates up to 12 layouts of a luminaire type in one room without placing anything, in the LightCalcs plugin. Saves nothing: no area, " +
        "no element. Refuses and lists what only the user can decide.";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(LightCalcsExecutor.Run(uiapp, request, LightCalcsProtocol.TryLayoutRequest(request.Arguments), LightCalcsProtocol.TrialApiVersion));
}

/// <summary>revit_lightcalcs_job: the state of a started calculation, or its cancellation.</summary>
public sealed class LightCalcsJobTool : IRevitMcpTool
{
    public string Name => "revit_lightcalcs_job";
    public string Description => "The state of a LightCalcs calculation started with revit_lightcalcs_run or revit_lightcalcs_try_layout, or its cancellation. The model does not change.";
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

/// <summary>revit_lightcalcs_set_light_file: gives a luminaire type the IES or LDT file the user named.</summary>
public sealed class LightCalcsSetLightFileTool : IRevitMcpTool
{
    public string Name => "revit_lightcalcs_set_light_file";
    public string Description =>
        "Gives a luminaire type the IES or LDT file the user named, in every LightCalcs area of the project. Saved in the plugin; the model does not change.";
    // The file choice is the plugin's own setting, not the model's
    public ToolPermission Permission => ToolPermission.DirectEdit;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(LightCalcsExecutor.Run(uiapp, request, LightCalcsProtocol.SetLightFileRequest(
            ToolArguments.GetString(request.Arguments, "type"),
            ToolArguments.GetString(request.Arguments, "path"),
            request.Arguments.TryGetValue("turnDeg", out var turn) && turn != null ? ToolArguments.GetInt(request.Arguments, "turnDeg", -1) : null,
            ToolArguments.GetString(request.Arguments, "category")), LightCalcsProtocol.LightFileApiVersion));
}
