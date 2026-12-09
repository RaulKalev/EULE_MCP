using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RevitMCP.Addin.Documentation.Viewports;

/// <summary>What to change on one viewport (revit_set_viewports). Null is not given.</summary>
public sealed class ViewportEdit
{
    /// <summary>Where it came from in the request, for messages: viewports[0], …</summary>
    public string Source { get; set; } = string.Empty;
    /// <summary>A viewport id, or the id of a view placed on a sheet.</summary>
    public long Viewport { get; set; }
    /// <summary>Box centre on the sheet, mm.</summary>
    public double? XMm { get; set; }
    public double? YMm { get; set; }
    /// <summary>Move by, mm (added after any xMm/yMm).</summary>
    public double? DxMm { get; set; }
    public double? DyMm { get; set; }
    /// <summary>Viewport type name or id.</summary>
    public string? Type { get; set; }
    /// <summary>Reference viewport (or placed view) id to line up with.</summary>
    public long? AlignTo { get; set; }
    /// <summary><see cref="ViewportRequestParser.AlignByModel"/> or <see cref="ViewportRequestParser.AlignByBoxCenter"/>.</summary>
    public string AlignBy { get; set; } = ViewportRequestParser.AlignByModel;

    public bool Moves => XMm != null || YMm != null || DxMm != null || DyMm != null || AlignTo != null;
    public bool HasChanges => Moves || Type != null;

    /// <summary>"move to (420, 297) mm, type 'No title'", for approval texts.</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (AlignTo != null) parts.Add($"line up with {AlignTo.Value.ToString(CultureInfo.InvariantCulture)} ({AlignBy})");
        if (XMm != null || YMm != null) parts.Add($"centre to ({Mm(XMm)}, {Mm(YMm)}) mm");
        if (DxMm != null || DyMm != null) parts.Add($"move by ({Mm(DxMm ?? 0)}, {Mm(DyMm ?? 0)}) mm");
        if (Type != null) parts.Add($"type '{Type}'");
        return string.Join(", ", parts);
    }

    private static string Mm(double? value) => value == null ? "same" : Math.Round(value.Value, 1).ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Reads revit_set_viewports' arguments and the placement options of revit_place_views_on_sheets. Pure: JSON in,
/// DTOs out, unit tested.
/// </summary>
public static class ViewportRequestParser
{
    public const string AlignByModel = "model";
    public const string AlignByBoxCenter = "boxCenter";
    public const int MaxViewports = 200;

    /// <summary>Sheet coordinates beyond this (mm) are surely a unit mistake (feet, or model mm).</summary>
    public const double MaxSheetMm = 10000;

