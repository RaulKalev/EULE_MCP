using Newtonsoft.Json.Linq;

namespace RevitMCP.Addin.Tagging;

/// <summary>Where the free end of one leader goes, in model mm. A coordinate left out keeps its value.</summary>
public sealed class TagLeaderEnd
{
    /// <summary>The host the leader points at; null when the tag has only one.</summary>
    public string? Host { get; set; }
    public double? XMm { get; set; }
    public double? YMm { get; set; }
    public double? ZMm { get; set; }
}

/// <summary>The hosts to add to and take off one tag, and how its leaders look afterwards.</summary>
public sealed class TagHostEdit
{
    /// <summary>0 when the tag comes from the selection.</summary>
    public long TagId { get; set; }
    /// <summary>Host keys: "host:&lt;id&gt;" or "link:&lt;instance&gt;:&lt;id&gt;" (<see cref="TagHostPlanner"/>).</summary>
    public List<string> Add { get; } = new();
    public List<string> Remove { get; } = new();
    /// <summary>all | one | none; null keeps the tag's own.</summary>
    public string? Leaders { get; set; }
    /// <summary>attached | free; null keeps the tag's own.</summary>
    public string? LeaderEndCondition { get; set; }
    public List<TagLeaderEnd> LeaderEnds { get; } = new();
    public bool? MergeElbows { get; set; }

    public bool ChangesHosts => Add.Count > 0 || Remove.Count > 0;
    public bool ChangesLeaders => Leaders != null || LeaderEndCondition != null || LeaderEnds.Count > 0 || MergeElbows != null;
    public bool HasAnything => ChangesHosts || ChangesLeaders;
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
    /// <summary>The free ends to set, by the key of the host the leader points at.</summary>
    public List<KeyValuePair<string, TagLeaderEnd>> LeaderEnds { get; } = new();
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
    public const string EndAttached = "attached";
    public const string EndFree = "free";

    public const int MaxItems = 500;
    public const int MaxHostsPerTag = 200;

    private const string ItemShape =
        "{tagId, addElementIds?, removeElementIds?, addLinkedElements?, removeLinkedElements?, leaders?, leaderEndCondition?, leaderEnds?, mergeElbows?}";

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

        var condition = Text(Get(args, "leaderEndCondition"));
        if (condition.Length > 0)
        {
            edit.LeaderEndCondition = condition.ToLowerInvariant();
            if (edit.LeaderEndCondition is not (EndAttached or EndFree))
                errors.Add($"leaderEndCondition '{condition}' is not Attached or Free.");
        }
        ReadLeaderEnds(Get(args, "leaderEnds"), edit, errors);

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
                error = $"{where}nothing to change; give hosts to add or remove, leaders, leaderEndCondition, leaderEnds or mergeElbows.";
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

    /// <summary>
    /// The same leader settings for several tags. Hosts and leader end points belong to one tag, so an edit that has
    /// them is refused.
    /// </summary>
    public static List<TagHostEdit>? ForTags(TagHostEdit edit, IReadOnlyCollection<long> tagIds, out string? error)
    {
        error = null;
        if (edit.ChangesHosts || edit.LeaderEnds.Count > 0)
            error = $"{tagIds.Count} tags are given, but hosts and leaderEnds belong to one tag: give one tag, or items.";
        else if (tagIds.Count > MaxItems)
            error = $"{tagIds.Count} tags are given; at most {MaxItems} per call.";
        if (error != null) return null;
        return tagIds.Select(id => new TagHostEdit
        {
            TagId = id,
            Leaders = edit.Leaders,
            LeaderEndCondition = edit.LeaderEndCondition,
            MergeElbows = edit.MergeElbows
        }).ToList();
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
        if (plan.Error != null) return plan;

        var after = now.Except(plan.ToRemove).Concat(plan.ToAdd).ToList();
        foreach (var end in edit.LeaderEnds)
        {
            var host = end.Host ?? (after.Count == 1 ? after[0] : null);
            if (host == null)
                plan.Error = $"the tag has {after.Count} hosts: name the element of each entry of leaderEnds (elementId or linkedElement)";
            else if (!after.Contains(host))
                plan.Error = $"leaderEnds names {host}, which is not a host of the tag";
            else if (plan.LeaderEnds.Any(e => e.Key == host))
                plan.Error = $"leaderEnds names {host} twice";
            else
                plan.LeaderEnds.Add(new KeyValuePair<string, TagLeaderEnd>(host, end));
            if (plan.Error != null) break;
        }
        return plan;
    }

    /// <summary>leaderEnds=[{elementId? | linkedElement?, xMm?, yMm?, zMm?}]. End points make the leader ends free.</summary>
    private static void ReadLeaderEnds(object? raw, TagHostEdit edit, List<string> errors)
    {
        var index = 0;
        foreach (var token in Values(raw))
        {
            var where = $"leaderEnds[{index++}]";
            if (token is not JObject obj)
            {
                errors.Add($"{where} is not an object {{elementId? | linkedElement?, xMm?, yMm?, zMm?}}.");
                continue;
            }
            var end = new TagLeaderEnd
            {
                XMm = Number(obj["xMm"], $"{where}.xMm", errors),
                YMm = Number(obj["yMm"], $"{where}.yMm", errors),
                ZMm = Number(obj["zMm"], $"{where}.zMm", errors)
            };
            var id = Id(obj["elementId"], $"{where}.elementId", errors);
            var linked = Text(obj["linkedElement"]);
            if (id > 0) end.Host = HostKey(id);
            else if (linked.Length > 0)
            {
                if (LinkedTagTargetParser.TryParseKey(linked, out var parsed)) end.Host = parsed.Key;
                else errors.Add($"{where}.linkedElement: '{linked}' is not \"link:<linkInstanceId>:<elementId>\".");
            }
            if (end.XMm == null && end.YMm == null && end.ZMm == null) errors.Add($"{where} has no xMm, yMm or zMm.");
            edit.LeaderEnds.Add(end);
        }
        if (edit.LeaderEnds.Count == 0) return;
        if (edit.LeaderEndCondition == EndAttached) errors.Add("leaderEnds needs free leader ends, but leaderEndCondition is Attached.");
        edit.LeaderEndCondition ??= EndFree;
    }

    private static double? Number(JToken? token, string name, List<string> errors)
    {
        var text = token is JValue { Value: double or float or decimal } value
            ? Convert.ToString(value.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty
            : Text(token);
        if (text.Length == 0) return null;
        if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) &&
            !double.IsNaN(number) && !double.IsInfinity(number))
            return number;
        errors.Add($"{name}: '{text}' is not a number.");
        return null;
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
