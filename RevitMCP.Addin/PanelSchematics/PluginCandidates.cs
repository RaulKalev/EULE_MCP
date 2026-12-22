using System.Globalization;
using Newtonsoft.Json.Linq;

namespace RevitMCP.Addin.PanelSchematics;

/// <summary>
/// Which loaded build of a plugin (PanelSchematicsV2, LightCalcs) answers the connector (issue #194). A hot reload (ricaun AppLoader) leaves
/// the previous build loaded beside the new one, both with the same ApiVersion, so the newest build must be chosen on
/// purpose and every result must say which one answered. No Revit API here, so it is unit-tested.
/// </summary>
public static class PluginCandidates
{
    /// <summary>One loaded assembly that has the plugin's automation entry point.</summary>
    public sealed class Candidate
    {
        /// <summary>Position in AppDomain.GetAssemblies() (load order in practice, later = loaded later).</summary>
        public int LoadOrder { get; init; }
        public int ApiVersion { get; init; }
        public string AssemblyVersion { get; init; } = string.Empty;
        /// <summary>The assembly's file; empty when it was loaded from bytes.</summary>
        public string Location { get; init; } = string.Empty;
        /// <summary>Last write time of <see cref="Location"/> (UTC); null when there is no file to read.</summary>
        public DateTime? FileTimeUtc { get; init; }
        /// <summary>The module version id: different for every build.</summary>
        public string Mvid { get; init; } = string.Empty;
    }

    /// <summary>
    /// The candidate to call: the highest ApiVersion; among equals the newest build: the latest file time when every one
    /// of them has a file, else (or on a tie) the one loaded last. Null when there is none.
    /// </summary>
    public static Candidate? Choose(IReadOnlyList<Candidate> candidates, out string reason)
    {
        reason = string.Empty;
        if (candidates.Count == 0) return null;
        if (candidates.Count == 1)
        {
            reason = "only one loaded";
            return candidates[0];
        }

        var top = candidates.Max(c => c.ApiVersion);
        var best = candidates.Where(c => c.ApiVersion == top).ToList();
        if (best.Count == 1)
        {
            reason = "highest automation API version";
            return best[0];
        }

        if (best.All(c => c.FileTimeUtc.HasValue))
        {
            var newest = best.Max(c => c.FileTimeUtc!.Value);
            var newestFiles = best.Where(c => c.FileTimeUtc!.Value == newest).ToList();
            if (newestFiles.Count == 1)
            {
                reason = "newest file time among builds with the same API version";
                return newestFiles[0];
            }
            best = newestFiles;
        }

        reason = "loaded last among builds with the same API version";
        return best.OrderByDescending(c => c.LoadOrder).First();
    }

    /// <summary>The <c>plugin</c> block of a result: the answering assembly and how it was chosen.</summary>
    public static JObject Describe(Candidate chosen, IReadOnlyList<Candidate> all, string reason) => new()
    {
        ["assemblyVersion"] = chosen.AssemblyVersion,
        ["apiVersion"] = chosen.ApiVersion,
        ["location"] = chosen.Location.Length > 0 ? chosen.Location : null,
        ["fileTimeUtc"] = chosen.FileTimeUtc?.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        ["mvid"] = chosen.Mvid.Length > 0 ? chosen.Mvid : null,
        ["loadOrder"] = chosen.LoadOrder,
        ["candidateCount"] = all.Count,
        ["chosenBy"] = reason
    };

    /// <summary>A warning when more than one plugin build is loaded, so a stale target is visible.</summary>
    public static string? Warning(Candidate chosen, IReadOnlyList<Candidate> all, string pluginName = "PanelSchematicsV2")
    {
        if (all.Count <= 1) return null;
        var others = all.Where(c => !ReferenceEquals(c, chosen)).Select(Text);
        return $"{all.Count} {pluginName} builds are loaded in this Revit session (a hot reload keeps the old one). The connector " +
               $"called {Text(chosen)}; also loaded: {string.Join("; ", others)}. If the answering build is not the one under test, " +
               "restart Revit before trusting the result.";
    }

    private static string Text(Candidate c)
        => (c.Location.Length > 0 ? c.Location : "an assembly loaded from bytes") +
           (c.FileTimeUtc is { } time ? $" ({time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC" : " (no file time") +
           $", API {c.ApiVersion}, load #{c.LoadOrder})";
}
