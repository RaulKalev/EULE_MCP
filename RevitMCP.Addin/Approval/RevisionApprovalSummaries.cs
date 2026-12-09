using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Tools;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Approval;

/// <summary>Approval summaries of the revision tools (docs/revisions.md), for ApprovalSummaryBuilder's default case.</summary>
public static class RevisionApprovalSummaries
{
    public static string? TryBuild(McpToolRequest request)
    {
        var args = request.Arguments;
        switch (request.ToolName)
        {
            case "revit_create_revision_clouds":
            {
                var revision = args.TryGetValue("revision", out var r) && r != null && r.ToString() is { Length: > 0 } text
                    ? $"revision {text}"
                    : "the last revision that is not issued";
                var viewId = ToolArguments.GetLong(args, "viewId");
                return $"Draw {Count(args, "clouds")} revision cloud(s) on {revision} in " +
                       (viewId > 0 ? $"view {viewId}." : "the active view.");
            }
            case "revit_set_sheet_revisions":
            {
                var mode = ToolArguments.GetString(args, "mode", "add").ToLowerInvariant();
                var sheets = ToolArguments.GetBool(args, "allSheets")
                    ? "every sheet"
                    : $"{ToolArguments.GetLongArray(args, "sheetIds").Length + ToolArguments.GetStringArray(args, "sheetNumbers").Length} sheet(s)";
                var revisions = Count(args, "revisions");
                return mode switch
                {
                    "remove" or "delete" => $"Take {revisions} revision(s) off {sheets} (Revisions on Sheet).",
                    "set" or "replace" => $"Set the Revisions on Sheet of {sheets} to exactly {revisions} revision(s).",
                    _ => $"Add {revisions} existing revision(s) to {sheets} (Revisions on Sheet)."
                };
            }
            case "revit_edit_revisions":
            {
                var entries = Array(args, "revisions");
                var issue = entries?.Count(e => e is JObject o && o["issued"]?.Type == JTokenType.Boolean && o["issued"]!.Value<bool>()) ?? 0;
                var reopen = entries?.Count(e => e is JObject o && o["issued"]?.Type == JTokenType.Boolean && !o["issued"]!.Value<bool>()) ?? 0;
                var parts = new List<string> { $"Edit {entries?.Count ?? 0} revision(s)" };
                if (issue > 0) parts.Add($"mark {issue} issued");
                if (reopen > 0) parts.Add($"reopen {reopen} (un-issue)");
                return string.Join(", ", parts) + ".";
            }
            default:
                return null;
        }
    }

    private static JArray? Array(Dictionary<string, object?> args, string key)
    {
        args.TryGetValue(key, out var raw);
        return raw as JArray ?? (raw is string s ? ToolArguments.TryParseJArray(s) : null);
    }

    private static int Count(Dictionary<string, object?> args, string key) => Array(args, key)?.Count ?? 0;
}
