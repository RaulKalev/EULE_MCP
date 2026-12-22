using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RevitMCP.Addin.LightCalcs;

/// <summary>
/// The requests and answers of the LightCalcs plugin's automation API (repo RaulKalev/Revit.LightCalcs,
/// <c>Automation/LightCalcsAutomation.cs</c>, docs/ai-automation-api.md). The connector calls <c>string Run(UIApplication, string)</c>
/// by reflection, so only JSON text crosses between the two add-ins. No Revit API here, so it is unit-tested.
/// </summary>
public static class LightCalcsProtocol
{
    public const string AssemblyName = "LightCalcs";
    public const string TypeName = "LightCalcs.Automation.LightCalcsAutomation";
    public const string RunMethod = "Run";
    public const string ApiVersionField = "ApiVersion";

    /// <summary>The plugin API version the reading tools need. A newer plugin keeps these requests working.</summary>
    public const int RequiredApiVersion = 1;

    /// <summary>The plugin API version that calculates and gives results.</summary>
    public const int RunApiVersion = 2;

    /// <summary>The plugin API version that gives a luminaire type its light file.</summary>
    public const int LightFileApiVersion = 3;

    /// <summary>The plugin API version that calculates layouts without placing them.</summary>
    public const int TrialApiVersion = 4;

    /// <summary>The plugin API version that writes the PDF report and draws results in a view.</summary>
    public const int OutputApiVersion = 5;

    /// <summary>The plugin API version that sets an area's escape routes and open areas.</summary>
    public const int ZonesApiVersion = 6;

    public const string OpStatus = "status";
    public const string OpListRooms = "listRooms";
    public const string OpListLuminaires = "listLuminaires";
    public const string OpRun = "run";
    public const string OpJob = "job";
    public const string OpGetResults = "getResults";
    public const string OpSetLightFile = "setLightFile";
    public const string OpTryLayout = "tryLayout";
    public const string OpReport = "report";
    public const string OpDraw = "draw";
    public const string OpSetZones = "setZones";

    public static readonly string[] ReportFields = { "areas", "mode", "path", "language", "csv", "overwrite" };
    public static readonly string[] DrawFields = { "area", "mode", "view", "quantity", "zonesOnly", "remove" };
    public static readonly string[] SetZonesFields = { "area", "zones", "remove" };

    /// <summary>The fields of a run request. The plugin checks them, so a wrong one is refused in one place.</summary>
    public static readonly string[] RunFields =
    {
        "rooms", "level", "category", "areaName", "area", "mode", "gridSpacingM", "heightM", "borderM", "maintenanceFactor",
        "ceilingReflectance", "wallReflectance", "floorReflectance", "ceilingHeightM", "eyeHeightM",
        "requiredAverageLx", "requiredUniformity", "highestUgr", "utilisationProfile", "leaveOutTypes", "withoutVerdict", "zones"
    };

    /// <summary>The fields of a trial of layouts: its own, and a run's settings for normal lighting.</summary>
    public static readonly string[] TrialFields = new[] { "room", "type", "mountingHeightM", "rotationDeg", "keepTypes", "layouts" }
        .Concat(RunFields.Except(new[] { "rooms", "area", "areaName", "leaveOutTypes", "zones" })).ToArray();

    public static string StatusRequest() => new JObject { ["operation"] = OpStatus }.ToString(Formatting.None);

    public static string ListRoomsRequest(string? level, string? find, string? category)
    {
        var request = new JObject { ["operation"] = OpListRooms };
        Add(request, "level", level);
        Add(request, "find", find);
        Add(request, "category", category);
        return request.ToString(Formatting.None);
    }

    public static string ListLuminairesRequest(IEnumerable<string>? rooms, string? level, string? category, bool includeElementIds)
    {
        var request = new JObject { ["operation"] = OpListLuminaires };
        var wanted = (rooms ?? Array.Empty<string>()).Select(r => (r ?? string.Empty).Trim()).Where(r => r.Length > 0).ToArray();
        if (wanted.Length > 0) request["rooms"] = new JArray(wanted);
        Add(request, "level", level);
        Add(request, "category", category);
        if (includeElementIds) request["includeElementIds"] = true;
        return request.ToString(Formatting.None);
    }

