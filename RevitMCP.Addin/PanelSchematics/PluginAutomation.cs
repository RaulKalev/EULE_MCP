using System.Reflection;
using Autodesk.Revit.UI;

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
        public int ApiVersion { get; init; }
        public string AssemblyVersion { get; init; } = string.Empty;
    }

    /// <summary>
    /// The plugin's Run method, or null with the reason (plugin not loaded, too old). <paramref name="requiredApiVersion"/>:
    /// <see cref="PluginAutomationProtocol.RequiredApiVersion"/> for draw and createPages,
    /// <see cref="PluginAutomationProtocol.TestApiVersion"/> for snapshot, selfTest and requests with requireDocument.
    /// <paramref name="purpose"/> completes "the connector cannot …" in the message, <paramref name="userAlternative"/> what
    /// the user can do in the plugin instead.
    /// </summary>
    public static Entry? Find(out string? error, out string? status, int requiredApiVersion = PluginAutomationProtocol.RequiredApiVersion,
        string purpose = "draw", string userAlternative = "run Kirjuta + Joonista in the plugin")
    {
        error = null;
        status = null;
        var candidates = new List<Entry>();
        bool pluginLoaded = false;

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            AssemblyName name;
            try { name = assembly.GetName(); }
            catch { continue; }
            if (!string.Equals(name.Name, PluginAutomationProtocol.AssemblyName, StringComparison.OrdinalIgnoreCase))
                continue;
            pluginLoaded = true;

            Type? type;
            try { type = assembly.GetType(PluginAutomationProtocol.TypeName, throwOnError: false); }
            catch { type = null; }
            if (type == null) continue;

            var run = type.GetMethod(PluginAutomationProtocol.RunMethod, BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(UIApplication), typeof(string) }, null);
            if (run == null || run.ReturnType != typeof(string)) continue;

            int version = 0;
            try
            {
                if (type.GetField(PluginAutomationProtocol.ApiVersionField, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is int v)
                    version = v;
            }
            catch { version = 0; }

            candidates.Add(new Entry { Run = run, ApiVersion = version, AssemblyVersion = name.Version?.ToString() ?? string.Empty });
        }

        var best = candidates.OrderByDescending(c => c.ApiVersion).FirstOrDefault();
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
            error = versionProblem;
            return null;
        }
        return best;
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
