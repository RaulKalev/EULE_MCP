using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMCP.Addin.Documentation.Naming;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Families;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.Services;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools.Families;

/// <summary>Registers the family rename tools (reached through revit_rename entity=families). Called once from App.OnStartup.</summary>
public static class RenameFamiliesToolRegistration
{
    public static void Register(ExternalEventHandler handler)
    {
        handler.RegisterTool(new PreviewRenameFamiliesTool());
        handler.RegisterTool(new RenameFamiliesTool());
    }
}

public sealed class PreviewRenameFamiliesTool : IRevitMcpTool
{
    public const string ToolName = "revit_preview_rename_families";
    public string Name => ToolName;

    public string Description =>
        "Previews renaming loadable families without changes. Selector: familyIds (a family, one of its types or an " +
        "instance), familyCategory (category name) and/or nameFilter (substring of the family name). mode " +
        "FindReplace|PrefixSuffix|Template|RegexFindReplace with find, replace, prefix, suffix, template ({Name}). Lists " +
        "old → new name per family, and the families that cannot be renamed with the reason (name taken, invalid " +
        "character, borrowed by another user).";

    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(RenameFamiliesExecutor.Execute(uiapp, request, apply: false, cancellationToken));
}

public sealed class RenameFamiliesTool : IRevitMcpTool, IApprovalSummaryTool
{
    public const string ToolName = "revit_rename_families";
    public string Name => ToolName;

    public string Description =>
        "Renames loadable families in the project (types keep their names; the .rfa file on disk is not renamed). Same " +
        "arguments as the preview. All or nothing: every planned rename is applied in one transaction through temporary " +
        "names, so families can swap names; if Revit refuses one, none is renamed. Families whose new name is taken or " +
        "invalid are left as they are and reported. Requires approval; one undo.";

    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(RenameFamiliesExecutor.Execute(uiapp, request, apply: true, cancellationToken));

    public string? BuildApprovalSummary(UIApplication uiapp, McpToolRequest request)
    {
        var preview = RenameFamiliesExecutor.Execute(uiapp, request, apply: false, CancellationToken.None, summaryOnly: true);
        return preview.Success ? preview.Message : null;
    }
}

internal static class RenameFamiliesExecutor
{
    private const int MaxListed = 300;

    public static McpToolResult Execute(UIApplication uiapp, McpToolRequest request, bool apply, CancellationToken cancellationToken, bool summaryOnly = false)
    {
        var sw = Stopwatch.StartNew();
        var documentTarget = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (documentTarget == null) return documentFailure!;
        var doc = documentTarget.Document;
        var args = request.Arguments;
        if (doc.IsFamilyDocument)
            return Fail(request, $"'{doc.Title}' is a family document; families are renamed in the project that loads them.");

        var mode = ToolArguments.GetString(args, "mode");
        var modeError = RenameEngine.ValidateMode(mode);
        if (modeError != null) return Fail(request, modeError);

        var warnings = new List<string>();
        var families = ResolveFamilies(doc, args, warnings, out var selectorError);
        if (families == null) return Fail(request, selectorError!, warnings);

        var isWorkshared = doc.IsWorkshared;
        var candidates = families.Select(f => new FamilyRenameCandidate
        {
            FamilyId = f.Id.Value,
            Name = f.Name,
            Category = f.FamilyCategory?.Name ?? string.Empty,
            BlockedReason = isWorkshared ? WorksharingBlock(doc, f.Id) : null
        }).ToList();
        var allNames = new FilteredElementCollector(doc).OfClass(typeof(Family)).Select(f => f.Name).ToList();
        var proposals = FamilyRenamePlanner.Plan(candidates, allNames, mode,
            ToolArguments.GetString(args, "find"), ToolArguments.GetString(args, "replace"),
            ToolArguments.GetString(args, "prefix"), ToolArguments.GetString(args, "suffix"),
            ToolArguments.GetString(args, "template"));

        var toRename = proposals.Where(p => p.WillRename).ToList();
        var blocked = proposals.Where(p => p.Action == FamilyRenamePlanner.ActionBlocked).ToList();
        var unchanged = proposals.Count(p => p.Action == FamilyRenamePlanner.ActionUnchanged);

        if (!apply)
        {
            sw.Stop();
            var message = $"{(summaryOnly ? "Rename" : "Preview: would rename")} {toRename.Count} famil{(toRename.Count == 1 ? "y" : "ies")}; {blocked.Count} blocked, {unchanged} unchanged.";
            if (summaryOnly)
            {
                var sample = string.Join("; ", toRename.Take(5).Select(p => $"'{p.OldName}' → '{p.NewName}'"));
                return new McpToolResult
                {
                    RequestId = request.RequestId,
                    Success = toRename.Count > 0,
                    Message = message + (sample.Length > 0 ? " " + sample + (toRename.Count > 5 ? " …" : ".") : string.Empty)
                };
            }
            return Result(request, true, message, proposals, warnings, sw.ElapsedMilliseconds);
        }

        if (toRename.Count == 0)
            return Fail(request, $"No family can be renamed: {blocked.Count} blocked, {unchanged} unchanged.", warnings,
                new { results = proposals.Take(MaxListed).Select(Describe).ToList() });

        var byId = families.ToDictionary(f => f.Id.Value);
        cancellationToken.ThrowIfCancellationRequested();
        string? failure = null;
        using (var transaction = new Transaction(doc, "Revit MCP - Rename Families"))
        {
            transaction.Start();
            try
            {
                // Temporary names first, so a batch that swaps names never collides on the way.
                foreach (var proposal in toRename)
                    byId[proposal.FamilyId].Name = "MCP-rename-" + Guid.NewGuid().ToString("N").Substring(0, 16);
                foreach (var proposal in toRename)
                {
                    try { byId[proposal.FamilyId].Name = proposal.NewName; }
                    catch (Exception ex)
                    {
                        failure = $"Revit refused '{proposal.OldName}' → '{proposal.NewName}': {ex.Message}";
                        throw;
                    }
                }
                TransactionCommitGuard.CommitOrThrow(transaction);
            }
            catch (Exception ex)
            {
                if (transaction.GetStatus() == TransactionStatus.Started) transaction.RollBack();
                failure ??= $"The rename was rolled back: {ex.Message}";
            }
        }
        sw.Stop();

        if (failure != null)
            return Fail(request, failure + " No family was renamed.", warnings, new { results = proposals.Take(MaxListed).Select(Describe).ToList() });

        foreach (var proposal in toRename) proposal.Action = "renamed";
        return Result(request, true,
            $"Renamed {toRename.Count} famil{(toRename.Count == 1 ? "y" : "ies")}; {blocked.Count} blocked, {unchanged} unchanged.",
            proposals, warnings, sw.ElapsedMilliseconds);
    }

