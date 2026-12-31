using Newtonsoft.Json.Linq;

namespace RevitMCP.Addin.Tagging;

/// <summary>The hosts to add to and take off one tag, and how its leaders are shown afterwards.</summary>
public sealed class TagHostEdit
{
    /// <summary>0 when the tag comes from the selection.</summary>
    public long TagId { get; set; }
    /// <summary>Host keys: "host:&lt;id&gt;" or "link:&lt;instance&gt;:&lt;id&gt;" (<see cref="TagHostPlanner"/>).</summary>
    public List<string> Add { get; } = new();
    public List<string> Remove { get; } = new();
    /// <summary>all | one | none; null keeps the tag's own.</summary>
    public string? Leaders { get; set; }
    public bool? MergeElbows { get; set; }

    public bool ChangesHosts => Add.Count > 0 || Remove.Count > 0;
    public bool HasAnything => ChangesHosts || Leaders != null || MergeElbows != null;
}

/// <summary>What an edit does to the hosts a tag has now.</summary>
public sealed class TagHostPlan
{
    public List<string> ToAdd { get; } = new();
    public List<string> ToRemove { get; } = new();
    /// <summary>Asked to add, but the tag points at them already.</summary>
    public List<string> AlreadyHosts { get; } = new();
    /// <summary>Asked to remove, but the tag does not point at them.</summary>
    public List<string> NotHosts { get; } = new();
    public int HostCountAfter { get; set; }
    /// <summary>Why the edit cannot be made at all; null when it can.</summary>
    public string? Error { get; set; }
}

/// <summary>
/// Pure parts of revit_preview_set_tag_hosts / revit_set_tag_hosts (Revit's Add/Remove Host): reads the edit from the
/// top-level arguments or from <c>items</c>, and compares it with the hosts a tag has. No Revit API; unit tested in
/// RevitMCP.Tests.
/// </summary>
public static class TagHostPlanner
{
    public const string LeadersAll = "all";
    public const string LeadersOne = "one";
    public const string LeadersNone = "none";

    public const int MaxItems = 500;
    public const int MaxHostsPerTag = 200;

    private const string ItemShape =
        "{tagId, addElementIds?, removeElementIds?, addLinkedElements?, removeLinkedElements?, leaders?, mergeElbows?}";

    /// <summary>Key of a host element, the form <see cref="LinkedTagTargetId.Key"/> has for a linked one.</summary>
    public static string HostKey(long elementId) => $"host:{elementId}";

    public static string LinkKey(long linkInstanceId, long elementId) => new LinkedTagTargetId(linkInstanceId, elementId).Key;

    /// <summary>"host:5" → (null, 5), "link:9:5" → (9, 5).</summary>
    public static bool TryParseKey(string key, out long? linkInstanceId, out long elementId)
    {
        linkInstanceId = null;
        elementId = 0;
        if (key.StartsWith("host:", StringComparison.Ordinal))
            return long.TryParse(key.Substring(5), out elementId) && elementId > 0;
        if (!LinkedTagTargetParser.TryParseKey(key, out var linked)) return false;
        linkInstanceId = linked.LinkInstanceId;
        elementId = linked.ElementId;
        return true;
    }

    /// <summary>Reads one edit (the top-level arguments, or one entry of items). Null with an error when a value is not valid.</summary>
    public static TagHostEdit? ParseEdit(IReadOnlyDictionary<string, object?> args, string where, out string? error)
    {
        var errors = new List<string>();
        var edit = new TagHostEdit { TagId = Id(Get(args, "tagId"), "tagId", errors) };
        edit.Add.AddRange(Hosts(args, "addElementIds", "addLinkedElements", errors));
        edit.Remove.AddRange(Hosts(args, "removeElementIds", "removeLinkedElements", errors));

        var leaders = Text(Get(args, "leaders"));
        if (leaders.Length > 0)
        {
            edit.Leaders = leaders.ToLowerInvariant();
            if (edit.Leaders is not (LeadersAll or LeadersOne or LeadersNone))
                errors.Add($"leaders '{leaders}' is not all, one or none.");
        }

        var merge = Text(Get(args, "mergeElbows"));
        if (merge.Length > 0)
        {
            if (bool.TryParse(merge, out var parsed)) edit.MergeElbows = parsed;
            else errors.Add($"mergeElbows '{merge}' is not true or false.");
        }

        var both = edit.Add.Intersect(edit.Remove).ToList();
        if (both.Count > 0) errors.Add($"{string.Join(", ", both)} is in both the add and the remove list.");
        if (edit.Add.Count > MaxHostsPerTag) errors.Add($"{edit.Add.Count} hosts to add; at most {MaxHostsPerTag} per tag.");
        if (edit.TagId > 0 && edit.Add.Contains(HostKey(edit.TagId))) errors.Add("the tag itself is in addElementIds.");

        error = errors.Count == 0 ? null : where + string.Join(" ", errors);
        return error == null ? edit : null;
    }

