using RevitMCP.Addin.ViewFilters;

namespace RevitMCP.Addin.ViewTemplates;

/// <summary>One category a plan shows or hides.</summary>
public sealed class CategoryVisibilityChange
{
    public CategoryVisibilityChange(ViewTemplateCategory category, bool hide)
    {
        Category = category;
        Hide = hide;
    }

    public ViewTemplateCategory Category { get; }
    public bool Hide { get; }
}

/// <summary>
/// Resolves hideCategories / showCategories against the categories of a view or a view template and keeps the ones
/// that change. Shared by revit_set_view_templates and revit_set_view_category_visibility. Pure, unit tested.
/// </summary>
public static class CategoryVisibilityPlanner
{
    /// <param name="label">Prefix of messages: "templates[0] ('EN plan')".</param>
    /// <param name="owner">"template" or "view", for messages.</param>
    public static List<CategoryVisibilityChange> Plan(IEnumerable<string> hide, IEnumerable<string> show,
        IReadOnlyList<ViewTemplateCategory> categories, string label, string owner, string viewType, List<string> problems)
    {
        var changes = new List<CategoryVisibilityChange>();
        var refs = categories.Select(c => new NamedRef(c.Id, c.Name, c.BuiltInName)).ToList();
        var seen = new Dictionary<long, string>();
        foreach (var reference in hide) One(reference, true);
        foreach (var reference in show) One(reference, false);
        return changes;

        void One(string reference, bool hideIt)
        {
            var found = ViewTemplatePlanner.Resolve(reference, refs, "category", label, problems, owner);
            if (found == null) return;
            var category = categories.First(c => c.Id == found.Id);
            if (seen.TryGetValue(category.Id, out var earlier))
            {
                problems.Add($"{label}: '{reference}' and '{earlier}' are the same category ('{category.Name}').");
                return;
            }
            seen[category.Id] = reference;
            if (!category.CanHide)
            {
                problems.Add($"{label}: category '{category.Name}' cannot be hidden or shown in a {viewType} {owner}.");
                return;
            }
            if (category.Hidden == hideIt) return;
            changes.Add(new CategoryVisibilityChange(category, hideIt));
        }
    }
}

/// <summary>What one item of revit_set_view_category_visibility asks for.</summary>
public sealed class ViewCategoryVisibilityEdit
{
    public string Source { get; set; } = string.Empty;
    /// <summary>The view's name or id.</summary>
    public string View { get; set; } = string.Empty;
    public List<string> HideCategories { get; } = new();
    public List<string> ShowCategories { get; } = new();
}

/// <summary>The view a <see cref="ViewCategoryVisibilityEdit"/> works on, read from Revit. Plain data.</summary>
public sealed class ViewCategoryVisibilityState
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ViewType { get; set; } = string.Empty;
    public List<ViewTemplateCategory> Categories { get; set; } = new();
    /// <summary>The view's template, when it has one.</summary>
    public string? TemplateName { get; set; }
    /// <summary>Category kinds (Model, Annotation, AnalyticalModel) whose visibility the template controls → the V/G parameter's name.</summary>
    public Dictionary<string, string> TemplateControls { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>What one item does to one view.</summary>
public sealed class ViewCategoryVisibilityPlan
{
    public List<ViewTemplateChange> Changes { get; } = new();
    public List<long> Hide { get; } = new();
    public List<long> Show { get; } = new();
    public List<string> Problems { get; } = new();

    public string Action => Problems.Count > 0 ? "invalid" : Changes.Count > 0 ? "edit" : "unchanged";
}

/// <summary>Plans revit_set_view_category_visibility. Pure, unit tested.</summary>
public static class ViewCategoryVisibilityPlanner
{
    public static ViewCategoryVisibilityPlan Plan(ViewCategoryVisibilityEdit edit, ViewCategoryVisibilityState state)
    {
        var plan = new ViewCategoryVisibilityPlan();
        var label = $"{edit.Source} ('{state.Name}')";
        var changes = CategoryVisibilityPlanner.Plan(edit.HideCategories, edit.ShowCategories, state.Categories, label, "view",
            state.ViewType, plan.Problems);

        var refusedKinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in changes)
        {
            var kind = change.Category.Kind;
            if (state.TemplateName != null && state.TemplateControls.TryGetValue(kind, out var parameterName))
            {
                if (refusedKinds.Add(kind))
                    plan.Problems.Add($"{label}: the view's template '{state.TemplateName}' controls the visibility of " +
                                      $"{KindWords(kind)} ('{parameterName}'), so '{change.Category.Name}' cannot be changed in the view. " +
                                      "Change it on the template with revit_set_view_templates (every view using it changes), or stop " +
                                      $"the template controlling '{parameterName}' (revit_set_view_templates exclude).");
                continue;
            }
            (change.Hide ? plan.Hide : plan.Show).Add(change.Category.Id);
            plan.Changes.Add(new ViewTemplateChange("category", change.Category.Name,
                change.Hide ? "visible" : "hidden", change.Hide ? "hidden" : "visible"));
        }
        return plan;
    }

    private static string KindWords(string kind) => kind switch
    {
        "Model" => "model categories",
        "Annotation" => "annotation categories",
        "AnalyticalModel" => "analytical model categories",
        _ => $"{kind} categories"
    };
}
