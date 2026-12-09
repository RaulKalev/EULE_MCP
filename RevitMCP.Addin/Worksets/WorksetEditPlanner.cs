namespace RevitMCP.Addin.Worksets;

/// <summary>A user workset as plain data, for <see cref="WorksetEditPlanner"/>.</summary>
public sealed class WorksetInfo
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>The user who owns (has checked out) the workset; empty when nobody does.</summary>
    public string? Owner { get; set; }
}

/// <summary>One requested new workset and what creating it would do.</summary>
public sealed class WorksetCreateItem
{
    public string Name { get; set; } = string.Empty;
    /// <summary>create | exists | invalid | duplicate.</summary>
    public string Action { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public long? ExistingId { get; set; }
    public bool WillCreate => Action == WorksetEditPlanner.Create;
}

/// <summary>One requested rename and what it would do.</summary>
public sealed class WorksetRenameItem
{
    public string Workset { get; set; } = string.Empty;
    public string NewName { get; set; } = string.Empty;
    public long? Id { get; set; }
    public string? OldName { get; set; }
    /// <summary>rename | unchanged | not_found | invalid | name_taken | owned_by_other | duplicate.</summary>
    public string Action { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public bool WillRename => Action == WorksetEditPlanner.Rename;
    /// <summary>A refused item stops the whole call: nothing is renamed.</summary>
    public bool Refused => Action is WorksetEditPlanner.NotFound or WorksetEditPlanner.Invalid or WorksetEditPlanner.NameTaken
        or WorksetEditPlanner.OwnedByOther or WorksetEditPlanner.Duplicate;
}

/// <summary>
/// Pure planning for revit_create_workset, revit_rename_workset and revit_set_workset_visibility: name checks against the
/// document's user worksets, selector lookup, and the visibility words. No Revit API, so it is unit tested.
/// </summary>
public static class WorksetEditPlanner
{
    public const string Create = "create";
    public const string Exists = "exists";
    public const string Invalid = "invalid";
    public const string Duplicate = "duplicate";
    public const string Rename = "rename";
    public const string Unchanged = "unchanged";
    public const string NotFound = "not_found";
    public const string NameTaken = "name_taken";
    public const string OwnedByOther = "owned_by_other";

    public const int MaxNames = 50;

    /// <summary>The visibility of a workset in a view, as Revit's WorksetVisibility names it.</summary>
    public const string Visible = "Visible";
    public const string Hidden = "Hidden";
    public const string UseGlobalSetting = "UseGlobalSetting";

    /// <summary>
    /// The characters Revit refuses in names (NamingUtils.IsValidName). Used when the caller gives no check of its own
    /// and in the messages.
    /// </summary>
    public const string ProhibitedCharacters = "\\:{}[]|;<>?`~";

    public static bool DefaultIsValidName(string name)
        => name.Length > 0 && name.IndexOfAny(ProhibitedCharacters.ToCharArray()) < 0;

