using System.Globalization;
using Newtonsoft.Json.Linq;

namespace RevitMCP.Addin.CrossDocument;

/// <summary>Status codes of revit_copy_from_document and its preview.</summary>
public static class CrossDocumentCodes
{
    public const string InvalidSpec = "invalid_spec";
    public const string SourceDocumentNotFound = "source_document_not_found";
    public const string SameDocument = "same_document";
    public const string ViewNotFound = "view_not_found";
    public const string ViewAmbiguous = "view_ambiguous";
    public const string ViewTypeNotCopyable = "view_type_not_copyable";
    public const string ViewNameExists = "view_name_exists";
    public const string TypeNotFound = "type_not_found";
    public const string TypeAmbiguous = "type_ambiguous";
    public const string TypeNameExists = "type_name_exists";
    public const string TypeRenameNotSupported = "type_rename_not_supported";
    public const string ElementNotFound = "element_not_found";
    public const string ElementNotCopyable = "element_not_copyable";
    public const string TargetViewRequired = "target_view_required";
    public const string TargetViewNotFound = "target_view_not_found";
    public const string ViewsIncompatible = "views_incompatible";
    public const string DuplicateTypesAborted = "duplicate_types_aborted";
    public const string TargetNotEditable = "target_not_editable";
}

/// <summary>What to do when the target already has a view or a type of the same name.</summary>
public static class CrossDocumentModes
{
    /// <summary>Views (default) and system types: the copy arrives under a free name ("Name 2"); the target's own is untouched.</summary>
    public const string Rename = "rename";

    /// <summary>Views: the target's view stays and the source's is not copied.</summary>
    public const string Skip = "skip";

    /// <summary>Types (default): the target's type of that name is used, as Revit's own paste does.</summary>
    public const string UseTarget = "useTarget";

    /// <summary>The item is refused; for types brought in along with a view or element, Revit's copy is stopped.</summary>
    public const string Fail = "fail";

    public static readonly string[] ForViews = { Rename, Skip, Fail };
    public static readonly string[] ForTypes = { UseTarget, Rename, Fail };
}

/// <summary>The actions an item can take.</summary>
public static class CrossDocumentActions
{
    public const string Copy = "copy";
    public const string CopyRenamed = "copyRenamed";
    public const string UseTarget = "useTarget";
    public const string Skip = "skip";
    public const string Fail = "fail";
}

/// <summary>The parsed arguments of revit_copy_from_document and its preview.</summary>
public sealed class CrossDocumentCopyRequest
{
    public string SourceDocument { get; set; } = string.Empty;
    public List<string> Views { get; } = new();
    public List<string> Types { get; } = new();
    public List<long> ElementIds { get; } = new();
    public string TargetView { get; set; } = string.Empty;
    public string IfViewExists { get; set; } = CrossDocumentModes.Rename;
    public string IfTypeExists { get; set; } = CrossDocumentModes.UseTarget;
    public bool Atomic { get; set; }
}

/// <summary>A view as the matcher sees it, without Revit.</summary>
public sealed class CrossDocumentViewEntry
{
    public CrossDocumentViewEntry(long id, string name, string viewType, bool isTemplate)
    {
        Id = id;
        Name = name;
        ViewType = viewType;
        IsTemplate = isTemplate;
    }

    public long Id { get; }
    public string Name { get; }

    /// <summary>The Revit ViewType name: DraftingView, Legend, Schedule, FloorPlan…</summary>
    public string ViewType { get; }

    public bool IsTemplate { get; }
}

/// <summary>An element type as the matcher sees it, without Revit.</summary>
public sealed class CrossDocumentTypeEntry
{
    public CrossDocumentTypeEntry(long id, string className, string category, string familyName, string name, bool isFamilySymbol)
    {
        Id = id;
        ClassName = className;
        Category = category;
        FamilyName = familyName;
        Name = name;
        IsFamilySymbol = isFamilySymbol;
    }

    public long Id { get; }

    /// <summary>The API class (TextNoteType, FamilySymbol, WallType…): two types of different classes never collide.</summary>
    public string ClassName { get; }

    public string Category { get; }
    public string FamilyName { get; }
    public string Name { get; }