    /// <summary>
    /// A run request with only the settings that were given: the plugin tells the others apart, and what the user has to
    /// decide comes back as missing. An empty leaveOutTypes is given (no type is left out); an empty text is not.
    /// </summary>
    public static string RunRequest(IReadOnlyDictionary<string, object?> arguments) => WithGiven(OpRun, RunFields, arguments);

    /// <summary>The plugin version a run needs: zones came later than the run itself, and an older plugin must not leave them out silently.</summary>
    public static int RunVersionFor(IReadOnlyDictionary<string, object?> arguments) =>
        JObject.Parse(RunRequest(arguments))["zones"] != null ? ZonesApiVersion : RunApiVersion;

    /// <summary>Zones to add, change or remove in an area; with neither, the plugin only lists them.</summary>
    public static string SetZonesRequest(IReadOnlyDictionary<string, object?> arguments) => WithGiven(OpSetZones, SetZonesFields, arguments);

    /// <summary>A trial of layouts, with only what was given, as for a run. An empty keepTypes is given (no luminaire stays).</summary>
    public static string TryLayoutRequest(IReadOnlyDictionary<string, object?> arguments) => WithGiven(OpTryLayout, TrialFields, arguments);

    /// <summary>A PDF report, with only what was given: the rest is as in the plugin's report dialog.</summary>
    public static string ReportRequest(IReadOnlyDictionary<string, object?> arguments) => WithGiven(OpReport, ReportFields, arguments);

    /// <summary>A drawing in a plan view or its removal; <paramref name="preview"/> only tells what would change.</summary>
    public static string DrawRequest(IReadOnlyDictionary<string, object?> arguments, bool preview)
    {
        var request = JObject.Parse(WithGiven(OpDraw, DrawFields, arguments));
        if (preview) request["preview"] = true;
        return request.ToString(Formatting.None);
    }

    private static string WithGiven(string operation, string[] fields, IReadOnlyDictionary<string, object?> arguments)
    {
        var request = new JObject { ["operation"] = operation };
        foreach (var name in fields)
        {
            if (!arguments.TryGetValue(name, out var value) || value == null) continue;
            var token = value as JToken ?? JToken.FromObject(value);
            if (token.Type == JTokenType.Null || token.Type == JTokenType.String && string.IsNullOrWhiteSpace((string?)token)) continue;
            request[name] = token;
        }
        return request.ToString(Formatting.None);
    }

    public static string JobRequest(string? jobId, bool cancel)
    {
        var request = new JObject { ["operation"] = OpJob };
        Add(request, "jobId", jobId);
        if (cancel) request["cancel"] = true;
        return request.ToString(Formatting.None);
    }

    public static string GetResultsRequest(string? jobId, string? area, string? mode)
    {
        var request = new JObject { ["operation"] = OpGetResults };
        Add(request, "jobId", jobId);
        Add(request, "area", area);
        Add(request, "mode", mode);
        return request.ToString(Formatting.None);
    }

    /// <summary>A light file for a type. The turn is sent only when given, so the type keeps the one it has.</summary>
    public static string SetLightFileRequest(string? type, string? path, int? turnDeg, string? category)
    {
        var request = new JObject { ["operation"] = OpSetLightFile };
        Add(request, "type", type);
        Add(request, "path", path);
        if (turnDeg != null) request["turnDeg"] = turnDeg;
        Add(request, "category", category);
        return request.ToString(Formatting.None);
    }