    /// <summary>A user workset by numeric id or by name (case-insensitive); null when none matches.</summary>
    public static WorksetInfo? Find(IReadOnlyList<WorksetInfo> worksets, string selector)
    {
        var trimmed = (selector ?? string.Empty).Trim();
        if (trimmed.Length == 0) return null;
        if (long.TryParse(trimmed, out var id))
        {
            var byId = worksets.FirstOrDefault(w => w.Id == id);
            if (byId != null) return byId;
        }
        return worksets.FirstOrDefault(w => string.Equals(w.Name, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Why a name cannot be a workset name, or null when it can.</summary>
    public static string? CheckName(string name, Func<string, bool>? isValidName)
    {
        if (name.Length == 0) return "The name is empty.";
        if (name.Length > 250) return "The name is longer than 250 characters.";
        var valid = (isValidName ?? DefaultIsValidName)(name);
        return valid ? null : $"Revit refuses the name '{name}': it may not contain any of {ProhibitedCharacters}.";
    }

    /// <summary>What creating each requested workset name would do. Names are trimmed; an existing name is skipped, not refused.</summary>
    public static List<WorksetCreateItem> PlanCreate(IEnumerable<string> names, IReadOnlyList<WorksetInfo> existing, Func<string, bool>? isValidName = null)
    {
        var items = new List<WorksetCreateItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in names)
        {
            var name = (raw ?? string.Empty).Trim();
            var item = new WorksetCreateItem { Name = name };
            var problem = CheckName(name, isValidName);
            if (problem != null)
            {
                item.Action = Invalid;
                item.Reason = problem;
            }
            else if (!seen.Add(name))
            {
                item.Action = Duplicate;
                item.Reason = $"'{name}' is named more than once in this call.";
            }
            else if (existing.FirstOrDefault(w => string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase)) is { } match)
            {
                item.Action = Exists;
                item.ExistingId = match.Id;
                item.Reason = $"The workset '{match.Name}' already exists (id {match.Id}).";
            }
            else
            {
                item.Action = Create;
            }
            items.Add(item);
        }
        return items;
    }

    /// <summary>
    /// What each rename would do. A workset owned by another user cannot be renamed; a new name that another workset
    /// already has is refused (renaming in a chain, A to B and B to C, is not supported in one call). currentUser is
    /// the Revit user name, compared case-insensitively with the owner.
    /// </summary>
    public static List<WorksetRenameItem> PlanRename(IEnumerable<(string Workset, string NewName)> renames, IReadOnlyList<WorksetInfo> existing,
        string? currentUser, Func<string, bool>? isValidName = null)
    {
        var items = new List<WorksetRenameItem>();
        var targets = new HashSet<long>();
        var newNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (selector, rawNew) in renames)
        {
            var newName = (rawNew ?? string.Empty).Trim();
            var item = new WorksetRenameItem { Workset = (selector ?? string.Empty).Trim(), NewName = newName };
            items.Add(item);

            var workset = Find(existing, item.Workset);
            if (workset == null)
            {
                item.Action = NotFound;
                item.Reason = $"No user workset '{item.Workset}'.";
                continue;
            }
            item.Id = workset.Id;
            item.OldName = workset.Name;

            var problem = CheckName(newName, isValidName);
            if (problem != null) { item.Action = Invalid; item.Reason = problem; continue; }
            if (!targets.Add(workset.Id))
            {
                item.Action = Duplicate;
                item.Reason = $"The workset '{workset.Name}' is renamed more than once in this call.";
                continue;
            }
            if (string.Equals(workset.Name, newName, StringComparison.Ordinal))
            {
                item.Action = Unchanged;
                item.Reason = "It already has this name.";
                continue;
            }
            if (!newNames.Add(newName))
            {
                item.Action = Duplicate;
                item.Reason = $"Two worksets would be named '{newName}'.";
                continue;
            }
            var other = existing.FirstOrDefault(w => w.Id != workset.Id && string.Equals(w.Name, newName, StringComparison.OrdinalIgnoreCase));
            if (other != null)
            {
                item.Action = NameTaken;
                item.Reason = $"The workset '{other.Name}' (id {other.Id}) already has this name.";
                continue;
            }
            if (!string.IsNullOrEmpty(workset.Owner) && !string.Equals(workset.Owner, currentUser ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                item.Action = OwnedByOther;
                item.Reason = $"'{workset.Name}' is owned by {workset.Owner}: they must relinquish it first.";
                continue;
            }
            item.Action = Rename;
        }
        return items;
    }

    /// <summary>
    /// Visible | Hidden | UseGlobalSetting from the words an agent is likely to pass; null for anything else.
    /// </summary>
    public static string? ParseVisibility(string? value)
    {
        var key = (value ?? string.Empty).Trim().Replace("_", string.Empty).Replace("-", string.Empty).Replace(" ", string.Empty).ToLowerInvariant();
        return key switch
        {
            "visible" or "show" or "shown" or "on" or "true" => Visible,
            "hidden" or "hide" or "off" or "false" => Hidden,
            "useglobalsetting" or "useglobal" or "global" or "default" or "globalsetting" or "reset" => UseGlobalSetting,
            _ => null
        };
    }
}
