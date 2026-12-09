using RevitMCP.Addin.Documentation.Naming;

namespace RevitMCP.Addin.Families;

/// <summary>A family the rename may touch, as read from the document.</summary>
public sealed class FamilyRenameCandidate
{
    public long FamilyId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    /// <summary>Set by the caller when the family cannot be renamed here (in-place, borrowed by another user …).</summary>
    public string? BlockedReason { get; set; }
}

/// <summary>One family's planned rename.</summary>
public sealed class FamilyRenameProposal
{
    public long FamilyId { get; set; }
    public string Category { get; set; } = string.Empty;
    public string OldName { get; set; } = string.Empty;
    public string NewName { get; set; } = string.Empty;
    /// <summary>rename | unchanged | blocked</summary>
    public string Action { get; set; } = "unchanged";
    public string? Reason { get; set; }
    public bool WillRename => Action == FamilyRenamePlanner.ActionRename;
}

/// <summary>
/// Pure planning for renaming loadable families (revit_rename entity=families): the new name from the
/// FindReplace / PrefixSuffix / Template / RegexFindReplace transform, names Revit refuses (invalid characters, empty),
/// and collisions with other families of the document or of the same batch. Family names are compared ignoring case,
/// as Revit does. A batch that swaps names is allowed: the tool renames through temporary names. No Revit API; unit
/// tested in RevitMCP.Tests.
/// </summary>
public static class FamilyRenamePlanner
{
    public const string ActionRename = "rename";
    public const string ActionUnchanged = "unchanged";
    public const string ActionBlocked = "blocked";

    public static List<FamilyRenameProposal> Plan(
        IReadOnlyList<FamilyRenameCandidate> candidates,
        IEnumerable<string> allFamilyNames,
        string mode,
        string find,
        string replace,
        string prefix,
        string suffix,
        string template)
    {
        var proposals = new List<FamilyRenameProposal>();
        foreach (var candidate in candidates)
        {
            var proposal = new FamilyRenameProposal
            {
                FamilyId = candidate.FamilyId,
                Category = candidate.Category,
                OldName = candidate.Name,
                NewName = candidate.Name
            };
            proposals.Add(proposal);

            if (candidate.BlockedReason != null)
            {
                proposal.Action = ActionBlocked;
                proposal.Reason = candidate.BlockedReason;
                continue;
            }

            var proposed = RenameEngine.Apply(candidate.Name, mode, find, replace, prefix, suffix, template);
            if (proposed == null)
            {
                proposal.Reason = "the transform leaves the name as it is";
                continue;
            }

            proposal.NewName = proposed;
            if (!IsValidFamilyName(proposed, out var nameError))
            {
                proposal.Action = ActionBlocked;
                proposal.Reason = nameError;
                continue;
            }
            proposal.Action = ActionRename;
        }

        CheckCollisions(proposals, allFamilyNames);
        return proposals;
    }

    /// <summary>
    /// Blocks a rename whose new name another family keeps, or that two families of the batch would both get. A name a
    /// renamed family gives up is free (a swap). Case-insensitive.
    /// </summary>
    private static void CheckCollisions(List<FamilyRenameProposal> proposals, IEnumerable<string> allFamilyNames)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var renamedAway = new HashSet<string>(proposals.Where(p => p.WillRename).Select(p => p.OldName), comparer);
        var kept = new HashSet<string>(allFamilyNames.Where(n => !renamedAway.Contains(n)), comparer);

        // A case-only change of its own name is not a collision with itself.
        foreach (var group in proposals.Where(p => p.WillRename).GroupBy(p => p.NewName, comparer))
        {
            var list = group.ToList();
            if (list.Count > 1)
            {
                foreach (var p in list)
                {
                    p.Action = ActionBlocked;
                    p.Reason = $"{list.Count} families would all be named '{p.NewName}'; family names must be unique.";
                }
                continue;
            }

            var proposal = list[0];
            if (kept.Contains(proposal.NewName) && !comparer.Equals(proposal.NewName, proposal.OldName))
            {
                proposal.Action = ActionBlocked;
                proposal.Reason = $"A family named '{proposal.NewName}' already exists; family names must be unique.";
            }
        }

        // A family blocked above keeps its name, so a rename that counted on that name being freed now collides.
        var changed = true;
        while (changed)
        {
            changed = false;
            var stillTaken = new HashSet<string>(proposals.Where(p => !p.WillRename).Select(p => p.OldName), comparer);
            foreach (var proposal in proposals.Where(p => p.WillRename))
            {
                if (!stillTaken.Contains(proposal.NewName) || comparer.Equals(proposal.NewName, proposal.OldName)) continue;
                proposal.Action = ActionBlocked;
                proposal.Reason = $"A family named '{proposal.NewName}' already exists and keeps its name; family names must be unique.";
                changed = true;
            }
        }
    }

    /// <summary>Names Revit refuses for a family: empty, padded with spaces, or with a character it does not allow.</summary>
    public static bool IsValidFamilyName(string? name, out string error)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            error = "The new family name is empty.";
            return false;
        }
        if (name!.Length != name.Trim().Length)
        {
            error = $"The new family name '{name}' has leading or trailing spaces.";
            return false;
        }
        foreach (var c in name)
        {
            if (FamilyTypeNamePlanner.InvalidNameCharacters.IndexOf(c) >= 0 || char.IsControl(c))
            {
                error = $"The new family name '{name}' contains '{c}', which Revit does not allow in names.";
                return false;
            }
        }
        error = string.Empty;
        return true;
    }
}
