using System.ComponentModel;
using ModelContextProtocol.Server;

namespace RevitMCP.Bridge;

/// <summary>
/// Create and rename user worksets, hide or show them in views (docs/worker-document.md), and delete project parameters
/// (docs/families-and-parameters.md).
/// </summary>
internal sealed partial class RevitMcpTools
{
    private const string WorksetRenamesDescription = "Renames: up to 50 of {workset (name or id), newName}.";

    private const string WorksetVisibilityDescription =
        "visible | hidden | useGlobalSetting (the view follows the workset's 'Visible in all views'). Needs viewIds.";

    private const string ParameterSelectorsDescription =
        "Up to 50 project parameters: names, shared-parameter GUIDs or parameterElementIds (as revit_list_project_parameters gives them).";

    [McpServerTool(Name = "revit_preview_create_worksets", ReadOnly = true),
     Description("Previews revit_create_worksets WITHOUT changing anything. Same arguments. Per name: create | exists | invalid | duplicate; ready is false when a name is invalid, and then nothing would be created.")]
    public async Task<string> PreviewCreateWorksets(
        [Description("New workset names (up to 50).")] string[] names,
        [Description("'Visible in all views' for the new worksets. Default true.")] bool visibleByDefault = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["names"] = ToJToken(names), ["visibleByDefault"] = visibleByDefault, ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_preview_create_worksets", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_create_worksets"),
     Description("Creates user worksets in a workshared document. An existing name is skipped; an invalid one (empty, or with one of \\:{}[]|;<>?`~) refuses the call. visibleByDefault=false clears 'Visible in all views'. Other users see them after a sync. One undo step. Requires approval; preview with revit_preview_create_worksets.")]
    public async Task<string> CreateWorksets(
        [Description("New workset names (up to 50).")] string[] names,
        [Description("'Visible in all views' for the new worksets. Default true.")] bool visibleByDefault = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["names"] = ToJToken(names), ["visibleByDefault"] = visibleByDefault, ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_create_worksets", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_rename_worksets", ReadOnly = true),
     Description("Previews revit_rename_worksets WITHOUT changing anything. Same arguments. Per rename: rename | unchanged | not_found | invalid | name_taken | owned_by_other | duplicate; ready is false when any is refused, and then nothing would be renamed.")]
    public async Task<string> PreviewRenameWorksets(
        [Description(WorksetRenamesDescription)] object[] renames,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["renames"] = ToJToken(renames), ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_preview_rename_worksets", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_rename_worksets"),
     Description("Renames user worksets. A workset owned by another user, a name another workset already has, or an invalid name refuses the call, and then nothing is renamed. One undo step. Requires approval; preview with revit_preview_rename_worksets.")]
    public async Task<string> RenameWorksets(
        [Description(WorksetRenamesDescription)] object[] renames,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["renames"] = ToJToken(renames), ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_rename_worksets", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_set_workset_visibility", ReadOnly = true),
     Description("Previews revit_set_workset_visibility WITHOUT changing anything. Same arguments. Lists each view's current visibility of the worksets and the views that would be skipped (not a view, owned by someone else, workset visibility controlled by its view template).")]
    public async Task<string> PreviewSetWorksetVisibility(
        [Description("Worksets (names or ids).")] string[] worksets,
        [Description("Views or view templates to change.")] long[]? viewIds = null,
        [Description(WorksetVisibilityDescription)] string? visibility = null,
        [Description("Set the worksets' 'Visible in all views' (true/false). Omit to leave it.")] bool? visibleByDefault = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = WorksetVisibilityArgs(worksets, viewIds, visibility, visibleByDefault);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_set_workset_visibility", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_set_workset_visibility"),
     Description("Hides or shows worksets in views or view templates (Visibility/Graphics > Worksets), and/or sets their 'Visible in all views' (visibleByDefault). A view whose template controls worksets is skipped with the template's id: set it on the template. Requires approval; preview with revit_preview_set_workset_visibility.")]
    public async Task<string> SetWorksetVisibility(
        [Description("Worksets (names or ids).")] string[] worksets,
        [Description("Views or view templates to change.")] long[]? viewIds = null,
        [Description(WorksetVisibilityDescription)] string? visibility = null,
        [Description("Set the worksets' 'Visible in all views' (true/false). Omit to leave it.")] bool? visibleByDefault = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = WorksetVisibilityArgs(worksets, viewIds, visibility, visibleByDefault);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_set_workset_visibility", args, cancellationToken));
    }

    private static Dictionary<string, object?> WorksetVisibilityArgs(string[] worksets, long[]? viewIds, string? visibility, bool? visibleByDefault)
    {
        var args = new Dictionary<string, object?>
        {
            ["worksets"] = ToJToken(worksets),
            ["viewIds"] = ToJToken(viewIds ?? []),
            ["visibility"] = visibility ?? string.Empty
        };
        if (visibleByDefault != null) args["visibleByDefault"] = visibleByDefault.Value;
        return args;
    }

    [McpServerTool(Name = "revit_preview_delete_parameters", ReadOnly = true),
     Description("Previews revit_delete_parameters without changing the model. Same arguments. Per parameter: action (delete | not_found | ambiguous | duplicate), method (deleteParameter, or removeBinding for a shared one), binding, categories, how many values would be lost, and the schedules and view filters that use it; ready is false when anything is refused, and then nothing would be deleted.")]
    public async Task<string> PreviewDeleteParameters(
        [Description(ParameterSelectorsDescription)] string[] parameters,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["parameters"] = ToJToken(parameters), ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_preview_delete_parameters", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_delete_parameters", Destructive = true),
     Description("DESTRUCTIVE: permanently removes project parameters like Manage > Project Parameters > Remove, with all of their values. A project (non-shared) parameter is deleted, with the schedule columns and view filter rules that use it; a shared parameter only loses its project binding, so it stays in the project and in the families that carry it. Always requires manual approval in Revit, which Direct Edit does not bypass. An unknown or ambiguous name refuses the call, and then nothing is deleted. Built-in and family parameters are out of scope; the shared parameter file is never changed. One undo step. Run revit_preview_delete_parameters first and show the user its list.")]
    public async Task<string> DeleteParameters(
        [Description(ParameterSelectorsDescription)] string[] parameters,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["parameters"] = ToJToken(parameters), ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_delete_parameters", args, cancellationToken));
    }
}