    /// <summary>Reads items=[{tagId, addElementIds?, …}]. Null with an error when the list is not valid.</summary>
    public static List<TagHostEdit>? ParseItems(object? raw, out string? error)
    {
        var array = raw as JArray ?? (raw is string s ? TryParse(s) : null);
        if (array == null)
        {
            error = $"items must be a JSON array of {ItemShape}.";
            return null;
        }
        if (array.Count == 0 || array.Count > MaxItems)
        {
            error = array.Count == 0 ? "items is empty." : $"items has {array.Count} entries; at most {MaxItems} per call.";
            return null;
        }

        var result = new List<TagHostEdit>();
        for (var i = 0; i < array.Count; i++)
        {
            var where = $"items[{i}]: ";
            if (array[i] is not JObject obj)
            {
                error = $"{where}not an object {ItemShape}.";
                return null;
            }
            var args = obj.Properties().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal);
            var edit = ParseEdit(args, where, out error);
            if (edit == null) return null;
            if (edit.TagId <= 0)
            {
                error = $"{where}tagId is missing.";
                return null;
            }
            if (!edit.HasAnything)
            {
                error = $"{where}nothing to change; give hosts to add or remove, leaders or mergeElbows.";
                return null;
            }
            if (result.Any(r => r.TagId == edit.TagId))
            {
                error = $"{where}tag {edit.TagId} is listed twice; put its hosts in one entry.";
                return null;
            }
            result.Add(edit);
        }
        error = null;
        return result;
    }

    /// <summary>Compares the edit with the hosts the tag has now.</summary>
    public static TagHostPlan Plan(IReadOnlyCollection<string> current, TagHostEdit edit)
    {
        var plan = new TagHostPlan();
        var now = new HashSet<string>(current, StringComparer.Ordinal);
        foreach (var key in edit.Add) (now.Contains(key) ? plan.AlreadyHosts : plan.ToAdd).Add(key);
        foreach (var key in edit.Remove) (now.Contains(key) ? plan.ToRemove : plan.NotHosts).Add(key);
        plan.HostCountAfter = now.Count + plan.ToAdd.Count - plan.ToRemove.Count;

        if (plan.ToRemove.Count > 0 && plan.HostCountAfter < 1)
            plan.Error = "a tag keeps at least one host: add another host in the same call, or delete the tag";
        else if (edit.Leaders == LeadersOne && plan.HostCountAfter < 2)
            plan.Error = "leaders=one needs a tag with at least two hosts";
        return plan;
    }

    private static IEnumerable<string> Hosts(IReadOnlyDictionary<string, object?> args, string idsName, string linkedName, List<string> errors)
    {
        var keys = new List<string>();
        foreach (var token in Values(Get(args, idsName)))
        {
            var id = Id(token, idsName, errors);
            if (id > 0) keys.Add(HostKey(id));
        }

        var linkErrors = new List<string>();
        var linked = LinkedTagTargetParser.Parse(new Dictionary<string, object?> { ["linkedElements"] = Get(args, linkedName) }, linkErrors);
        errors.AddRange(linkErrors.Select(e => e.Replace("linkedElements", linkedName)));
        keys.AddRange(linked.Select(l => l.Key));
        return keys.Distinct();
    }

    private static object? Get(IReadOnlyDictionary<string, object?> args, string key) => args.TryGetValue(key, out var v) ? v : null;

    private static IEnumerable<JToken> Values(object? raw)
    {
        if (raw == null) return Array.Empty<JToken>();
        var token = raw as JToken ?? (raw is string s && TryParse(s) is { } parsed ? parsed : JToken.FromObject(raw));
        if (token is JArray array) return array;
        return token.Type == JTokenType.Null || Text(token).Length == 0 ? Array.Empty<JToken>() : new[] { token };
    }

    /// <summary>An element id; 0 when absent, an error when it is not one.</summary>
    private static long Id(object? raw, string name, List<string> errors)
    {
        var text = Text(raw);
        if (text.Length == 0 || text == "0") return 0;
        if (long.TryParse(text, out var id) && id > 0) return id;
        errors.Add($"{name}: '{text}' is not an element id.");
        return 0;
    }

    private static string Text(object? raw)
    {
        if (raw is JToken token) return token.Type == JTokenType.Null ? string.Empty : token.ToString().Trim();
        return Convert.ToString(raw, System.Globalization.CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
    }

    private static JArray? TryParse(string text)
    {
        if (!text.TrimStart().StartsWith("[", StringComparison.Ordinal)) return null;
        try { return JArray.Parse(text); }
        catch (Newtonsoft.Json.JsonException) { return null; }
    }
}
