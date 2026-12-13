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

    /// <summary>The plugin API version that added <see cref="OpSnapshot"/>, <see cref="OpSelfTest"/> and <c>requireDocument</c>.</summary>
    public const int TestApiVersion = 2;

    /// <summary>The shortest <c>requireDocument</c> the plugin accepts.</summary>
    public const int RequireDocumentMinLength = 3;

    public const string OpDraw = "draw";
    public const string OpUpdateValues = "updateValues";
    public const string OpCreatePages = "createPages";
    public const string OpSnapshot = "snapshot";
    public const string OpSelfTest = "selfTest";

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

    /// <summary>
    /// Why the plugin's version cannot take the request, or null when it can. <paramref name="requiredVersion"/> is
    /// <see cref="RequiredApiVersion"/> for draw and createPages, <see cref="TestApiVersion"/> for snapshot, selfTest and
    /// any request that carries requireDocument (an older plugin would ignore that guard).
    /// </summary>
    public static string? CheckApiVersion(int? pluginVersion, int requiredVersion = RequiredApiVersion)
    {
        if (pluginVersion == null)
            return "The PanelSchematics plugin does not report an automation API version. Update the plugin.";
        if (pluginVersion >= requiredVersion)
            return null;
        return requiredVersion >= TestApiVersion
            ? $"The PanelSchematics plugin's automation API is version {pluginVersion}; snapshot, selfTest and requireDocument need " +
              $"version {requiredVersion}. Update the plugin (Version2 with docs/automated-testing.md) and reload it in Revit."
            : $"The PanelSchematics plugin's automation API is version {pluginVersion}; the connector needs {requiredVersion}. Update the plugin.";
    }

    /// <summary>
    /// Why a requireDocument value cannot be sent, or null when it can. It must be given when
    /// <paramref name="required"/> (selfTest), and when given be at least <see cref="RequireDocumentMinLength"/> characters.
    /// </summary>
    public static string? CheckRequireDocument(string? requireDocument, bool required)
    {
        var value = (requireDocument ?? string.Empty).Trim();
        if (value.Length == 0)
            return required
                ? "requireDocument is required: a part of the test copy's file name or title (e.g. _AITEST). The plugin refuses " +
                  "when the active document does not contain it, so a live project is never tested."
                : null;
        return value.Length < RequireDocumentMinLength
            ? $"requireDocument must be at least {RequireDocumentMinLength} characters (a part of the active document's title or path)."
            : null;
    }

    /// <summary>
    /// A draw / updateValues / createPages request. Without <paramref name="requireDocument"/> it is the version-1
    /// request, unchanged.
    /// </summary>
    public static string BuildRequest(string operation, string panel, JToken? rows, string? onDrawingConflict, bool dryRun,
        string? requireDocument = null)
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
        AddRequireDocument(request, requireDocument);
        return request.ToString(Formatting.None);
    }

    /// <summary>A snapshot request (API version 2): read-only; <paramref name="path"/> also saves it as a .json file.</summary>
    public static string BuildSnapshotRequest(string? requireDocument, string? path, bool overwrite, bool includeSnapshot)
    {
        var request = new JObject { ["operation"] = OpSnapshot };
        AddRequireDocument(request, requireDocument);
        var file = (path ?? string.Empty).Trim();
        if (file.Length > 0)
        {
            request["path"] = file;
            request["overwrite"] = overwrite;
        }
        request["includeSnapshot"] = includeSnapshot;
        return request.ToString(Formatting.None);
    }

    /// <summary>A selfTest request (API version 2). <paramref name="requireDocument"/> is mandatory: check it with <see cref="CheckRequireDocument"/>.</summary>
    public static string BuildSelfTestRequest(string requireDocument, string? panel, bool allowWorkshared)
    {
        if (CheckRequireDocument(requireDocument, required: true) is { } problem)
            throw new ArgumentException(problem, nameof(requireDocument));
        var request = new JObject { ["operation"] = OpSelfTest };
        AddRequireDocument(request, requireDocument);
        if (!string.IsNullOrWhiteSpace(panel))
            request["panel"] = panel!.Trim();
        request["allowWorkshared"] = allowWorkshared;
        return request.ToString(Formatting.None);
    }

    private static void AddRequireDocument(JObject request, string? requireDocument)
    {
        var value = (requireDocument ?? string.Empty).Trim();
        if (value.Length > 0)
            request["requireDocument"] = value;
    }

    /// <summary>
    /// Warnings for a selfTest answer: when the plugin cannot prove that nothing persisted (the transaction group was not
    /// rolled back, or the stored data differs afterwards) the project must be closed without saving.
    /// </summary>
    public static List<string> SelfTestWarnings(Answer answer)
    {
        var warnings = new List<string>();
        var data = answer.Data;
        var rollBack = data["rollBack"]?.Type == JTokenType.String ? (string?)data["rollBack"] : null;
        var unchangedToken = (data["persisted"] as JObject)?["unchanged"];
        bool? unchanged = unchangedToken != null && unchangedToken.Type == JTokenType.Boolean ? (bool)unchangedToken : null;
        if ((rollBack != null && rollBack != "rolledBack") || unchanged == false)
            warnings.Add($"selfTest could not prove that nothing persisted (rollBack: {rollBack ?? "?"}, unchanged: " +
                         $"{(unchanged?.ToString().ToLowerInvariant() ?? "?")}). Do NOT save this project: tell the user to close it without saving.");
        var failToken = (data["summary"] as JObject)?["fail"];
        var failed = failToken != null && failToken.Type == JTokenType.Integer ? (int)failToken : 0;
        if (failed > 0)
            warnings.Add($"{failed} storage service(s) failed the round trip; see result.results[] (result = fail) and result.logged.");
        return warnings;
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