    /// <summary>A loadable family's type. Revit matches these by family and type name; system types by name within their kind.</summary>
    public bool IsFamilySymbol { get; }

    public string Label => FamilyName.Length > 0 ? $"{FamilyName}: {Name}" : Name;
}

/// <summary>A match of one reference, or why there is none.</summary>
public sealed class CrossDocumentMatch<T> where T : class
{
    public T? Found { get; init; }
    public string? Code { get; init; }
    public string? Reason { get; init; }
}

/// <summary>Pure parsing and decisions behind revit_copy_from_document (docs/copy-between-documents.md).</summary>
public static class CrossDocumentCopyPlanning
{
    public const int MaxItems = 500;

    /// <summary>The view types Revit copies whole between documents, with their contents.</summary>
    public static readonly string[] CopyableViewTypes = { "DraftingView", "Legend", "Schedule" };

    private static readonly string[][] CompatibleViewFamilies =
    {
        new[] { "FloorPlan", "CeilingPlan", "EngineeringPlan", "AreaPlan" },
        new[] { "Section", "Elevation", "Detail" }
    };

    public static CrossDocumentCopyRequest? Parse(Dictionary<string, object?> arguments, out string? error)
    {
        error = null;
        var request = new CrossDocumentCopyRequest
        {
            SourceDocument = (ReadString(arguments, "sourceDocument") ?? string.Empty).Trim(),
            TargetView = (ReadString(arguments, "targetView") ?? string.Empty).Trim(),
            Atomic = ReadBool(arguments, "atomic", false)
        };
        request.Views.AddRange(ReadRefs(ToToken(arguments, "views")));
        request.Types.AddRange(ReadRefs(ToToken(arguments, "types")));

        var ids = ToToken(arguments, "elementIds");
        foreach (var raw in ReadRefs(ids))
        {
            if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                error = $"elementIds must be element ids in the source document (got '{raw}').";
                return null;
            }
            if (!request.ElementIds.Contains(id)) request.ElementIds.Add(id);
        }

        if (request.SourceDocument.Length == 0)
        {
            error = "sourceDocument is required: the open project or template to copy from (title or path, see revit_list_open_documents).";
            return null;
        }

        var viewMode = ReadMode(arguments, "ifViewExists", CrossDocumentModes.Rename, CrossDocumentModes.ForViews, out error);
        if (viewMode == null) return null;
        var typeMode = ReadMode(arguments, "ifTypeExists", CrossDocumentModes.UseTarget, CrossDocumentModes.ForTypes, out error);
        if (typeMode == null) return null;
        request.IfViewExists = viewMode;
        request.IfTypeExists = typeMode;

