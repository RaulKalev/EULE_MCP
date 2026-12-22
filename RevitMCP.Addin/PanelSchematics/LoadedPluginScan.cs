using System.IO;
using System.Reflection;
using Autodesk.Revit.UI;

namespace RevitMCP.Addin.PanelSchematics;

/// <summary>
/// Finds the builds of another RK Tools plugin loaded in this Revit session that have an automation entry point
/// (<c>public static string Run(UIApplication, string)</c>). Used for PanelSchematics and LightCalcs;
/// <see cref="PluginCandidates.Choose"/> picks the one to call.
/// </summary>
internal static class LoadedPluginScan
{
    /// <summary>The candidates in load order, with their Run methods. <paramref name="pluginLoaded"/>: an assembly of that name is loaded, with or without the entry point.</summary>
    public static List<PluginCandidates.Candidate> Find(string assemblyName, string typeName, string runMethod, string apiVersionField,
        out Dictionary<PluginCandidates.Candidate, MethodInfo> runs, out bool pluginLoaded)
    {
        var candidates = new List<PluginCandidates.Candidate>();
        runs = new Dictionary<PluginCandidates.Candidate, MethodInfo>();
        pluginLoaded = false;

        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        for (int order = 0; order < assemblies.Length; order++)
        {
            var assembly = assemblies[order];
            AssemblyName name;
            try { name = assembly.GetName(); }
            catch { continue; }
            if (!string.Equals(name.Name, assemblyName, StringComparison.OrdinalIgnoreCase))
                continue;
            pluginLoaded = true;

            Type? type;
            try { type = assembly.GetType(typeName, throwOnError: false); }
            catch { type = null; }
            if (type == null) continue;

            var run = type.GetMethod(runMethod, BindingFlags.Public | BindingFlags.Static, null,
                new[] { typeof(UIApplication), typeof(string) }, null);
            if (run == null || run.ReturnType != typeof(string)) continue;

            int version = 0;
            try
            {
                if (type.GetField(apiVersionField, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is int v)
                    version = v;
            }
            catch { version = 0; }

            string location = string.Empty;
            DateTime? fileTime = null;
            try
            {
                location = assembly.IsDynamic ? string.Empty : assembly.Location ?? string.Empty;
                if (location.Length > 0 && File.Exists(location))
                    fileTime = File.GetLastWriteTimeUtc(location);
            }
            catch { /* loaded from bytes, or no access: load order decides */ }

            string mvid = string.Empty;
            try { mvid = assembly.ManifestModule.ModuleVersionId.ToString(); }
            catch { mvid = string.Empty; }

            var candidate = new PluginCandidates.Candidate
            {
                LoadOrder = order,
                ApiVersion = version,
                AssemblyVersion = name.Version?.ToString() ?? string.Empty,
                Location = location,
                FileTimeUtc = fileTime,
                Mvid = mvid
            };
            candidates.Add(candidate);
            runs[candidate] = run;
        }
        return candidates;
    }
}
