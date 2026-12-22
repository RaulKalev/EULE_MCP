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

    /// <summary>The plugin API version these tools need. A newer plugin keeps these requests working.</summary>
    public const int RequiredApiVersion = 1;

    public const string OpStatus = "status";
    public const string OpListRooms = "listRooms";
    public const string OpListLuminaires = "listLuminaires";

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
    public static string? CheckApiVersion(int pluginVersion) => pluginVersion >= RequiredApiVersion
        ? null
        : $"The LightCalcs plugin's automation API is version {pluginVersion}; the connector needs {RequiredApiVersion}. Ask the user to load a newer build.";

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
        if (data["unloadedLinks"]?.Type == JTokenType.Integer && (int)data["unloadedLinks"]! > 0)
            warnings.Add($"{data["unloadedLinks"]} link(s) are not loaded, so their rooms are missing.");
        if (data["notEnclosed"]?.Type == JTokenType.Integer && (int)data["notEnclosed"]! > 0)
            warnings.Add($"{data["notEnclosed"]} room(s) are left out: their walls do not close around them.");
        if (data["windowOpen"]?.Type == JTokenType.Boolean && (bool)data["windowOpen"]!)
            warnings.Add("The LightCalcs window is open: its latest edits may not be in these values yet.");
        return warnings;
    }
}