    public static List<ViewportEdit> ReadEdits(IReadOnlyDictionary<string, object?> args, List<string> errors)
    {
        var result = new List<ViewportEdit>();
        var defaultAlignTo = OptionalId(Token(args, "alignTo"), "alignTo", errors);
        var defaultAlignBy = ReadAlignBy(Token(args, "alignBy"), "alignBy", errors) ?? AlignByModel;
        var defaultType = OptionalText(Token(args, "type"));

        var token = Token(args, "viewports");
        if (token == null || token.Type == JTokenType.Null)
        {
            errors.Add("Provide 'viewports': [{viewport, xMm?, yMm?, dxMm?, dyMm?, type?, alignTo?, alignBy?}] or a list of viewport ids.");
            return result;
        }
        if (token is not JArray array) array = new JArray(token);

        var seen = new HashSet<long>();
        var index = 0;
        foreach (var entry in array)
        {
            var source = $"viewports[{index++}]";
            JObject item;
            if (entry is JObject obj) item = obj;
            else if (entry.Type is JTokenType.Integer or JTokenType.String) item = new JObject { ["viewport"] = entry };
            else { errors.Add($"{source} must be an object or a viewport id."); continue; }

            var before = errors.Count;
            var edit = new ViewportEdit { Source = source };
            var id = OptionalId(item["viewport"] ?? item["viewportId"] ?? item["id"] ?? item["viewId"], source + ".viewport", errors);
            if (id == null)
            {
                if (errors.Count == before) errors.Add($"{source} needs viewport: a viewport id or the id of a view placed on a sheet.");
                continue;
            }
            edit.Viewport = id.Value;
            if (!seen.Add(id.Value)) { errors.Add($"{source}: viewport {id.Value} is listed twice; put all its changes in one item."); continue; }

            edit.XMm = Number(item["xMm"], source + ".xMm", errors);
            edit.YMm = Number(item["yMm"], source + ".yMm", errors);
            edit.DxMm = Number(item["dxMm"], source + ".dxMm", errors);
            edit.DyMm = Number(item["dyMm"], source + ".dyMm", errors);
            edit.Type = OptionalText(item["type"] ?? item["viewportType"]) ?? defaultType;
            var hasPosition = edit.XMm != null || edit.YMm != null;
            edit.AlignTo = OptionalId(item["alignTo"], source + ".alignTo", errors) ?? (hasPosition ? null : defaultAlignTo);
            edit.AlignBy = ReadAlignBy(item["alignBy"], source + ".alignBy", errors) ?? defaultAlignBy;

            if (edit.AlignTo != null && hasPosition)
                errors.Add($"{source}: give either alignTo or xMm/yMm, not both (dxMm/dyMm may follow either).");
            if (edit.AlignTo != null && edit.AlignTo == edit.Viewport)
                errors.Add($"{source}: a viewport cannot be lined up with itself.");
            foreach (var (name, value) in new[] { ("xMm", edit.XMm), ("yMm", edit.YMm), ("dxMm", edit.DxMm), ("dyMm", edit.DyMm) })
                if (value != null && Math.Abs(value.Value) > MaxSheetMm)
                    errors.Add($"{source}.{name} = {value.Value.ToString(CultureInfo.InvariantCulture)} mm is outside any sheet; sheet positions are paper mm.");
            if (errors.Count != before) continue;
            if (!edit.HasChanges)
            {
                errors.Add($"{source} (viewport {edit.Viewport}) gives nothing to change: xMm/yMm, dxMm/dyMm, type or alignTo.");
                continue;
            }
            result.Add(edit);
        }
        if (result.Count > MaxViewports) errors.Add($"{result.Count} viewports were given; at most {MaxViewports} per call.");
        return result;
    }

    /// <summary>
    /// The new box centre (sheet mm) from the current one: xMm/yMm replace the coordinate they give, then dxMm/dyMm
    /// are added. Alignment is applied by the caller before this, as <paramref name="current"/>.
    /// </summary>
    public static (double X, double Y) Target(ViewportEdit edit, (double X, double Y) current)
    {
        var x = edit.XMm ?? current.X;
        var y = edit.YMm ?? current.Y;
        return (x + (edit.DxMm ?? 0), y + (edit.DyMm ?? 0));
    }

    /// <summary>
    /// Lining up by a model point: the reference viewport shows the point at <paramref name="referenceSheetPoint"/>, the
    /// target at <paramref name="targetSheetPoint"/>; moving the target's box centre by the difference puts it on the same
    /// sheet point. All in the same unit.
    /// </summary>
    public static (double X, double Y) AlignedCenter((double X, double Y) targetCenter, (double X, double Y) referenceSheetPoint,
        (double X, double Y) targetSheetPoint) =>
        (targetCenter.X + referenceSheetPoint.X - targetSheetPoint.X, targetCenter.Y + referenceSheetPoint.Y - targetSheetPoint.Y);

    /// <summary>Why lining two viewports up by a model point would not line up the whole plan; empty when it would.</summary>
    public static List<string> AlignmentWarnings(string source, int referenceScale, int targetScale, double referenceRotationDeg,
        double targetRotationDeg, bool sameViewDirection)
    {
        var warnings = new List<string>();
        if (referenceScale > 0 && targetScale > 0 && referenceScale != targetScale)
            warnings.Add($"{source}: the view is at 1:{targetScale} and the reference at 1:{referenceScale}; only one point lines up.");
        if (Math.Abs(NormalizeDegrees(referenceRotationDeg - targetRotationDeg)) > 0.01)
            warnings.Add($"{source}: the viewport is rotated differently from the reference on its sheet; only one point lines up.");
        if (!sameViewDirection)
            warnings.Add($"{source}: the view looks in another direction than the reference (or is rotated in plan); only one point lines up.");
        return warnings;
    }

    private static double NormalizeDegrees(double degrees)
    {
        var d = degrees % 360;
        if (d > 180) d -= 360;
        if (d < -180) d += 360;
        return d;
    }

