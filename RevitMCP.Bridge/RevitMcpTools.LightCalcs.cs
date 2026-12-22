using System.ComponentModel;
using ModelContextProtocol.Server;

namespace RevitMCP.Bridge;

/// <summary>Lighting calculations through the LightCalcs plugin (docs/lightcalcs.md).</summary>
internal sealed partial class RevitMcpTools
{
    private const string LightCalcsCategoryDescription =
        "Revit category of the luminaires, e.g. OST_LightingFixtures. Default: the one LightCalcs uses in this project.";

    [McpServerTool(Name = "revit_lightcalcs_status", ReadOnly = true),
     Description("Lighting calculation plugin LightCalcs (valgusarvutus, lux, UGR, emergency lighting): whether it is loaded in this Revit, which build answers, whether its window is open, and the project's calculation areas with their rooms and, per lighting (Emergency | Normal), whether results are NotCalculated, Current or Outdated. Changes nothing. Call it first.")]
    public async Task<string> LightCalcsStatus(
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_lightcalcs_status", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_lightcalcs_list_rooms", ReadOnly = true),
     Description("Lists the Revit rooms of a level for a lighting calculation, from the open model and its loaded links, as LightCalcs reads them: key, number, name, level, areaM2, link, and the number of luminaires in each (null when the room has no usable outline). Without level: the active floor plan's; when the active view is no plan, the answer lists the levels to choose from. Changes nothing.")]
    public async Task<string> LightCalcsListRooms(
        [Description("Level name, whole or a part only one level has; * = every level. Default: the active floor plan's level.")] string? level = null,
        [Description("Only rooms with this text in their number or name.")] string? find = null,
        [Description(LightCalcsCategoryDescription)] string? category = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["level"] = level ?? string.Empty,
            ["find"] = find ?? string.Empty,
            ["category"] = category ?? string.Empty,
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_lightcalcs_list_rooms", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_lightcalcs_list_luminaires", ReadOnly = true),
     Description("Lists the luminaire types in rooms for a lighting calculation, as LightCalcs has them: count, mounting, and the light file (IES or LDT: path, usable, format, fluxLm), plus the luminaires per room and typesWithoutUsableLightFile. Types without a usable file cannot be calculated: ask the user for the file, never assume one. Changes nothing.")]
    public async Task<string> LightCalcsListLuminaires(
        [Description("Rooms by key, number or \"number name\" from revit_lightcalcs_list_rooms. Default: every room of the level.")] string[]? rooms = null,
        [Description("Level name; * = every level. Default: with rooms, any level; without, the active floor plan's.")] string? level = null,
        [Description(LightCalcsCategoryDescription)] string? category = null,
        [Description("Add the luminaires' element ids to each type. Default false.")] bool includeElementIds = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["rooms"] = rooms ?? [],
            ["level"] = level ?? string.Empty,
            ["category"] = category ?? string.Empty,
            ["includeElementIds"] = includeElementIds,
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_lightcalcs_list_luminaires", args, cancellationToken));
    }
}