    private static List<Family>? ResolveFamilies(Document doc, Dictionary<string, object?> args, List<string> warnings, out string? error)
    {
        error = null;
        var ids = ToolArguments.GetLongArray(args, "familyIds");
        var category = ToolArguments.GetString(args, "familyCategory").Trim();
        var nameFilter = ToolArguments.GetString(args, "nameFilter");
        if (ids.Length == 0 && category.Length == 0 && string.IsNullOrEmpty(nameFilter))
        {
            error = "Give familyIds, familyCategory and/or nameFilter to choose the families to rename.";
            return null;
        }

        IEnumerable<Family> families;
        if (ids.Length > 0)
        {
            var list = new List<Family>();
            foreach (var id in ids.Distinct())
            {
                var family = doc.GetElement(new ElementId(id)) switch
                {
                    Family f => f,
                    FamilySymbol symbol => symbol.Family,
                    FamilyInstance instance => instance.Symbol?.Family,
                    null => null,
                    _ => null
                };
                if (family == null) warnings.Add($"{id} is not a loadable family, family type or family instance; ignored.");
                else list.Add(family);
            }
            families = list;
        }
        else
        {
            families = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>();
        }

        if (ids.Length == 0)
        {
            // In-place families are Family elements too; rename one only when it is named by id.
            var all = families.ToList();
            var inPlace = all.Count(f => f.IsInPlace);
            if (inPlace > 0)
                warnings.Add($"{inPlace} in-place famil{(inPlace == 1 ? "y was" : "ies were")} left out; name one in familyIds to rename it.");
            families = all.Where(f => !f.IsInPlace);
        }
        if (category.Length > 0)
            families = families.Where(f => string.Equals(f.FamilyCategory?.Name, category, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(nameFilter))
            families = families.Where(f => f.Name.IndexOf(nameFilter, StringComparison.OrdinalIgnoreCase) >= 0);

        var result = families.GroupBy(f => f.Id.Value).Select(g => g.First()).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (result.Count == 0)
        {
            error = "No loadable family matched" +
                    (category.Length > 0 ? $" familyCategory '{category}'" : string.Empty) +
                    (!string.IsNullOrEmpty(nameFilter) ? $" nameFilter '{nameFilter}'" : string.Empty) + ".";
            return null;
        }
        return result;
    }

    private static string? WorksharingBlock(Document doc, ElementId id)
    {
        var info = OwnershipReader.Read(doc, id);
        if (info.OwnedByOther) return $"borrowed by another user ({info.Owner})";
        if (info.Central == "updatedInCentral") return "updated in central by another user; reload latest first";
        return null;
    }

    private static object Describe(FamilyRenameProposal p) => new
    {
        familyId = p.FamilyId,
        category = p.Category,
        oldName = p.OldName,
        newName = p.NewName,
        action = p.Action,
        reason = p.Reason
    };

    private static McpToolResult Result(McpToolRequest request, bool success, string message, List<FamilyRenameProposal> proposals,
        List<string> warnings, long durationMs)
    {
        if (proposals.Count > MaxListed) warnings.Add($"Listed {MaxListed} of {proposals.Count} families.");
        return new McpToolResult
        {
            RequestId = request.RequestId,
            Success = success,
            Message = message,
            Warnings = warnings,
            Data = new
            {
                renameCount = proposals.Count(p => p.WillRename || p.Action == "renamed"),
                blockedCount = proposals.Count(p => p.Action == FamilyRenamePlanner.ActionBlocked),
                unchangedCount = proposals.Count(p => p.Action == FamilyRenamePlanner.ActionUnchanged),
                results = proposals.Take(MaxListed).Select(Describe).ToList()
            },
            DurationMs = durationMs
        };
    }

    private static McpToolResult Fail(McpToolRequest request, string message, List<string>? warnings = null, object? data = null) =>
        new() { RequestId = request.RequestId, Success = false, Message = message, Warnings = warnings ?? new List<string>(), Data = data };
}
