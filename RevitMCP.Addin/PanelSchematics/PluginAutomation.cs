using System.Reflection;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RevitMCP.Addin.PanelSchematics;

/// <summary>
/// Calls the PanelSchematics plugin's automation API in the same Revit session. The plugin is another add-in (and in
/// Revit 2026 another assembly load context), so it is found by name and called by reflection; only the
/// <see cref="UIApplication"/> (Revit's own type) and JSON text cross. See <see cref="PluginAutomationProtocol"/>.
/// </summary>
internal static class PluginAutomation
{
    public sealed class Entry
    {
        public MethodInfo Run { get; init; } = null!;
        public int ApiVersion => Candidate.ApiVersion;
        public string AssemblyVersion => Candidate.AssemblyVersion;
        public PluginCandidates.Candidate Candidate { get; init; } = null!;
        public IReadOnlyList<PluginCandidates.Candidate> All { get; init; } = Array.Empty<PluginCandidates.Candidate>();
        public string ChosenBy { get; init; } = string.Empty;

        /// <summary>The <c>plugin</c> block of every result: which assembly answered (path, file time, version) and how it was chosen.</summary>
        public JObject Describe() => PluginCandidates.Describe(Candidate, All, ChosenBy);

        /// <summary>Adds the several-builds-loaded warning, when it applies.</summary>
        public void AddWarnings(List<string> warnings)
        {
            if (PluginCandidates.Warning(Candidate, All) is { } warning)
                warnings.Add(warning);
        }
    }

    /// <summary>
    /// The plugin's Run method, or null with the reason (plugin not loaded, too old). <paramref name="requiredApiVersion"/>:
    /// <see cref="PluginAutomationProtocol.RequiredApiVersion"/> for draw and createPages,
    /// <see cref="PluginAutomationProtocol.TestApiVersion"/> for snapshot, selfTest and requests with requireDocument.
    /// <paramref name="purpose"/> completes "the connector cannot …" in the message, <paramref name="userAlternative"/> what
    /// the user can do in the plugin instead. When a hot reload left several builds loaded, the newest one is chosen
    /// (<see cref="PluginCandidates.Choose"/>, issue #194).
    /// </summary>
    public static Entry? Find(out string? error, out string? status, int requiredApiVersion = PluginAutomationProtocol.RequiredApiVersion,
        string purpose = "draw", string userAlternative = "run Kirjuta + Joonista in the plugin")
    {
        error = null;
        status = null;
        var candidates = LoadedPluginScan.Find(PluginAutomationProtocol.AssemblyName, PluginAutomationProtocol.TypeName,
            PluginAutomationProtocol.RunMethod, PluginAutomationProtocol.ApiVersionField, out var runs, out var pluginLoaded);

        var best = PluginCandidates.Choose(candidates, out var reason);
        if (best == null)
        {
            status = "plugin_unavailable";
            error = pluginLoaded
                ? "The loaded PanelSchematics plugin has no automation API (or was built for another Revit version), so the " +
                  $"connector cannot {purpose}. Update the plugin to the version with docs/ai-automation-api.md, or ask the user to " +
                  userAlternative + "."
                : $"The PanelSchematics plugin (Kilbiskeemid) is not loaded in this Revit session, so the connector cannot {purpose}. " +
                  "Ask the user to " + userAlternative + " instead.";
            return null;
        }

        var versionProblem = PluginAutomationProtocol.CheckApiVersion(best.ApiVersion, requiredApiVersion);
        if (versionProblem != null)
        {
            status = "plugin_unavailable";
            error = versionProblem + $" (Plugin build found: {(best.Location.Length > 0 ? best.Location : "loaded from bytes")}" +
                    (candidates.Count > 1 ? $", one of {candidates.Count} loaded builds" : "") + ".)";
            return null;
        }
        return new Entry { Run = runs[best], Candidate = best, All = candidates, ChosenBy = reason };
    }

    /// <summary>Runs one request; exceptions thrown by the plugin come back as a failed answer.</summary>
    public static PluginAutomationProtocol.Answer Call(Entry entry, UIApplication uiapp, string requestJson)
    {
        try
        {
            return PluginAutomationProtocol.ParseAnswer(entry.Run.Invoke(null, new object[] { uiapp, requestJson }) as string);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            return new PluginAutomationProtocol.Answer { Ok = false, Status = "failed", Message = "The PanelSchematics plugin failed: " + ex.InnerException.Message };
        }
        catch (Exception ex)
        {
            return new PluginAutomationProtocol.Answer { Ok = false, Status = "failed", Message = "Calling the PanelSchematics plugin failed: " + ex.Message };
        }
    }
}
