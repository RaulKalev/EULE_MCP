using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Documentation.Viewports;
using RevitMCP.Addin.ViewTemplates;
using RevitMCP.Bridge;
using Xunit;

namespace RevitMCP.Tests;

/// <summary>
/// Views and viewports: revit_set_viewports (move, type, line up across sheets), placement options of
/// revit_place_views_on_sheets, revit_set_view_category_visibility, and the crop-region tools on the bridge.
/// </summary>
public class ViewportToolTests
{
    private static (List<ViewportEdit> Edits, List<string> Errors) Viewports(object args)
    {
        var errors = new List<string>();
        var dict = JObject.FromObject(args).Properties().ToDictionary(p => p.Name, p => (object?)p.Value);
        return (ViewportRequestParser.ReadEdits(dict, errors), errors);
    }

    [Fact]
    public void Reads_full_items_and_bare_ids()
    {
        var (edits, errors) = Viewports(new
        {
            viewports = new object[] { new { viewport = 11, xMm = 420, yMm = 297.5, type = "No title" }, 12, "13" },
            alignTo = 10
        });

        Assert.Empty(errors);
        Assert.Equal(3, edits.Count);
        Assert.Equal(420, edits[0].XMm);
        Assert.Equal(297.5, edits[0].YMm);
        Assert.Equal("No title", edits[0].Type);
        Assert.Null(edits[0].AlignTo); // a position wins over the default alignTo
        Assert.Equal(10, edits[1].AlignTo);
        Assert.Equal(ViewportRequestParser.AlignByModel, edits[1].AlignBy);
        Assert.Equal(13, edits[2].Viewport);
    }

    [Fact]
    public void Default_type_and_alignBy_apply_to_items()
    {
        var (edits, errors) = Viewports(new { viewports = new object[] { 5, new { viewport = 6, type = "Own" } }, type = "Title only", alignTo = 4, alignBy = "box centre" });

        Assert.Empty(errors);
        Assert.Equal("Title only", edits[0].Type);
        Assert.Equal("Own", edits[1].Type);
        Assert.All(edits, e => Assert.Equal(ViewportRequestParser.AlignByBoxCenter, e.AlignBy));
    }

