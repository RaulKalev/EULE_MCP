using Newtonsoft.Json.Linq;

namespace RevitMCP.Addin.Annotation;

/// <summary>The five text overrides of a dimension or one of its segments, as Revit's Dimension Text dialog shows them.</summary>
public sealed class DimensionTextState
{
    public string Prefix { get; set; } = string.Empty;
    public string Suffix { get; set; } = string.Empty;
    public string Above { get; set; } = string.Empty;
    public string Below { get; set; } = string.Empty;
    /// <summary>"Replace With Text": empty means the measured value is shown.</summary>
    public string ValueOverride { get; set; } = string.Empty;

    public string Get(string field) => field switch
    {
        DimensionTextPlanner.FieldPrefix => Prefix,
        DimensionTextPlanner.FieldSuffix => Suffix,
        DimensionTextPlanner.FieldAbove => Above,
        DimensionTextPlanner.FieldBelow => Below,
        DimensionTextPlanner.FieldValueOverride => ValueOverride,
        _ => string.Empty
    };
}

/// <summary>
/// The edit asked for one dimension (or every target): each field is null (keep), empty (clear) or the new text.
/// <see cref="ElementId"/> and <see cref="Segments"/> are set for an entry of <c>items</c>.
/// </summary>
public sealed class DimensionTextEdit
{
    public long ElementId { get; set; }
    /// <summary>0-based segment indexes of a multi-segment dimension; null = every segment.</summary>
    public List<int>? Segments { get; set; }
    public string? Prefix { get; set; }
    public string? Suffix { get; set; }
    public string? Above { get; set; }
    public string? Below { get; set; }
    public string? ValueOverride { get; set; }

    public string? Get(string field) => field switch
    {
        DimensionTextPlanner.FieldPrefix => Prefix,
        DimensionTextPlanner.FieldSuffix => Suffix,
        DimensionTextPlanner.FieldAbove => Above,
        DimensionTextPlanner.FieldBelow => Below,
        DimensionTextPlanner.FieldValueOverride => ValueOverride,
        _ => null
    };

    public bool HasAnyField => DimensionTextPlanner.Fields.Any(f => Get(f) != null);
}

/// <summary>One field that changes: from → to.</summary>
public sealed class DimensionTextFieldChange
{
    public string Field { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
}

/// <summary>
/// Pure planning for revit_preview_set_dimension_text / revit_set_dimension_text: parses the edit (top-level fields or
/// per-dimension <c>items</c>), validates the text Revit would refuse, and lists from → to per field. No Revit API;
/// unit tested in RevitMCP.Tests.
/// </summary>
public static class DimensionTextPlanner
{
    public const string FieldPrefix = "prefix";
    public const string FieldSuffix = "suffix";
    public const string FieldAbove = "above";
    public const string FieldBelow = "below";
    public const string FieldValueOverride = "valueOverride";

    public static readonly string[] Fields = { FieldPrefix, FieldSuffix, FieldAbove, FieldBelow, FieldValueOverride };

    public const int MaxItems = 2000;
    public const int MaxFieldLength = 256;

    /// <summary>
    /// Reads the top-level edit: prefix, suffix, above, below, valueOverride (absent = keep, "" = clear) and
    /// clearOverrides=true (every field cleared unless given). Returns null with an error when nothing would change or
    /// a value is not valid.
    /// </summary>
    public static DimensionTextEdit? ParseEdit(IReadOnlyDictionary<string, object?> args, bool clearOverrides, out string? error)
    {
        var edit = new DimensionTextEdit
        {
            Prefix = Field(args, FieldPrefix),
            Suffix = Field(args, FieldSuffix),
            Above = Field(args, FieldAbove),
            Below = Field(args, FieldBelow),
            ValueOverride = Field(args, FieldValueOverride)
        };
        if (clearOverrides)
        {
            edit.Prefix ??= string.Empty;
            edit.Suffix ??= string.Empty;
            edit.Above ??= string.Empty;
            edit.Below ??= string.Empty;
            edit.ValueOverride ??= string.Empty;
        }

        if (!edit.HasAnyField)
        {
            error = "Nothing to change: give prefix, suffix, above, below or valueOverride (\"\" clears one), clearOverrides=true, or items.";
            return null;
        }

        error = Validate(edit, "");
        return error == null ? edit : null;
    }

