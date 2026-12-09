namespace RevitMCP.Addin.Tagging;

/// <summary>What revit_place_room_tags tags: rooms (also through a link), MEP spaces, or areas of an area plan.</summary>
public enum SpatialTagKind
{
    Rooms,
    Spaces,
    Areas
}

/// <summary>Where the tag head goes before the offset: the element's location point, or the centre of its extents.</summary>
public enum SpatialTagPosition
{
    Location,
    Center
}

/// <summary>Validated options of revit_preview_place_room_tags / revit_place_room_tags.</summary>
public sealed class SpatialTagOptions
{
    /// <summary>Null when the kind is read from the targets.</summary>
    public SpatialTagKind? Kind { get; set; }
    public SpatialTagPosition Position { get; set; } = SpatialTagPosition.Location;
    /// <summary>Paper offset of the tag head from the chosen point, mm (scaled by the view scale).</summary>
    public double OffsetXMm { get; set; }
    public double OffsetYMm { get; set; }
    public bool AddLeader { get; set; }
    /// <summary>horizontal | vertical | model; null keeps the tag type's default.</summary>
    public string? Orientation { get; set; }
    public bool SkipAlreadyTagged { get; set; } = true;
    public bool HasOffset => Math.Abs(OffsetXMm) > 1e-9 || Math.Abs(OffsetYMm) > 1e-9;
}

/// <summary>
/// Pure parts of room, space and area tagging: options, the paper-to-model offset, the level check for elements seen
/// through a link, tag type name matching and the "already tagged" key. No Revit API; unit tested in RevitMCP.Tests.
/// </summary>
public static class SpatialTagPlanner
{
    public const double FeetToMm = 304.8;
    /// <summary>A linked room counts as on the view's level when their levels' elevations differ by less than this.</summary>
    public const double LevelToleranceMm = 10.0;

    public static SpatialTagOptions? ParseOptions(
        string? kind,
        string? position,
        double offsetXMm,
        double offsetYMm,
        bool addLeader,
        string? orientation,
        bool skipAlreadyTagged,
        out string? error)
    {
        error = null;
        var options = new SpatialTagOptions
        {
            OffsetXMm = offsetXMm,
            OffsetYMm = offsetYMm,
            AddLeader = addLeader,
            SkipAlreadyTagged = skipAlreadyTagged
        };

        if (!string.IsNullOrWhiteSpace(kind))
        {
            var parsed = ParseKind(kind!);
            if (parsed == null)
            {
                error = $"kind '{kind}' is not rooms, spaces or areas.";
                return null;
            }
            options.Kind = parsed;
        }

        switch ((position ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "":
            case "location":
            case "locationpoint":
                options.Position = SpatialTagPosition.Location;
                break;
            case "center":
            case "centre":
                options.Position = SpatialTagPosition.Center;
                break;
            default:
                error = $"position '{position}' is not location or center.";
                return null;
        }

        if (!string.IsNullOrWhiteSpace(orientation))
        {
            var o = orientation!.Trim().ToLowerInvariant();
            if (o != "horizontal" && o != "vertical" && o != "model")
            {
                error = $"orientation '{orientation}' is not horizontal, vertical or model.";
                return null;
            }
            options.Orientation = o;
        }

        if (double.IsNaN(offsetXMm) || double.IsInfinity(offsetXMm) || double.IsNaN(offsetYMm) || double.IsInfinity(offsetYMm) ||
            Math.Abs(offsetXMm) > 1000 || Math.Abs(offsetYMm) > 1000)
        {
            error = "offsetXMm and offsetYMm are paper millimetres between -1000 and 1000.";
            return null;
        }

        return options;
    }

    public static SpatialTagKind? ParseKind(string kind) => kind.Trim().ToLowerInvariant() switch
    {
        "room" or "rooms" => SpatialTagKind.Rooms,
        "space" or "spaces" or "mepspace" or "mepspaces" => SpatialTagKind.Spaces,
        "area" or "areas" => SpatialTagKind.Areas,
        _ => null
    };

    public static string KindName(SpatialTagKind kind) => kind switch
    {
        SpatialTagKind.Rooms => "rooms",
        SpatialTagKind.Spaces => "spaces",
        _ => "areas"
    };

    /// <summary>Paper offset (mm) → model offset in feet at the view scale (1:100 → 100).</summary>
    public static (double X, double Y) ModelOffsetFeet(double offsetXMm, double offsetYMm, int viewScale)
    {
        var scale = viewScale > 0 ? viewScale : 1;
        return (offsetXMm * scale / FeetToMm, offsetYMm * scale / FeetToMm);
    }

    /// <summary>Whether two level elevations (feet, the same origin) are the same level within <see cref="LevelToleranceMm"/>.</summary>
    public static bool SameLevel(double elevationFeetA, double elevationFeetB) =>
        Math.Abs(elevationFeetA - elevationFeetB) * FeetToMm < LevelToleranceMm;

    /// <summary>The key that identifies a tagged element across host and links: "123" or "link:&lt;instance&gt;:&lt;id&gt;".</summary>
    public static string TaggedKey(long linkInstanceId, long elementId) =>
        linkInstanceId > 0 ? new LinkedTagTargetId(linkInstanceId, elementId).Key : elementId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Picks the tag type a name means among (family, type) pairs: "Family: Type" exactly, or a type name, or a family
    /// name with one type. Case-insensitive. Returns the index, or -1 with an error naming the choices.
    /// </summary>
    public static int MatchTagType(IReadOnlyList<(string Family, string Type)> types, string name, out string? error)
    {
        error = null;
        var wanted = (name ?? string.Empty).Trim();
        if (types.Count == 0)
        {
            error = "The document has no tag types of this category: load a tag family first.";
            return -1;
        }

        var comparer = StringComparer.OrdinalIgnoreCase;
        var colon = wanted.IndexOf(':');
        if (colon > 0)
        {
            var family = wanted.Substring(0, colon).Trim();
            var type = wanted.Substring(colon + 1).Trim();
            for (var i = 0; i < types.Count; i++)
                if (comparer.Equals(types[i].Family, family) && comparer.Equals(types[i].Type, type))
                    return i;
        }

        var byType = Enumerable.Range(0, types.Count).Where(i => comparer.Equals(types[i].Type, wanted)).ToList();
        if (byType.Count == 1) return byType[0];

        var byFamily = Enumerable.Range(0, types.Count).Where(i => comparer.Equals(types[i].Family, wanted)).ToList();
        if (byType.Count == 0 && byFamily.Count == 1) return byFamily[0];

        var choices = string.Join(", ", types.Select(t => $"'{t.Family}: {t.Type}'").Take(20));
        error = byType.Count > 1 || byFamily.Count > 1
            ? $"Tag type '{wanted}' matches more than one type; name it as 'Family: Type'. Types: {choices}."
            : $"No tag type '{wanted}'. Types: {choices}.";
        return -1;
    }
}