    [Theory]
    [InlineData("{\"viewports\":[{\"viewport\":1,\"xMm\":10,\"yMm\":10,\"alignTo\":2}]}", "either alignTo or xMm/yMm")]
    [InlineData("{\"viewports\":[{\"viewport\":1,\"alignTo\":1}]}", "lined up with itself")]
    [InlineData("{\"viewports\":[{\"viewport\":1}]}", "nothing to change")]
    [InlineData("{\"viewports\":[{\"xMm\":1}]}", "needs viewport")]
    [InlineData("{\"viewports\":[{\"viewport\":1,\"xMm\":120000,\"yMm\":0}]}", "outside any sheet")]
    [InlineData("{\"viewports\":[{\"viewport\":1,\"dxMm\":5},{\"viewport\":1,\"dyMm\":5}]}", "listed twice")]
    [InlineData("{\"viewports\":[{\"viewport\":1,\"alignTo\":2,\"alignBy\":\"diagonal\"}]}", "is not one of")]
    [InlineData("{\"viewports\":[{\"viewport\":-4,\"dxMm\":5}]}", "positive element id")]
    [InlineData("{}", "Provide 'viewports'")]
    public void Rejects_bad_requests(string json, string expected)
    {
        var errors = new List<string>();
        var dict = JObject.Parse(json).Properties().ToDictionary(p => p.Name, p => (object?)p.Value);
        ViewportRequestParser.ReadEdits(dict, errors);
        Assert.Contains(errors, e => e.Contains(expected, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Target_replaces_given_coordinates_then_adds_the_move()
    {
        var edit = new ViewportEdit { XMm = 100, DyMm = -5 };
        Assert.Equal((100.0, 195.0), ViewportRequestParser.Target(edit, (50, 200)));
        Assert.Equal((53.0, 200.0), ViewportRequestParser.Target(new ViewportEdit { DxMm = 3 }, (50, 200)));
    }

    [Fact]
    public void Aligned_centre_moves_the_target_by_the_model_point_difference()
    {
        // The reference shows the model point at (300, 200) on its sheet; the target shows it at (280, 230)
        // with its box centre at (400, 300): moving by (+20, -30) puts the point on the same sheet spot.
        var center = ViewportRequestParser.AlignedCenter((400, 300), (300, 200), (280, 230));
        Assert.Equal(420, center.X, 6);
        Assert.Equal(270, center.Y, 6);
    }

    [Fact]
    public void Alignment_warns_for_another_scale_rotation_or_direction()
    {
        Assert.Empty(ViewportRequestParser.AlignmentWarnings("v[0]", 100, 100, 0, 360, true));
        var warnings = ViewportRequestParser.AlignmentWarnings("v[0]", 100, 50, 0, 90, false);
        Assert.Equal(3, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("1:50") && w.Contains("1:100"));
    }

    [Fact]
    public void Approval_text_names_each_change()
    {
        var (edits, _) = Viewports(new { viewports = new object[] { new { viewport = 7, alignTo = 3 }, new { viewport = 8, xMm = 10, yMm = 20, type = "Plain" } } });
        var text = ViewportApprovalText.ForSet(edits, 0, "EN.rvt");
        Assert.Contains("2 viewport(s)", text);
        Assert.Contains("line up with 3 (model)", text);
        Assert.Contains("centre to (10, 20) mm", text);
        Assert.Contains("type 'Plain'", text);
        Assert.Contains("'EN.rvt'", text);
    }

    // ── Category visibility in views ──────────────────────────────────────

    private static ViewCategoryVisibilityState ViewState(string? template = null, params (string Kind, string Parameter)[] controls)
    {
        var state = new ViewCategoryVisibilityState
        {
            Id = 500,
            Name = "1. korrus ATS",
            ViewType = "FloorPlan",
            TemplateName = template,
            Categories =
            {
                new ViewTemplateCategory { Id = 10, Name = "Doors", BuiltInName = "OST_Doors", Kind = "Model", CanHide = true },
                new ViewTemplateCategory { Id = 11, Name = "Furniture", BuiltInName = "OST_Furniture", Kind = "Model", CanHide = true, Hidden = true },
                new ViewTemplateCategory { Id = 13, Name = "Grids", BuiltInName = "OST_Grids", Kind = "Annotation", CanHide = true },
                new ViewTemplateCategory { Id = 14, Name = "Sheets", BuiltInName = "OST_Sheets", Kind = "Annotation", CanHide = false }
            }
        };
        foreach (var (kind, parameter) in controls) state.TemplateControls[kind] = parameter;
        return state;
    }

    private static List<ViewCategoryVisibilityEdit> VisibilityEdits(string json, List<string> errors) =>
        ViewTemplateRequestParser.ReadViewVisibilityEdits(new Dictionary<string, object?> { ["views"] = JToken.Parse(json) }, "views", errors);

    [Fact]
    public void Plans_hide_and_show_on_a_view_without_template()
    {
        var errors = new List<string>();
        var edit = Assert.Single(VisibilityEdits("[{\"view\":\"1. korrus ATS\",\"hideCategories\":[\"OST_Doors\",\"Grids\"],\"showCategories\":\"Furniture\"}]", errors));
        Assert.Empty(errors);

        var plan = ViewCategoryVisibilityPlanner.Plan(edit, ViewState());
        Assert.Empty(plan.Problems);
        Assert.Equal("edit", plan.Action);
        Assert.Equal(new long[] { 10, 13 }, plan.Hide);
        Assert.Equal(new long[] { 11 }, plan.Show);
        Assert.Contains(plan.Changes, c => c.Name == "Doors" && c.From == "visible" && c.To == "hidden");
    }

    [Fact]
    public void Already_in_that_state_is_unchanged()
    {
        var errors = new List<string>();
        var edit = Assert.Single(VisibilityEdits("[{\"view\":500,\"hideCategories\":[\"Furniture\"]}]", errors));
        var plan = ViewCategoryVisibilityPlanner.Plan(edit, ViewState());
        Assert.Equal("unchanged", plan.Action);
    }

    [Fact]
    public void A_template_that_controls_the_kind_refuses_it_and_says_what_to_do()
    {
        var errors = new List<string>();
        var edit = Assert.Single(VisibilityEdits("[{\"view\":500,\"hideCategories\":[\"Doors\",\"Furniture\",\"Grids\"],\"showCategories\":[]}]", errors));
        var plan = ViewCategoryVisibilityPlanner.Plan(edit, ViewState("EN Plaan", ("Model", "V/G Overrides Model")));

        var problem = Assert.Single(plan.Problems); // one message per kind, not per category
        Assert.Contains("'EN Plaan'", problem);
        Assert.Contains("revit_set_view_templates", problem);
        Assert.Equal("invalid", plan.Action);
        Assert.Equal(new long[] { 13 }, plan.Hide); // annotation is not controlled by the template
    }

    [Fact]
    public void A_template_that_does_not_control_the_kind_lets_the_view_change()
    {
        var errors = new List<string>();
        var edit = Assert.Single(VisibilityEdits("[{\"view\":500,\"hideCategories\":[\"Doors\"]}]", errors));
        var plan = ViewCategoryVisibilityPlanner.Plan(edit, ViewState("EN Plaan", ("Annotation", "V/G Overrides Annotation")));
        Assert.Empty(plan.Problems);
        Assert.Equal(new long[] { 10 }, plan.Hide);
    }

    [Fact]
    public void Unknown_or_fixed_categories_are_problems_worded_for_a_view()
    {
        var errors = new List<string>();
        var edit = Assert.Single(VisibilityEdits("[{\"view\":500,\"hideCategories\":[\"Dors\",\"Sheets\"]}]", errors));
        var plan = ViewCategoryVisibilityPlanner.Plan(edit, ViewState());
        Assert.Contains(plan.Problems, p => p.Contains("not a category of this view") && p.Contains("'Doors'"));
        Assert.Contains(plan.Problems, p => p.Contains("cannot be hidden or shown in a FloorPlan view"));
    }

    [Theory]
    [InlineData("[{\"hideCategories\":[\"Doors\"]}]", "needs view")]
    [InlineData("[{\"view\":1}]", "nothing to change")]
    [InlineData("[{\"view\":1,\"hideCategories\":[\"Doors\"],\"showCategories\":[\"doors\"]}]", "in both")]
    [InlineData("[{\"view\":1,\"hideCategories\":[\"Doors\"]},{\"view\":\"1\",\"showCategories\":[\"Doors\"]}]", "listed twice")]
    public void Rejects_bad_visibility_requests(string json, string expected)
    {
        var errors = new List<string>();
        VisibilityEdits(json, errors);
        Assert.Contains(errors, e => e.Contains(expected, StringComparison.OrdinalIgnoreCase));
    }

    // ── Bridge surface ────────────────────────────────────────────────────

    [Theory]
    [InlineData("revit_preview_set_view_crop_regions")]
    [InlineData("revit_set_view_crop_regions")]
    [InlineData("revit_list_viewport_types")]
    [InlineData("revit_preview_set_viewports")]
    [InlineData("revit_set_viewports")]
    [InlineData("revit_preview_set_view_category_visibility")]
    [InlineData("revit_set_view_category_visibility")]
    public void New_tools_are_in_the_views_group(string tool)
    {
        Assert.Equal("views", BridgeToolGroups.GroupOf(tool));
    }
}