    /// <summary>
    /// Reads items=[{elementId, segmentIndex? | segments?, prefix?, suffix?, above?, below?, valueOverride?, clearOverrides?}].
    /// </summary>
    public static List<DimensionTextEdit>? ParseItems(object? raw, out string? error)
    {
        error = null;
        JArray? array = raw switch
        {
            JArray a => a,
            string s when s.Trim().StartsWith("[", StringComparison.Ordinal) => TryParse(s),
            _ => null
        };
        if (array == null)
        {
            error = "items must be a JSON array of {elementId, segmentIndex?, prefix?, suffix?, above?, below?, valueOverride?, clearOverrides?}.";
            return null;
        }
        if (array.Count == 0)
        {
            error = "items is empty.";
            return null;
        }
        if (array.Count > MaxItems)
        {
            error = $"items has {array.Count} entries; at most {MaxItems} per call.";
            return null;
        }

        var result = new List<DimensionTextEdit>();
        for (var i = 0; i < array.Count; i++)
        {
            var where = $"items[{i}]";
            if (array[i] is not JObject obj)
            {
                error = $"{where} is not an object.";
                return null;
            }

            var idToken = obj["elementId"] ?? obj["id"];
            long id;
            try { id = idToken == null || idToken.Type == JTokenType.Null ? 0 : idToken.Value<long>(); }
            catch (Exception) { id = 0; }
            if (id <= 0)
            {
                error = $"{where}: elementId is missing or not an element id.";
                return null;
            }

            var edit = new DimensionTextEdit
            {
                ElementId = id,
                Prefix = Str(obj, FieldPrefix),
                Suffix = Str(obj, FieldSuffix),
                Above = Str(obj, FieldAbove),
                Below = Str(obj, FieldBelow),
                ValueOverride = Str(obj, FieldValueOverride)
            };
            if (obj["clearOverrides"] is JToken clear && clear.Type == JTokenType.Boolean && clear.Value<bool>())
            {
                edit.Prefix ??= string.Empty;
                edit.Suffix ??= string.Empty;
                edit.Above ??= string.Empty;
                edit.Below ??= string.Empty;
                edit.ValueOverride ??= string.Empty;
            }

            var segments = ParseSegments(obj["segments"] ?? obj["segmentIndex"], where, out error);
            if (error != null) return null;
            edit.Segments = segments;

            if (!edit.HasAnyField)
            {
                error = $"{where}: nothing to change; give prefix, suffix, above, below, valueOverride or clearOverrides=true.";
                return null;
            }

            error = Validate(edit, where + ": ");
            if (error != null) return null;
            result.Add(edit);
        }
        return result;
    }

    /// <summary>A segment index list: a number, an array of numbers, or null (every segment).</summary>
    public static List<int>? ParseSegments(object? raw, string where, out string? error)
    {
        error = null;
        if (raw == null) return null;
        var token = raw as JToken ?? JToken.FromObject(raw);
        if (token.Type == JTokenType.Null) return null;
        var values = token is JArray array ? array.ToList() : new List<JToken> { token };
        if (values.Count == 0) return null;

        var result = new List<int>();
        foreach (var value in values)
        {
            if (value.Type != JTokenType.Integer || value.Value<long>() < 0 || value.Value<long>() > 10000)
            {
                error = $"{where}: segment index '{value}' is not a 0-based segment number.";
                return null;
            }
            var index = value.Value<int>();
            if (!result.Contains(index)) result.Add(index);
        }
        return result;
    }

    /// <summary>Text Revit's Dimension Text fields do not take: line breaks, or a value longer than any label.</summary>
    public static string? Validate(DimensionTextEdit edit, string where)
    {
        foreach (var field in Fields)
        {
            var value = edit.Get(field);
            if (value == null) continue;
            if (value.IndexOf('\n') >= 0 || value.IndexOf('\r') >= 0)
                return $"{where}{field} has a line break; dimension text fields are single lines (use above and below for extra lines).";
            if (value.Length > MaxFieldLength)
                return $"{where}{field} is {value.Length} characters; at most {MaxFieldLength}.";
        }
        return null;
    }

    /// <summary>The fields that change for one segment (or a single-segment dimension), in dialog order.</summary>
    public static List<DimensionTextFieldChange> Plan(DimensionTextState current, DimensionTextEdit edit)
    {
        var changes = new List<DimensionTextFieldChange>();
        foreach (var field in Fields)
        {
            var target = edit.Get(field);
            if (target == null) continue;
            var from = current.Get(field) ?? string.Empty;
            if (string.Equals(from, target, StringComparison.Ordinal)) continue;
            changes.Add(new DimensionTextFieldChange { Field = field, From = from, To = target });
        }
        return changes;
    }

    /// <summary>
    /// Which segments of a dimension with <paramref name="segmentCount"/> segments (0 or 1 = a single-segment
    /// dimension, edited as a whole) the edit touches. Out-of-range indexes are returned in <paramref name="missing"/>.
    /// A single-segment dimension is index -1.
    /// </summary>
    public static List<int> SegmentsToEdit(int segmentCount, List<int>? requested, out List<int> missing)
    {
        missing = new List<int>();
        if (segmentCount <= 1)
        {
            if (requested != null)
                missing.AddRange(requested.Where(i => i != 0));
            return new List<int> { -1 };
        }
        if (requested == null)
            return Enumerable.Range(0, segmentCount).ToList();

        var result = new List<int>();
        foreach (var index in requested)
        {
            if (index < segmentCount) result.Add(index);
            else missing.Add(index);
        }
        return result;
    }

    private static string? Field(IReadOnlyDictionary<string, object?> args, string key)
    {
        if (!args.TryGetValue(key, out var raw) || raw == null) return null;
        if (raw is JValue { Type: JTokenType.Null }) return null;
        return raw is JValue value ? value.ToString() : raw.ToString();
    }

    private static string? Str(JObject obj, string key)
    {
        var token = obj[key];
        if (token == null || token.Type == JTokenType.Null) return null;
        return token.Type == JTokenType.String ? token.Value<string>() ?? string.Empty : token.ToString();
    }

    private static JArray? TryParse(string text)
    {
        try { return JArray.Parse(text); }
        catch (Exception) { return null; }
    }
}
