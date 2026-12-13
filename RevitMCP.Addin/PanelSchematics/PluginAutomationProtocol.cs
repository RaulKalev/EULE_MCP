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

    /// <summary>
    /// A snapshot request (API version 2), strictly read-only: the plugin's <c>path</c> / <c>overwrite</c> (save to a file)
    /// are never sent, so the snapshot comes back in the answer only.
    /// </summary>
    public static string BuildSnapshotRequest(string? requireDocument, bool includeSnapshot)
    {
        var request = new JObject { ["operation"] = OpSnapshot };
        AddRequireDocument(request, requireDocument);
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

    // ── Drawing conflicts (plugin docs/ai-automation-api.md, "Drawing conflicts") ──────────────────────────────

    /// <summary>
    /// Conflict fields whose drawing value the connector never overwrites without the user: hand-typed breakers, loads
    /// and cable types are deliberate edits, so onDrawingConflict=useTable over them needs the user's own choice, named
    /// in <c>overwriteFields</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> ProtectedConflictFields = new[] { "circuitBreaker", "kW", "lisaKW", "wireType" };

    /// <summary>Every conflict field the plugin reports, in its order.</summary>
    public static readonly IReadOnlyList<string> ConflictFields =
        new[] { "samm", "phase", "groupNr", "groupName", "circuitBreaker", "kW", "lisaKW", "wireType", "klemmiNr" };

    /// <summary>The conflict field for a detail item parameter, for answers from a plugin that does not send <c>field</c>.</summary>
    public static string? FieldOfParameter(string? parameter) => (parameter ?? string.Empty).Trim() switch
    {
        "Paigaldus - Samm" or "Samm" => "samm",
        "Phase" => "phase",
        "Group Nr" => "groupNr",
        "Group Name" => "groupName",
        "Circuit Breaker" => "circuitBreaker",
        "kW" => "kW",
        "Lisa kW" => "lisaKW",
        "Wire Type" => "wireType",
        "Klemmi Nr" => "klemmiNr",
        _ => null
    };

    /// <summary>The conflict field key as the plugin spells it, from what a caller typed; null when it is none.</summary>
    public static string? NormaliseConflictField(string? text)
    {
        var value = (text ?? string.Empty).Trim().Replace("_", string.Empty).Replace(" ", string.Empty);
        if (value.Length == 0) return null;
        return ConflictFields.FirstOrDefault(f => string.Equals(f, value, StringComparison.OrdinalIgnoreCase))
               ?? FieldOfParameter(text);
    }

    /// <summary>Characters that print as nothing (the plugin's DrawingValueComparison.IsInvisible).</summary>
    public static bool IsInvisible(char c)
        => c == '\u200B' || c == '\u200C' || c == '\u200D' || c == '\uFEFF' || c == '\u00AD' || c == '\u2060';

    /// <summary>The value without invisible characters, on one line, trimmed (the plugin's DrawingValueComparison.Clean).</summary>
    public static string CleanDrawingValue(string? value)
    {
        var visible = new string((value ?? string.Empty).Where(c => !IsInvisible(c)).ToArray());
        return string.Join(" ", visible.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>One entry of the plugin's <c>conflicts</c>.</summary>
    public sealed class Conflict
    {
        public string Identity { get; init; } = string.Empty;
        public int? ReaNr { get; init; }
        public string? GroupNr { get; init; }
        public string? GroupName { get; init; }
        public string? Field { get; init; }
        public string? Label { get; init; }
        public string? Parameter { get; init; }
        public string Drawing { get; init; } = string.Empty;
        public string DrawingShown { get; init; } = string.Empty;
        public bool DrawingHasInvisibleCharacters { get; init; }
        public string Table { get; init; } = string.Empty;
        public bool? DrawingValueCanBeKept { get; init; }
        public string? Note { get; init; }
        public bool Protected => Field != null && ProtectedConflictFields.Contains(Field);

        /// <summary>"Rea Nr 12 (Group 12 Valgustus)" for messages.</summary>
        public string RowText
        {
            get
            {
                var row = ReaNr is { } n ? $"Rea Nr {n}" : (Identity.Length > 0 ? Identity : "a row");
                var group = string.Join(" ", new[] { GroupNr, GroupName }.Where(v => !string.IsNullOrWhiteSpace(v)));
                return group.Length > 0 ? $"{row} (group {group})" : row;
            }
        }

        public string FieldText => Label != null && Parameter != null ? $"{Label} / {Parameter}" : Label ?? Parameter ?? Field ?? "?";
    }

    /// <summary>
    /// The answer's conflicts. Keys a plugin from before PanelSchematics PR #97 does not send are worked out here:
    /// <c>field</c> from <c>parameter</c>, <c>drawingShown</c> and <c>drawingHasInvisibleCharacters</c> from <c>drawing</c>.
    /// </summary>
    public static List<Conflict> ReadConflicts(Answer answer)
    {
        var list = new List<Conflict>();
        if (answer.Data["conflicts"] is not JArray array) return list;
        foreach (var item in array.OfType<JObject>())
        {
            var drawing = Text(item["drawing"]) ?? string.Empty;
            var parameter = Text(item["parameter"]);
            var canKeep = item["drawingValueCanBeKept"];
            var invisible = item["drawingHasInvisibleCharacters"];
            list.Add(new Conflict
            {
                Identity = Text(item["identity"]) ?? string.Empty,
                ReaNr = item["reaNr"]?.Type == JTokenType.Integer ? (int)item["reaNr"]! : null,
                GroupNr = Text(item["groupNr"]),
                GroupName = Text(item["groupName"]),
                Field = Text(item["field"]) ?? FieldOfParameter(parameter),
                Label = Text(item["label"]),
                Parameter = parameter,
                Drawing = drawing,
                DrawingShown = Text(item["drawingShown"]) ?? CleanDrawingValue(drawing),
                DrawingHasInvisibleCharacters = invisible?.Type == JTokenType.Boolean ? (bool)invisible : drawing.Any(IsInvisible),
                Table = Text(item["table"]) ?? string.Empty,
                DrawingValueCanBeKept = canKeep?.Type == JTokenType.Boolean ? (bool)canKeep : null,
                Note = Text(item["note"])
            });
        }
        return list;
    }

    private static string? Text(JToken? token) => token == null || token.Type == JTokenType.Null
        ? null
        : token.Type == JTokenType.String ? (string?)token : token.ToString(Formatting.None);

    /// <summary>
    /// The conflicts as the tool shows them, one line per value: what the drawing shows against what the row would write,
    /// and whether the drawing's value could be kept instead.
    /// </summary>
    public static JArray ConflictTable(IEnumerable<Conflict> conflicts) => new(conflicts.Select(c => new JObject
    {
        ["reaNr"] = c.ReaNr,
        ["identity"] = c.Identity,
        ["groupNr"] = c.GroupNr,
        ["groupName"] = c.GroupName,
        ["field"] = c.Field,
        ["label"] = c.Label,
        ["parameter"] = c.Parameter,
        ["drawingShown"] = c.DrawingShown,
        ["table"] = c.Table,
        ["drawingHasInvisibleCharacters"] = c.DrawingHasInvisibleCharacters,
        ["drawingValueCanBeKept"] = c.DrawingValueCanBeKept,
        ["protected"] = c.Protected,
        ["note"] = c.Note
    }));

    /// <summary>Warnings for an answer with conflicts: what to show the user, hand edits with invisible characters, values that cannot be kept.</summary>
    public static List<string> ConflictWarnings(IReadOnlyList<Conflict> conflicts)
    {
        var warnings = new List<string>();
        if (conflicts.Count == 0) return warnings;

        var byField = conflicts.GroupBy(c => c.FieldText).Select(g => $"{g.Key} ×{g.Count()}");
        warnings.Add($"{conflicts.Count} value(s) on the drawing differ from the rows ({string.Join(", ", byField)}); nothing was written. " +
                     "Show the user result.conflictTable (drawingShown = on the drawing, table = what the row would write) and ask " +
                     "which to keep. onDrawingConflict=useTable OVERWRITES these hand edits with the rows' values; to keep the " +
                     "drawing's values instead, change the rows first. Prefer stopping and asking.");

        var hidden = conflicts.Where(c => c.DrawingHasInvisibleCharacters).ToList();
        if (hidden.Count > 0)
            warnings.Add($"{hidden.Count} drawing value(s) contain invisible characters (zero-width space, soft hyphen, …), a sign " +
                         "of a deliberate hand edit: " + string.Join("; ", hidden.Take(8).Select(c => $"{c.RowText} {c.FieldText} " +
                         $"shows '{c.DrawingShown}', the row has '{c.Table}'")) + (hidden.Count > 8 ? $"; and {hidden.Count - 8} more" : "") +
                         ". Do not overwrite them without the user's explicit choice.");

        var protectedFields = conflicts.Where(c => c.Protected).Select(c => c.Field!).Distinct().ToList();
        if (protectedFields.Count > 0)
            warnings.Add($"Conflicts in {string.Join(", ", protectedFields)} (breaker, kW, Lisa kW, wire type) are never overwritten " +
                         "on the user's behalf: revit_panelschematics_draw with onDrawingConflict=useTable is refused for them unless " +
                         "overwriteFields names each field the USER chose to overwrite. Do not pick useTable yourself.");

        var cannotKeep = conflicts.Where(c => c.DrawingValueCanBeKept == false).ToList();
        if (cannotKeep.Count > 0)
            warnings.Add($"{cannotKeep.Count} drawing value(s) cannot be taken into the row (see note): " +
                         string.Join("; ", cannotKeep.Take(5).Select(c => $"{c.RowText} {c.FieldText}" + (c.Note != null ? $": {c.Note}" : ""))) +
                         ". For those the choice is overwrite the drawing or leave the row undrawn.");
        return warnings;
    }

    /// <summary>
    /// The protected fields among <paramref name="conflicts"/> that <paramref name="overwriteFields"/> (the fields the user
    /// chose to overwrite) does not name: useTable must not run while this is not empty.
    /// </summary>
    public static List<string> UnconfirmedProtectedFields(IEnumerable<Conflict> conflicts, IEnumerable<string> overwriteFields)
    {
        var confirmed = new HashSet<string>(overwriteFields.Select(NormaliseConflictField).OfType<string>(), StringComparer.Ordinal);
        return conflicts.Where(c => c.Protected && !confirmed.Contains(c.Field!)).Select(c => c.Field!).Distinct().ToList();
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