        var count = request.Views.Count + request.Types.Count + request.ElementIds.Count;
        if (count == 0)
        {
            error = "Nothing to copy: give views (drafting views, legends, schedules), types, or elementIds from the source document.";
            return null;
        }
        if (count > MaxItems)
        {
            error = $"{count} items were asked for; the limit is {MaxItems} per request.";
            return null;
        }
        return request;
    }

    private static string? ReadMode(Dictionary<string, object?> arguments, string key, string fallback, string[] allowed, out string? error)
    {
        error = null;
        var raw = (ReadString(arguments, key) ?? string.Empty).Trim();
        if (raw.Length == 0) return fallback;
        var match = allowed.FirstOrDefault(a => string.Equals(a, raw, StringComparison.OrdinalIgnoreCase));
        if (match == null) error = $"{key} must be {string.Join(", ", allowed.Take(allowed.Length - 1))} or {allowed.Last()} (got '{raw}').";
        return match;
    }

    // ── Views ────────────────────────────────────────────────────────────────

    /// <summary>Why a source view cannot be copied whole, or null when it can.</summary>
    public static string? WhyViewNotCopyable(CrossDocumentViewEntry view, bool isRevisionSchedule = false)
    {
        if (view.IsTemplate)
            return $"'{view.Name}' is a view template; copy view filters with revit_copy_view_filters, or use Transfer Project Standards for templates.";
        if (isRevisionSchedule)
            return $"'{view.Name}' is a title block revision schedule, which belongs to its title block family.";
        if (CopyableViewTypes.Contains(view.ViewType, StringComparer.Ordinal)) return null;
        return $"'{view.Name}' is a {view.ViewType} view. Only drafting views, legends and schedules copy whole between projects; " +
               "a plan, section or 3D view depends on the model it shows. Copy its detail elements with elementIds and targetView instead.";
    }

    /// <summary>A source view by id or name among the views that can be copied. Names are matched case-insensitively.</summary>
    public static CrossDocumentMatch<CrossDocumentViewEntry> FindView(string reference, IReadOnlyList<CrossDocumentViewEntry> views, string sourceTitle)
    {
        if (long.TryParse(reference, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            var byId = views.FirstOrDefault(v => v.Id == id);
            if (byId != null) return new CrossDocumentMatch<CrossDocumentViewEntry> { Found = byId };
        }

        var named = views.Where(v => !v.IsTemplate && string.Equals(v.Name, reference, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 0)
            named = views.Where(v => string.Equals(v.Name, reference, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 1) return new CrossDocumentMatch<CrossDocumentViewEntry> { Found = named[0] };

        // A drafting view and a legend may share a name: prefer the one that can be copied when only one can.
        var copyable = named.Where(v => WhyViewNotCopyable(v) == null).ToList();
        if (copyable.Count == 1) return new CrossDocumentMatch<CrossDocumentViewEntry> { Found = copyable[0] };

        if (named.Count == 0)
            return new CrossDocumentMatch<CrossDocumentViewEntry>
            {
                Code = CrossDocumentCodes.ViewNotFound,
                Reason = $"No view '{reference}' in '{sourceTitle}'. List them with revit_list_views or revit_list_legends and document='{sourceTitle}'."
            };
        return new CrossDocumentMatch<CrossDocumentViewEntry>
        {
            Code = CrossDocumentCodes.ViewAmbiguous,
            Reason = $"'{reference}' names {named.Count} views in '{sourceTitle}' ({string.Join(", ", named.Take(5).Select(v => $"{v.ViewType} {v.Id}"))}); pass the id."
        };
    }

    /// <summary>A target view by id or name, for elementIds that belong to a view. Templates are not targets.</summary>
    public static CrossDocumentMatch<CrossDocumentViewEntry> FindTargetView(string reference, IReadOnlyList<CrossDocumentViewEntry> views, string targetTitle)
    {
        var candidates = views.Where(v => !v.IsTemplate).ToList();
        if (long.TryParse(reference, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            var byId = candidates.FirstOrDefault(v => v.Id == id);
            if (byId != null) return new CrossDocumentMatch<CrossDocumentViewEntry> { Found = byId };
        }
        var named = candidates.Where(v => string.Equals(v.Name, reference, StringComparison.OrdinalIgnoreCase)).ToList();
        if (named.Count == 1) return new CrossDocumentMatch<CrossDocumentViewEntry> { Found = named[0] };
        return new CrossDocumentMatch<CrossDocumentViewEntry>
        {
            Code = named.Count == 0 ? CrossDocumentCodes.TargetViewNotFound : CrossDocumentCodes.ViewAmbiguous,
            Reason = named.Count == 0
                ? $"No view '{reference}' in '{targetTitle}' to copy the elements into."
                : $"'{reference}' names {named.Count} views in '{targetTitle}' ({string.Join(", ", named.Take(5).Select(v => $"{v.ViewType} {v.Id}"))}); pass the id."
        };
    }

    /// <summary>The target's view a copied view would clash with by name: same view type, name case-insensitive.</summary>
    public static CrossDocumentViewEntry? ViewNameClash(CrossDocumentViewEntry source, IEnumerable<CrossDocumentViewEntry> targetViews) =>
        targetViews.FirstOrDefault(v => !v.IsTemplate && v.ViewType == source.ViewType && string.Equals(v.Name, source.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>What a view copy does when the target has one of that name (or not).</summary>
    public static string ViewAction(bool nameExists, string ifViewExists)
    {
        if (!nameExists) return CrossDocumentActions.Copy;
        return ifViewExists switch
        {
            CrossDocumentModes.Skip => CrossDocumentActions.Skip,
            CrossDocumentModes.Fail => CrossDocumentActions.Fail,
            _ => CrossDocumentActions.CopyRenamed
        };
    }

    /// <summary>Whether Revit can copy view-specific elements from a view of one type into one of another.</summary>
    public static bool ViewsCompatible(string sourceViewType, string targetViewType)
    {
        if (sourceViewType == targetViewType) return true;
        return CompatibleViewFamilies.Any(family => family.Contains(sourceViewType) && family.Contains(targetViewType));
    }

    // ── Types ────────────────────────────────────────────────────────────────

    /// <summary>A source type by id, "Family: Type" or bare type name. Names are matched case-insensitively.</summary>
    public static CrossDocumentMatch<CrossDocumentTypeEntry> FindType(string reference, IReadOnlyList<CrossDocumentTypeEntry> types, string sourceTitle)
    {
        if (long.TryParse(reference, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            var byId = types.FirstOrDefault(t => t.Id == id);
            if (byId != null) return new CrossDocumentMatch<CrossDocumentTypeEntry> { Found = byId };
        }

        List<CrossDocumentTypeEntry> named;
        var colon = reference.IndexOf(':');
        if (colon > 0)
        {
            var family = reference.Substring(0, colon).Trim();
            var name = reference.Substring(colon + 1).Trim();
            named = types.Where(t => string.Equals(t.FamilyName, family, StringComparison.OrdinalIgnoreCase) &&
                                     string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            // A type name may itself hold a colon.
            if (named.Count == 0) named = types.Where(t => string.Equals(t.Name, reference, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        else named = types.Where(t => string.Equals(t.Name, reference, StringComparison.OrdinalIgnoreCase)).ToList();

        if (named.Count == 1) return new CrossDocumentMatch<CrossDocumentTypeEntry> { Found = named[0] };
        if (named.Count == 0)
            return new CrossDocumentMatch<CrossDocumentTypeEntry>
            {
                Code = CrossDocumentCodes.TypeNotFound,
                Reason = $"No type '{reference}' in '{sourceTitle}'. Pass an id or \"Family: Type\" (revit_list_family_types or revit_list_text_types with document='{sourceTitle}')."
            };
        return new CrossDocumentMatch<CrossDocumentTypeEntry>
        {
            Code = CrossDocumentCodes.TypeAmbiguous,
            Reason = $"'{reference}' names {named.Count} types in '{sourceTitle}': " +
                     string.Join(", ", named.Take(6).Select(t => $"{t.Label} ({t.Category}, id {t.Id})")) +
                     (named.Count > 6 ? ", …" : string.Empty) + ". Pass \"Family: Type\" or the id."
        };
    }

    /// <summary>
    /// The target's type that a copied type would meet by name, the way Revit decides a duplicate: the same API class and
    /// category, the same name (case-insensitive), and for a loadable family's type also the same family name.
    /// </summary>
    public static CrossDocumentTypeEntry? TypeNameClash(CrossDocumentTypeEntry source, IEnumerable<CrossDocumentTypeEntry> targetTypes) =>
        targetTypes.FirstOrDefault(t => SameKind(source, t) && string.Equals(t.Name, source.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The names a renamed copy must avoid: every target type of the same kind.</summary>
    public static IEnumerable<string> NamesOfKind(CrossDocumentTypeEntry source, IEnumerable<CrossDocumentTypeEntry> targetTypes) =>
        targetTypes.Where(t => SameKind(source, t)).Select(t => t.Name);

    private static bool SameKind(CrossDocumentTypeEntry a, CrossDocumentTypeEntry b) =>
        a.ClassName == b.ClassName &&
        string.Equals(a.Category, b.Category, StringComparison.OrdinalIgnoreCase) &&
        (!a.IsFamilySymbol || string.Equals(a.FamilyName, b.FamilyName, StringComparison.OrdinalIgnoreCase));

    /// <summary>What copying a named type does when the target has one of that name (or not), with a refusal reason when it cannot.</summary>
    public static (string Action, string? Code, string? Reason) TypeAction(CrossDocumentTypeEntry source, bool nameExists, string ifTypeExists, string targetTitle)
    {
        if (!nameExists) return (CrossDocumentActions.Copy, null, null);
        switch (ifTypeExists)
        {
            case CrossDocumentModes.Fail:
                return (CrossDocumentActions.Fail, CrossDocumentCodes.TypeNameExists,
                    $"'{source.Label}' exists in '{targetTitle}' (ifTypeExists=fail).");
            case CrossDocumentModes.Rename when source.IsFamilySymbol:
                return (CrossDocumentActions.Fail, CrossDocumentCodes.TypeRenameNotSupported,
                    $"'{source.Label}' is a loadable family's type, and '{targetTitle}' has the family '{source.FamilyName}' with that type. " +
                    "Revit merges a family by its name, so a renamed copy is not possible here: use ifTypeExists=useTarget, or rename the family in one of the projects first.");
            case CrossDocumentModes.Rename:
                return (CrossDocumentActions.CopyRenamed, null, null);
            default:
                return (CrossDocumentActions.UseTarget, CrossDocumentCodes.TypeNameExists,
                    $"'{source.Label}' exists in '{targetTitle}': the target's type is kept and nothing is copied (ifTypeExists=useTarget). " +
                    "Its definition may differ from the source's; ifTypeExists=rename brings the source's in under a new name.");
        }
    }

    // ── Names ────────────────────────────────────────────────────────────────

    /// <summary>The name itself when free, else "Name 2", "Name 3"… as Revit numbers its own copies. Case-insensitive.</summary>
    public static string UniqueName(string name, IEnumerable<string> taken)
    {
        var set = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        if (!set.Contains(name)) return name;
        for (var n = 2; ; n++)
        {
            var candidate = $"{name} {n}";
            if (!set.Contains(candidate)) return candidate;
        }
    }

    /// <summary>A name to park the target's own element under for the moment the copy arrives.</summary>
    public static string ParkingName(string name, IEnumerable<string> taken) => UniqueName($"{name} (mcp-parked)", taken);

    /// <summary>The approval line: what comes from where, and the name rules.</summary>
    public static string Summary(CrossDocumentCopyRequest request, string targetTitle)
    {
        var parts = new List<string>();
        if (request.Views.Count > 0) parts.Add($"{request.Views.Count} view(s)");
        if (request.Types.Count > 0) parts.Add($"{request.Types.Count} type(s)");
        if (request.ElementIds.Count > 0)
            parts.Add($"{request.ElementIds.Count} element(s)" + (request.TargetView.Length > 0 ? $" (view elements into '{request.TargetView}')" : string.Empty));
        return $"Copy {string.Join(", ", parts)} from '{request.SourceDocument}' into '{targetTitle}'. " +
               $"Same-name views: {request.IfViewExists}; same-name types: {request.IfTypeExists}. The source is not changed. One transaction, one undo.";
    }

    // ── JSON helpers ─────────────────────────────────────────────────────────

    public static List<string> ReadRefs(JToken? raw)
    {
        var result = new List<string>();
        switch (raw)
        {
            case null:
                break;
            case JArray array:
                foreach (var item in array)
                    if (item.Type is JTokenType.String or JTokenType.Integer && !string.IsNullOrWhiteSpace(item.ToString()))
                        result.Add(item.ToString().Trim());
                break;
            default:
                if (raw.Type is JTokenType.String or JTokenType.Integer && !string.IsNullOrWhiteSpace(raw.ToString()))
                    result.Add(raw.ToString().Trim());
                break;
        }
        return result;
    }

    private static JToken? ToToken(Dictionary<string, object?> arguments, string key)
    {
        if (!arguments.TryGetValue(key, out var raw) || raw == null) return null;
        return raw as JToken ?? JToken.FromObject(raw);
    }

    private static string? ReadString(Dictionary<string, object?> arguments, string key)
    {
        var token = ToToken(arguments, key);
        return token == null || token.Type == JTokenType.Null ? null : token.ToString();
    }

    private static bool ReadBool(Dictionary<string, object?> arguments, string key, bool fallback)
    {
        var token = ToToken(arguments, key);
        return token != null && token.Type == JTokenType.Boolean ? token.Value<bool>() : fallback;
    }
}
