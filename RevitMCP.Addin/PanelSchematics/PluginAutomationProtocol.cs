using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RevitMCP.Addin.PanelSchematics;

/// <summary>
/// The request and answer of the PanelSchematics plugin's automation API (PanelSchematics repo,
/// <c>NameDrawings/Automation/PanelSchematicsAutomation.cs</c>, docs/ai-automation-api.md). The connector calls
/// <c>string Run(UIApplication, string)</c> by reflection, so only JSON text crosses between the two add-ins. No Revit
/// API here, so it is unit-tested.
/// </summary>
public static class PluginAutomationProtocol
{
    public const string AssemblyName = "PanelSchematicsV2";
    public const string TypeName = "PanelSchematics.Automation.PanelSchematicsAutomation";
    public const string RunMethod = "Run";
    public const string ApiVersionField = "ApiVersion";

    /// <summary>The plugin API version this connector speaks. A newer plugin keeps the version-1 request working.</summary>
    public const int RequiredApiVersion = 1;

    public const string OpDraw = "draw";
    public const string OpUpdateValues = "updateValues";
    public const string OpCreatePages = "createPages";

    public static readonly IReadOnlyList<string> DrawOperations = new[] { OpDraw, OpUpdateValues };
    public static readonly IReadOnlyList<string> ConflictChoices = new[] { "stop", "useTable" };

    /// <summary>The operation name the plugin expects, from what a caller typed; null when it is none of them.</summary>
    public static string? NormaliseOperation(string? text, IReadOnlyList<string> allowed, string fallback)
    {
        var value = (text ?? string.Empty).Trim();
        if (value.Length == 0) return fallback;
        return allowed.FirstOrDefault(op => string.Equals(op, value, StringComparison.OrdinalIgnoreCase)
                                            || string.Equals(op, value.Replace("_", string.Empty), StringComparison.OrdinalIgnoreCase));
    }

    public static string? NormaliseConflict(string? text) => NormaliseOperation(text, ConflictChoices, "stop");

    /// <summary>Why the plugin's version cannot take the request, or null when it can.</summary>
    public static string? CheckApiVersion(int? pluginVersion)
    {
        if (pluginVersion == null)
            return "The PanelSchematics plugin does not report an automation API version. Update the plugin.";
        return pluginVersion < RequiredApiVersion
            ? $"The PanelSchematics plugin's automation API is version {pluginVersion}; the connector needs {RequiredApiVersion}. Update the plugin."
            : null;
    }

    public static string BuildRequest(string operation, string panel, JToken? rows, string? onDrawingConflict, bool dryRun)
    {
        var request = new JObject
        {
            ["operation"] = operation,
            ["panel"] = panel,
            ["dryRun"] = dryRun
        };
        if (rows != null && rows.Type != JTokenType.Null)
            request["rows"] = rows.DeepClone();
        if (!string.IsNullOrEmpty(onDrawingConflict))
            request["onDrawingConflict"] = onDrawingConflict;
        return request.ToString(Formatting.None);
    }

    public sealed class Answer
    {
        public bool Ok { get; init; }
        public string Status { get; init; } = string.Empty;
        public string Message { get; init; } = string.Empty;
        public int? ApiVersion { get; init; }
        /// <summary>The whole answer, for the tool result.</summary>
        public JObject Data { get; init; } = new();
        public IReadOnlyList<string> Notices { get; init; } = Array.Empty<string>();
        public int ConflictCount { get; init; }
    }

    /// <summary>Reads the plugin's answer; an answer that is not a JSON object becomes a failed one.</summary>
    public static Answer ParseAnswer(string? json)
    {
        JObject data;
        try
        {
            data = string.IsNullOrWhiteSpace(json) ? new JObject() : JObject.Parse(json!);
        }
        catch (JsonException ex)
        {
            return new Answer { Ok = false, Status = "failed", Message = "The PanelSchematics plugin returned an answer that is not JSON: " + ex.Message };
        }

        var status = data.Value<string>("status") ?? string.Empty;
        var message = data.Value<string>("message") ?? string.Empty;
        if (status.Length == 0 && message.Length == 0)
            return new Answer { Ok = false, Status = "failed", Message = "The PanelSchematics plugin returned an empty answer.", Data = data };

        return new Answer
        {
            Ok = data["ok"]?.Type == JTokenType.Boolean && data.Value<bool>("ok"),
            Status = status,
            Message = message,
            ApiVersion = data["apiVersion"]?.Type == JTokenType.Integer ? data.Value<int>("apiVersion") : null,
            Data = data,
            Notices = (data["notices"] as JArray)?.Select(t => t.Type == JTokenType.String ? (string)t! : t.ToString(Formatting.None)).ToList()
                      ?? new List<string>(),
            ConflictCount = (data["conflicts"] as JArray)?.Count ?? 0
        };
    }

    /// <summary>The tool status for a plugin status: null for a success the caller reports as such.</summary>
    public static string? ToolStatus(Answer answer) => answer.Status switch
    {
        "done" or "dry_run" or "nothing" => answer.Ok ? null : "failed",
        "conflicts" => "drawing_conflicts",
        "refused" => "validation_failed",
        _ => answer.Ok ? null : "plugin_failed"
    };
}
