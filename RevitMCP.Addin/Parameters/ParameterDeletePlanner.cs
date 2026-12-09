namespace RevitMCP.Addin.Parameters;

/// <summary>A bound project or shared parameter as plain data, for <see cref="ParameterDeletePlanner"/>.</summary>
public sealed class DeletableParameter
{
    public string Name { get; set; } = string.Empty;
    public string? Guid { get; set; }
    public long? ParameterElementId { get; set; }
    public bool IsShared { get; set; }
}

/// <summary>One requested parameter and what deleting it would do.</summary>
public sealed class ParameterDeleteItem
{
    public string Selector { get; set; } = string.Empty;
    /// <summary>delete | not_found | ambiguous | duplicate.</summary>
    public string Action { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public DeletableParameter? Target { get; set; }
    /// <summary>The parameters an ambiguous name matches.</summary>
    public List<DeletableParameter> Matches { get; } = new();
    public bool WillDelete => Action == ParameterDeletePlanner.Delete;
    /// <summary>A refused item stops the whole call: nothing is deleted.</summary>
    public bool Refused => Action is ParameterDeletePlanner.NotFound or ParameterDeletePlanner.Ambiguous;
}

/// <summary>
/// Pure planning for revit_delete_parameters: matches each selector (name, GUID or parameter element id) to one bound
/// project parameter. No Revit API, so it is unit tested.
/// </summary>
public static class ParameterDeletePlanner
{
    public const string Delete = "delete";
    public const string NotFound = "not_found";
    public const string Ambiguous = "ambiguous";
    public const string Duplicate = "duplicate";
    public const int MaxParameters = 50;

    /// <summary>
    /// Plans every selector. A GUID matches a shared parameter's GUID; a whole number matches the parameter element id;
    /// anything else matches the name, case-insensitively. Two parameters with the same name are ambiguous (pass the
    /// GUID or id). A parameter named twice is planned once.
    /// </summary>
    public static List<ParameterDeleteItem> Plan(IEnumerable<string> selectors, IReadOnlyList<DeletableParameter> bound)
    {
        var items = new List<ParameterDeleteItem>();
        var chosen = new HashSet<DeletableParameter>();
        foreach (var raw in selectors)
        {
            var selector = (raw ?? string.Empty).Trim();
            var item = new ParameterDeleteItem { Selector = selector };
            items.Add(item);

            List<DeletableParameter> matches;
            if (System.Guid.TryParse(selector, out var guid))
                matches = bound.Where(p => p.Guid != null && System.Guid.TryParse(p.Guid, out var g) && g == guid).ToList();
            else if (long.TryParse(selector, out var id) && bound.Any(p => p.ParameterElementId == id))
                matches = bound.Where(p => p.ParameterElementId == id).ToList();
            else
                matches = bound.Where(p => string.Equals(p.Name, selector, StringComparison.OrdinalIgnoreCase)).ToList();

            if (selector.Length == 0 || matches.Count == 0)
            {
                item.Action = NotFound;
                item.Reason = selector.Length == 0
                    ? "An empty parameter name."
                    : $"No project parameter '{selector}' is bound in this document (built-in and family parameters cannot be deleted here).";
                continue;
            }
            if (matches.Count > 1)
            {
                item.Action = Ambiguous;
                item.Matches.AddRange(matches);
                item.Reason = $"{matches.Count} parameters are named '{selector}': pass the GUID or parameterElementId of the one to delete.";
                continue;
            }

            item.Target = matches[0];
            if (!chosen.Add(matches[0]))
            {
                item.Action = Duplicate;
                item.Reason = $"'{matches[0].Name}' is already in this call.";
                continue;
            }
            item.Action = Delete;
        }
        return items;
    }

    /// <summary>True when the call may run: something to delete and nothing refused.</summary>
    public static bool Ready(IReadOnlyCollection<ParameterDeleteItem> items)
        => items.Count > 0 && items.Any(i => i.WillDelete) && !items.Any(i => i.Refused);
}
