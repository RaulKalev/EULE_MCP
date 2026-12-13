using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RevitMCP.Addin.PanelSchematics;

/// <summary>
/// Circuits moved to another panel (PanelSchematics #92, PR #98). A moved circuit keeps its "id", so the symbol drawn
/// for it on the OLD panel's schematic stays linked to it. The plugin now (a) never writes the circuit's values into
/// a symbol that sits on another panel's schematic, and (b) leaves such symbols on the drawing in the automation path,
/// listing them in <c>movedAway</c>; the user decides in the Kilbiskeemid window what becomes of the slot. The
/// connector follows both rules and never deletes those symbols. No Revit API here, so it is unit-tested.
/// </summary>
public static class PanelSchematicsMovedRows
{
    /// <summary>
    /// May a drawn symbol still receive a circuit's values? <paramref name="viewOwnerPanelIds"/> are the panels whose
    /// schematic the symbol's view is (empty: not a panel schematic, or unknown). Only a symbol proven to sit on ANOTHER
    /// panel's schematic is skipped. Same rule as the plugin's <c>MovedRowsPlan.MaySyncDrawnSymbol</c>.
    /// </summary>
    public static bool MaySyncDrawnSymbol(ICollection<long>? viewOwnerPanelIds, long? circuitPanelId)
    {
        if (viewOwnerPanelIds == null || viewOwnerPanelIds.Count == 0)
            return true;
        if (!circuitPanelId.HasValue)
            return true;
        return viewOwnerPanelIds.Contains(circuitPanelId.Value);
    }

    /// <summary>One entry of the plugin's <c>movedAway</c>.</summary>
    public sealed class MovedAway
    {
        /// <summary>The slot on this panel's schematic; 0 when the drawing does not say.</summary>
        public int ReaNr { get; init; }
        public string? GroupNr { get; init; }
        public string? GroupName { get; init; }
        /// <summary>The panel the circuit is on now (its name, or "ühegi kilbita" when on none).</summary>
        public string? NowOnPanel { get; init; }
        public string? Handling { get; init; }

        public string Text
        {
            get
            {
                var row = ReaNr > 0 ? $"Rea Nr {ReaNr}" : "a symbol without Rea Nr";
                var group = string.Join(" ", new[] { GroupNr, GroupName }.Where(v => !string.IsNullOrWhiteSpace(v)));
                return (group.Length > 0 ? $"{row} ({group})" : row) + (NowOnPanel != null ? $" → now on {NowOnPanel}" : "");
            }
        }
    }

    /// <summary>The <c>movedAway</c> entries of a plugin answer; empty for a plugin before PR #98.</summary>
    public static List<MovedAway> Read(JObject answer)
    {
        var list = new List<MovedAway>();
        if (answer["movedAway"] is not JArray array) return list;
        foreach (var item in array.OfType<JObject>())
        {
            var reaNr = item["reaNr"];
            list.Add(new MovedAway
            {
                ReaNr = reaNr?.Type == JTokenType.Integer ? (int)reaNr : 0,
                GroupNr = Text(item["groupNr"]),
                GroupName = Text(item["groupName"]),
                NowOnPanel = Text(item["nowOnPanel"]),
                Handling = Text(item["handling"])
            });
        }
        return list;
    }

    /// <summary>The warning for an answer with moved-away symbols: what they are, and that the user resolves them in the window.</summary>
    public static string? Warning(IReadOnlyList<MovedAway> moved)
    {
        if (moved.Count == 0) return null;
        return $"{moved.Count} symbol(s) on this panel's schematic belong to circuits now on another panel: " +
               string.Join("; ", moved.Take(10).Select(m => m.Text)) + (moved.Count > 10 ? $"; and {moved.Count - 10} more" : "") +
               ". The plugin left them on the drawing unchanged (no row added, none renumbered, nothing deleted). Tell the user to " +
               "resolve them in the Kilbiskeemid window: open this panel and run Kirjuta + Joonista, which asks what becomes of each " +
               "slot (keep an empty row, add a reserve, remove and renumber, or cancel). Do NOT delete these symbols or renumber " +
               "rows for them through the connector.";
    }

    private static string? Text(JToken? token) => token == null || token.Type == JTokenType.Null
        ? null
        : token.Type == JTokenType.String ? (string?)token : token.ToString(Formatting.None);
}
