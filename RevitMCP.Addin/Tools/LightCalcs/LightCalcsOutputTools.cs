using Autodesk.Revit.UI;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.LightCalcs;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools.LightCalcs;

/// <summary>revit_lightcalcs_report: writes the PDF report of the plugin's report dialog.</summary>
public sealed class LightCalcsReportTool : IRevitMcpTool
{
    public string Name => "revit_lightcalcs_report";
    public string Description =>
        "Writes the LightCalcs plugin's PDF report of calculated areas to disk, as its report dialog does. The model and the areas do not change.";
    // It can replace a file the user agreed to replace
    public ToolPermission Permission => ToolPermission.DirectEdit;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(LightCalcsExecutor.Run(uiapp, request, LightCalcsProtocol.ReportRequest(request.Arguments), LightCalcsProtocol.OutputApiVersion));
}

/// <summary>revit_lightcalcs_preview_draw: what drawing an area's results in a plan view, or removing them, would do.</summary>
public sealed class LightCalcsPreviewDrawTool : IRevitMcpTool
{
    public string Name => "revit_lightcalcs_preview_draw";
    public string Description => "Tells what revit_lightcalcs_draw would draw in or remove from a plan view, WITHOUT changing anything.";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(LightCalcsExecutor.Run(uiapp, request, LightCalcsProtocol.DrawRequest(request.Arguments, true), LightCalcsProtocol.OutputApiVersion));
}

/// <summary>revit_lightcalcs_draw: draws an area's results into a plan view, or removes the drawing.</summary>
public sealed class LightCalcsDrawTool : IRevitMcpTool
{
    public string Name => "revit_lightcalcs_draw";
    public string Description =>
        "Draws a LightCalcs area's results into a plan view as coloured filled regions with the zones on top (requires approval), replacing " +
        "what LightCalcs drew there before, or removes that drawing (remove=true). One Undo step. Run the preview first.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Electrical;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(LightCalcsExecutor.Run(uiapp, request, LightCalcsProtocol.DrawRequest(request.Arguments, false), LightCalcsProtocol.OutputApiVersion));
}