    public static string? ReadAlignBy(JToken? token, string path, List<string> errors)
    {
        var text = OptionalText(token);
        if (text == null) return null;
        var squeezed = text.Replace(" ", string.Empty).Replace("_", string.Empty).Replace("-", string.Empty);
        if (squeezed.Equals("model", StringComparison.OrdinalIgnoreCase) || squeezed.Equals("modelpoint", StringComparison.OrdinalIgnoreCase))
            return AlignByModel;
        if (squeezed.Equals("boxcenter", StringComparison.OrdinalIgnoreCase) || squeezed.Equals("boxcentre", StringComparison.OrdinalIgnoreCase) ||
            squeezed.Equals("center", StringComparison.OrdinalIgnoreCase) || squeezed.Equals("centre", StringComparison.OrdinalIgnoreCase))
            return AlignByBoxCenter;
        errors.Add($"{path} '{text}' is not one of: {AlignByModel}, {AlignByBoxCenter}.");
        return null;
    }

    public static long? OptionalId(JToken? token, string path, List<string> errors)
    {
        if (token == null || token.Type == JTokenType.Null) return null;
        if (token.Type == JTokenType.Integer)
        {
            var value = token.Value<long>();
            if (value > 0) return value;
        }
        else if (token.Type == JTokenType.String)
        {
            var text = (token.Value<string>() ?? string.Empty).Trim();
            if (text.Length == 0) return null;
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0) return parsed;
        }
        else if (token.Type == JTokenType.Float)
        {
            var d = token.Value<double>();
            if (d > 0 && Math.Abs(d - Math.Round(d)) < 1e-9) return (long)Math.Round(d);
        }
        errors.Add($"{path} must be a positive element id.");
        return null;
    }

    public static double? Number(JToken? token, string path, List<string> errors)
    {
        if (token == null || token.Type == JTokenType.Null) return null;
        if (token.Type is JTokenType.Integer or JTokenType.Float)
        {
            var value = token.Value<double>();
            if (!double.IsNaN(value) && !double.IsInfinity(value)) return value;
        }
        if (token.Type == JTokenType.String)
        {
            var text = (token.Value<string>() ?? string.Empty).Trim();
            if (text.Length == 0) return null;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && !double.IsNaN(parsed) && !double.IsInfinity(parsed))
                return parsed;
        }
        errors.Add($"{path} must be a number (mm).");
        return null;
    }

    public static JToken? Token(IReadOnlyDictionary<string, object?> args, string key)
    {
        if (!args.TryGetValue(key, out var raw) || raw == null) return null;
        return raw switch
        {
            JToken t => t,
            string s when s.Trim().Length == 0 => null,
            string s when s.TrimStart().StartsWith("[", StringComparison.Ordinal) || s.TrimStart().StartsWith("{", StringComparison.Ordinal) => TryParse(s) ?? new JValue(s),
            string s => new JValue(s),
            _ => TryFrom(raw)
        };
    }

    private static JToken? TryParse(string s)
    {
        try { return JToken.Parse(s); }
        catch (JsonException) { return null; }
    }

    private static JToken? TryFrom(object raw)
    {
        try { return JToken.FromObject(raw); }
        catch (Exception) { return null; }
    }

    private static string? OptionalText(JToken? token)
    {
        if (token == null || token.Type == JTokenType.Null) return null;
        var text = (token.Type == JTokenType.String ? token.Value<string>() ?? string.Empty : token.ToString()).Trim();
        return text.Length == 0 ? null : text;
    }
}

/// <summary>The approval text of revit_set_viewports. Pure.</summary>
public static class ViewportApprovalText
{
    public static string ForSet(IReadOnlyList<ViewportEdit> edits, int invalid, string document)
    {
        var list = string.Join("; ", edits.Take(6).Select(e => $"viewport {e.Viewport.ToString(CultureInfo.InvariantCulture)}: {e.Describe()}"));
        var doc = document.Length > 0 ? $"'{document}'" : "the active document";
        return $"Change {edits.Count} viewport(s) in {doc}: {list}{(edits.Count > 6 ? "; …" : string.Empty)}." +
               (invalid > 0 ? $" The request has {invalid} invalid item(s)." : string.Empty);
    }
}
