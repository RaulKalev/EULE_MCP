using System.ComponentModel;
using ModelContextProtocol.Server;
using RevitMCP.Core.Models;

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
        [Description("Rooms by key, number, \"number name\" or name from revit_lightcalcs_list_rooms. Default: every room of the level.")] string[]? rooms = null,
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

    [McpServerTool(Name = "revit_lightcalcs_set_light_file"),
     Description("Gives a luminaire type (valgusti tüüp) the IES or LDT light file (valgusfail) the user named, as choosing it in the LightCalcs window does: it then holds in every area of the project. ONLY with a file the user gave or confirmed for this type: never search for, pick or guess one, and never use another product's file. Unusable files are refused with the reason. Show the user fileSays (the luminaire named in the file), replacedPath, areasToCalculateAgain (their results are now outdated) and notes (direction, mounting). Refused while the plugin's window is open or a calculation runs. The Revit model does not change.")]
    public async Task<string> LightCalcsSetLightFile(
        [Description("Luminaire type, \"Family : Type\", from revit_lightcalcs_list_luminaires, or another one loaded in the model.")] string type,
        [Description("Full path of the .ies or .ldt file on the user's computer, from the user.")] string path,
        [Description("Turn of the light about the luminaire's axis: 0, 90, 180 or 270. Default: the type keeps the turn it has. Matters when the light is not the same in all directions; from the user.")] int? turnDeg = null,
        [Description(LightCalcsCategoryDescription)] string? category = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["type"] = type,
            ["path"] = path,
            ["turnDeg"] = turnDeg,
            ["category"] = category ?? string.Empty,
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_lightcalcs_set_light_file", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_lightcalcs_run"),
     Description("Starts a lighting calculation (valgusarvutus) in the LightCalcs plugin and answers at once with a jobId; follow it with revit_lightcalcs_job, then revit_lightcalcs_get_results. Give rooms (makes a new LightCalcs area, which the plugin's window then shows) or area (calculates an existing one again from the model as it is now, keeping what you do not give). NEVER choose mode, spacing, height, maintenance factor, required values or light files yourself: pass only what the user said. Without them nothing is calculated and the answer lists all of them in missing and typesWithoutUsableLightFile: ask the user once for everything. Show the user settings.notGiven (values taken from the area or the plugin's starting values) and notes. Refused while the plugin's window is open. The Revit model does not change.")]
    public async Task<string> LightCalcsRun(
        [Description("Rooms by key, number, \"number name\" or name from revit_lightcalcs_list_rooms: one new area is made of them. Rooms on different floors need separate areas.")] string[]? rooms = null,
        [Description("Instead of rooms: id or name of an existing area from revit_lightcalcs_status.")] string? area = null,
        [Description("Emergency (EN 1838, direct light only) or Normal (EN 12464-1, with reflections and UGR). Required with rooms and for an area with both.")] string? mode = null,
        [Description("Distance between calculation points, m (0.1-10).")] double? gridSpacingM = null,
        [Description("Height of the points above the floor, m (0-10): 0 = floor, for escape routes.")] double? heightM = null,
        [Description("Strip along the walls without points, m (0-10).")] double? borderM = null,
        [Description("Maintenance factor 0.01-1, from the user.")] double? maintenanceFactor = null,
        [Description("Normal only: required average illuminance, lx, from the user.")] double? requiredAverageLx = null,
        [Description("Normal only: required uniformity U0 (0.01-1), from the user.")] double? requiredUniformity = null,
        [Description("Normal only: highest UGR allowed (10-40), from the user.")] double? highestUgr = null,
        [Description("Normal only: what the rooms are used for, printed with the required values.")] string? utilisationProfile = null,
        [Description("Normal only: ceiling reflectance 0-0.95.")] double? ceilingReflectance = null,
        [Description("Normal only: wall reflectance 0-0.95.")] double? wallReflectance = null,
        [Description("Normal only: floor reflectance 0-0.95.")] double? floorReflectance = null,
        [Description("Normal only: ceiling height above the floor, m (1-50). Default: the room's highest ceiling luminaire.")] double? ceilingHeightM = null,
        [Description("Normal only: height of the observers' eyes for UGR, m (0.5-3).")] double? eyeHeightM = null,
        [Description("Luminaire types (\"Family : Type\") that take no part, e.g. normal luminaires in an emergency calculation. [] = every type takes part.")] string[]? leaveOutTypes = null,
        [Description("true only when the user agreed to values without a pass or fail: the maintenance factor and required values may then be missing.")] bool withoutVerdict = false,
        [Description("With rooms: level name; default: any level.")] string? level = null,
        [Description(LightCalcsCategoryDescription)] string? category = null,
        [Description("With rooms: the new area's name. Default: the rooms' names.")] string? areaName = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["rooms"] = rooms,
            ["area"] = area,
            ["mode"] = mode,
            ["gridSpacingM"] = gridSpacingM,
            ["heightM"] = heightM,
            ["borderM"] = borderM,
            ["maintenanceFactor"] = maintenanceFactor,
            ["requiredAverageLx"] = requiredAverageLx,
            ["requiredUniformity"] = requiredUniformity,
            ["highestUgr"] = highestUgr,
            ["utilisationProfile"] = utilisationProfile,
            ["ceilingReflectance"] = ceilingReflectance,
            ["wallReflectance"] = wallReflectance,
            ["floorReflectance"] = floorReflectance,
            ["ceilingHeightM"] = ceilingHeightM,
            ["eyeHeightM"] = eyeHeightM,
            ["leaveOutTypes"] = leaveOutTypes,
            ["withoutVerdict"] = withoutVerdict,
            ["level"] = level,
            ["category"] = category,
            ["areaName"] = areaName,
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_lightcalcs_run", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_lightcalcs_try_layout", ReadOnly = true),
     Description("Finds a luminaire layout (valgustite paigutus) for ONE room: LightCalcs calculates up to 12 layouts of a luminaire type for Normal lighting WITHOUT placing anything in the model or saving an area, and judges each against the user's required values. Answers at once with a jobId; read the layouts with revit_lightcalcs_job waitSeconds=25: lux, uniformity, UGR, verdict and checks per layout, and place (typeId, points in mm, what the family stands on) for those that do not fail. Pass only what the user said for type, mounting height, spacing, height, maintenance factor, required values and keepTypes; what is missing is listed: ask once for everything. The layouts are yours to vary: start with a few column and row counts, then narrow down to the fewest luminaires that pass; stop after 4 calls and tell the user what limits it. Then let the user choose, place that one layout (docs/lightcalcs.md) and check it with revit_lightcalcs_run.")]
    public async Task<string> LightCalcsTryLayout(
        [Description("The room, by key, number, \"number name\" or name from revit_lightcalcs_list_rooms.")] string room,
        [Description("JSON array of 1-12 layouts: {\"columns\":3,\"rows\":2} (columns along the longest wall, rows across, evenly with half a step to the walls) or {\"points\":[{\"x\":1.5,\"y\":2}]} in metres.")] string layouts,
        [Description("Luminaire type \"Family : Type\" loaded in the model, from the user. It needs a light file (revit_lightcalcs_set_light_file).")] string? type = null,
        [Description("Height of the luminaires' insertion points above the floor, m, from the user or the model's ceiling.")] double? mountingHeightM = null,
        [Description("Turn of the luminaires in plan, degrees counter-clockwise from the way the family is drawn. Default 0.")] double? rotationDeg = null,
        [Description("Luminaire types already in the room that stay and light it together with the new ones; [] = none. From the user when the room has luminaires.")] string[]? keepTypes = null,
        [Description("Normal, the default: trial layouts are for normal lighting (EN 12464-1) only.")] string? mode = null,
        [Description("Distance between calculation points, m (0.1-10).")] double? gridSpacingM = null,
        [Description("Height of the calculation points above the floor, m (0-10).")] double? heightM = null,
        [Description("Strip along the walls without points, m (0-10).")] double? borderM = null,
        [Description("Maintenance factor 0.01-1, from the user.")] double? maintenanceFactor = null,
        [Description("Required average illuminance, lx, from the user.")] double? requiredAverageLx = null,
        [Description("Required uniformity U0 (0.01-1), from the user.")] double? requiredUniformity = null,
        [Description("Highest UGR allowed (10-40), from the user.")] double? highestUgr = null,
        [Description("Ceiling reflectance 0-0.95.")] double? ceilingReflectance = null,
        [Description("Wall reflectance 0-0.95.")] double? wallReflectance = null,
        [Description("Floor reflectance 0-0.95.")] double? floorReflectance = null,
        [Description("Ceiling height above the floor, m (1-50). Default: the luminaires' height.")] double? ceilingHeightM = null,
        [Description("Height of the observers' eyes for UGR, m (0.5-3).")] double? eyeHeightM = null,
        [Description("true only when the user agreed to values without a pass or fail.")] bool withoutVerdict = false,
        [Description("Level name; default: any level.")] string? level = null,
        [Description(LightCalcsCategoryDescription)] string? category = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(layouts, "layouts", out var parsedLayouts, out var layoutsError)) return FormatBridgeError(layoutsError!);
        var args = new Dictionary<string, object?>
        {
            ["room"] = room,
            ["layouts"] = parsedLayouts,
            ["type"] = type,
            ["mountingHeightM"] = mountingHeightM,
            ["rotationDeg"] = rotationDeg,
            ["keepTypes"] = keepTypes,
            ["mode"] = mode,
            ["gridSpacingM"] = gridSpacingM,
            ["heightM"] = heightM,
            ["borderM"] = borderM,
            ["maintenanceFactor"] = maintenanceFactor,
            ["requiredAverageLx"] = requiredAverageLx,
            ["requiredUniformity"] = requiredUniformity,
            ["highestUgr"] = highestUgr,
            ["ceilingReflectance"] = ceilingReflectance,
            ["wallReflectance"] = wallReflectance,
            ["floorReflectance"] = floorReflectance,
            ["ceilingHeightM"] = ceilingHeightM,
            ["eyeHeightM"] = eyeHeightM,
            ["withoutVerdict"] = withoutVerdict,
            ["level"] = level,
            ["category"] = category,
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_lightcalcs_try_layout", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_lightcalcs_job"),
     Description("State of a LightCalcs calculation (revit_lightcalcs_run) or trial of layouts (revit_lightcalcs_try_layout, whose layouts it returns when completed): running (progressPercent), canceling, completed, canceled or failed, with warnings and savedInArea. waitSeconds (max 25) holds the call until it ends, so call it once per wait instead of polling. cancel=true stops it. While the plugin's window is open the results wait; calling this after the user closed it saves them in the area. Then read a run's values with revit_lightcalcs_get_results.")]
    public async Task<string> LightCalcsJob(
        [Description("The jobId from revit_lightcalcs_run or revit_lightcalcs_try_layout. Default: the last one started in this Revit session.")] string? jobId = null,
        [Description("Stop the calculation. The area keeps the results it had.")] bool cancel = false,
        [Description("Hold the call up to this many seconds (max 25) until the calculation ends.")] int waitSeconds = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["jobId"] = jobId ?? string.Empty, ["cancel"] = cancel, ["document"] = document ?? string.Empty };
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(waitSeconds, 0, 25));
        var result = await pipeClient.SendAsync("revit_lightcalcs_job", args, cancellationToken);
        args["cancel"] = false;
        while (LightCalcsJobRuns(result) && DateTimeOffset.UtcNow < deadline)
        {
            try { await Task.Delay(1000, cancellationToken); }
            catch (OperationCanceledException) { break; }
            var next = await pipeClient.SendAsync("revit_lightcalcs_job", args, cancellationToken);
            // Revit can be busy for a moment: the last known state is still true
            if (!next.Success) break;
            result = next;
        }
        return FormatResult(result);
    }

    private static bool LightCalcsJobRuns(McpToolResult result) =>
        result.Success && result.Data is Newtonsoft.Json.Linq.JToken data && data.SelectToken("result.state")?.ToString() is "running" or "canceling";

    [McpServerTool(Name = "revit_lightcalcs_get_results", ReadOnly = true),
     Description("Results of a LightCalcs calculation: per room the average, lowest and highest illuminance (lx) and uniformity, for Normal lighting also UGR, the plugin's verdict (Pass | Fail | NotAssessed with reason) and each check against the required value; for Emergency lighting the zones (escape routes, open areas, places, equipment) with their EN 1838 checks. Give jobId, or area (with mode when it has both lightings). results = Outdated means the area changed afterwards: calculate again. Report the plugin's values and verdicts as they are; never compute or judge illuminance yourself. Changes nothing.")]
    public async Task<string> LightCalcsGetResults(
        [Description("The jobId from revit_lightcalcs_run.")] string? jobId = null,
        [Description("Instead of jobId: id or name of an area from revit_lightcalcs_status.")] string? area = null,
        [Description("With area: Emergency or Normal, needed when both have results.")] string? mode = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["jobId"] = jobId ?? string.Empty,
            ["area"] = area ?? string.Empty,
            ["mode"] = mode ?? string.Empty,
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_lightcalcs_get_results", args, cancellationToken));
    }
}