    private static void Add(JObject request, string name, string? value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length > 0) request[name] = text;
    }

    /// <summary>Why no loaded build can answer: the plugin is missing, or older than its automation API.</summary>
    public static string Unavailable(bool pluginLoaded) => pluginLoaded
        ? "The loaded LightCalcs plugin has no automation API. Ask the user to load a newer build."
        : "The LightCalcs plugin is not loaded in this Revit session. Ask the user to load it.";

    /// <summary>Why the plugin's version cannot take the request, or null when it can.</summary>
    public static string? CheckApiVersion(int pluginVersion, int required = RequiredApiVersion) => pluginVersion >= required
        ? null
        : $"The LightCalcs plugin's automation API is version {pluginVersion}; this tool needs {required}. Ask the user to load a newer build.";

    /// <summary>Reads the plugin's answer. <c>toolStatus</c> is null on success; an answer that is not a JSON object is a failure.</summary>
    public static (JObject Data, string Message, string? ToolStatus) ParseAnswer(string? json)
    {
        JObject data;
        try { data = JObject.Parse(json ?? string.Empty); }
        catch (JsonException) { return (new JObject(), "The LightCalcs plugin returned an answer that is not JSON.", "plugin_failed"); }

        var message = data["message"]?.Type == JTokenType.String ? (string)data["message"]! : string.Empty;
        var ok = data["ok"]?.Type == JTokenType.Boolean && (bool)data["ok"]!;
        var refused = data["status"]?.Type == JTokenType.String && (string?)data["status"] == "refused";
        return (data, message.Length > 0 ? message : ok ? "Done." : "The LightCalcs plugin gave no reason.",
            ok ? null : refused ? "validation_failed" : "plugin_failed");
    }

    /// <summary>What an answer means for the next step: nothing is calculated without a light file, and the open window owns the areas.</summary>
    public static List<string> Warnings(JObject data)
    {
        var warnings = new List<string>();
        if (data["typesWithoutUsableLightFile"] is JArray { Count: > 0 } missing)
            warnings.Add($"{missing.Count} luminaire type(s) have no usable light file (IES or LDT) and cannot be calculated: " +
                         string.Join("; ", missing.Select(t => t.ToString())) + ". Ask the user for the file; never assume one.");
        if (data["missing"] is JArray { Count: > 0 })
            warnings.Add("Ask the user for everything in 'missing' at once; never choose the values yourself.");
        if (data["areasToCalculateAgain"] is JArray { Count: > 0 } outdated)
            warnings.Add("The results of these areas are now outdated: " + string.Join("; ", outdated.Select(a => a.ToString())) + ". Tell the user; calculate them again only if asked.");
        if (data["results"]?.Type == JTokenType.String && (string?)data["results"] == "Outdated")
            warnings.Add("These results are outdated: the area changed or was calculated again after them. Do not present them as current.");
        if (data["areas"] is JArray reported && data["report"]?.Type == JTokenType.Boolean)
        {
            var old = reported.OfType<JObject>().Where(a => (string?)a["results"] == "Outdated").Select(a => a["name"] + " (" + a["mode"] + ")").ToArray();
            if (old.Length > 0) warnings.Add("Outdated results in the report, without verdicts: " + string.Join("; ", old) + ". Tell the user; calculate them again and write a new report if they want.");
        }
        if (data["notes"] is JArray notes && data["viewId"] != null)
            warnings.AddRange(notes.Select(n => n.ToString()));
        if (data["trial"]?.Type == JTokenType.Boolean && (bool)data["trial"]! && data["layouts"] is JArray { Count: > 0 })
            warnings.Add("These layouts are calculated, not placed: nothing is in the model. Show the user the ones that pass and let them choose before placing one.");
        if (data["unloadedLinks"]?.Type == JTokenType.Integer && (int)data["unloadedLinks"]! > 0)
            warnings.Add($"{data["unloadedLinks"]} link(s) are not loaded, so their rooms are missing.");
        if (data["notEnclosed"]?.Type == JTokenType.Integer && (int)data["notEnclosed"]! > 0)
            warnings.Add($"{data["notEnclosed"]} room(s) are left out: their walls do not close around them.");
        if (data["windowOpen"]?.Type == JTokenType.Boolean && (bool)data["windowOpen"]!)
            warnings.Add("The LightCalcs window is open: its latest edits may not be in these values yet.");
        return warnings;
    }
}
