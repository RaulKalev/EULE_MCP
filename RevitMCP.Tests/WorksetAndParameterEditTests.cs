using RevitMCP.Addin.Parameters;
using RevitMCP.Addin.Plans;
using RevitMCP.Addin.Worksets;
using RevitMCP.Bridge;
using Xunit;

namespace RevitMCP.Tests;

/// <summary>Create, rename and per-view visibility of worksets, and deleting project parameters.</summary>
public class WorksetAndParameterEditTests
{
    private static readonly List<WorksetInfo> Worksets = new()
    {
        new WorksetInfo { Id = 1, Name = "Workset1" },
        new WorksetInfo { Id = 101, Name = "EL - Lighting" },
        new WorksetInfo { Id = 102, Name = "EL - Power", Owner = "anna" },
        new WorksetInfo { Id = 103, Name = "Shared Levels and Grids", Owner = "raul" }
    };

    // ── Create ───────────────────────────────────────────────────────────────

    [Fact]
    public void Create_plans_new_names_and_skips_existing_ones_case_insensitively()
    {
        var plan = WorksetEditPlanner.PlanCreate(new[] { " EN - Fire Alarm ", "el - lighting" }, Worksets);
        Assert.Equal(WorksetEditPlanner.Create, plan[0].Action);
        Assert.Equal("EN - Fire Alarm", plan[0].Name);
        Assert.Equal(WorksetEditPlanner.Exists, plan[1].Action);
        Assert.Equal(101, plan[1].ExistingId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("A:B")]
    [InlineData("Lights {old}")]
    [InlineData("A|B")]
    public void Create_refuses_names_Revit_refuses(string name)
        => Assert.Equal(WorksetEditPlanner.Invalid, WorksetEditPlanner.PlanCreate(new[] { name }, Worksets).Single().Action);

    [Fact]
    public void Create_marks_a_name_given_twice_as_duplicate()
    {
        var plan = WorksetEditPlanner.PlanCreate(new[] { "New", "NEW" }, Worksets);
        Assert.Equal(new[] { WorksetEditPlanner.Create, WorksetEditPlanner.Duplicate }, plan.Select(p => p.Action));
    }

    [Fact]
    public void Create_uses_the_name_check_it_is_given()
        => Assert.Equal(WorksetEditPlanner.Invalid, WorksetEditPlanner.PlanCreate(new[] { "Fine" }, Worksets, _ => false).Single().Action);

    // ── Rename ───────────────────────────────────────────────────────────────

    [Fact]
    public void Rename_finds_the_workset_by_name_or_id()
    {
        var plan = WorksetEditPlanner.PlanRename(new[] { ("EL - Lighting", "EL - Light"), ("1", "General") }, Worksets, "raul");
        Assert.All(plan, p => Assert.Equal(WorksetEditPlanner.Rename, p.Action));
        Assert.Equal(101, plan[0].Id);
        Assert.Equal("Workset1", plan[1].OldName);
    }

    [Fact]
    public void Rename_to_a_name_another_workset_has_is_refused()
    {
        var item = WorksetEditPlanner.PlanRename(new[] { ("Workset1", "el - lighting") }, Worksets, "raul").Single();
        Assert.Equal(WorksetEditPlanner.NameTaken, item.Action);
        Assert.True(item.Refused);
    }

    [Fact]
    public void Rename_changing_only_the_case_is_allowed()
        => Assert.Equal(WorksetEditPlanner.Rename, WorksetEditPlanner.PlanRename(new[] { ("Workset1", "WORKSET1") }, Worksets, "raul").Single().Action);

    [Fact]
    public void Rename_to_the_same_name_is_unchanged_and_not_refused()
    {
        var item = WorksetEditPlanner.PlanRename(new[] { ("Workset1", "Workset1") }, Worksets, "raul").Single();
        Assert.Equal(WorksetEditPlanner.Unchanged, item.Action);
        Assert.False(item.Refused);
    }

    [Fact]
    public void Rename_of_a_workset_someone_else_owns_is_refused_but_your_own_is_fine()
    {
        var plan = WorksetEditPlanner.PlanRename(new[] { ("EL - Power", "EL - Power 2"), ("Shared Levels and Grids", "Levels") }, Worksets, "RAUL");
        Assert.Equal(WorksetEditPlanner.OwnedByOther, plan[0].Action);
        Assert.Contains("anna", plan[0].Reason);
        Assert.Equal(WorksetEditPlanner.Rename, plan[1].Action);
    }

    [Fact]
    public void Rename_reports_unknown_worksets_invalid_names_and_duplicates()
    {
        var plan = WorksetEditPlanner.PlanRename(new[]
        {
            ("Nope", "X"), ("Workset1", "Bad;Name"), ("EL - Lighting", "Same"), ("101", "Other"), ("Workset1", "Same")
        }, Worksets, "raul");
        Assert.Equal(new[]
        {
            WorksetEditPlanner.NotFound, WorksetEditPlanner.Invalid, WorksetEditPlanner.Rename, WorksetEditPlanner.Duplicate, WorksetEditPlanner.Duplicate
        }, plan.Select(p => p.Action));
        Assert.All(plan.Where(p => p.Action != WorksetEditPlanner.Rename), p => Assert.True(p.Refused));
    }

    // ── Visibility ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("visible", "Visible")]
    [InlineData("Show", "Visible")]
    [InlineData("hidden", "Hidden")]
    [InlineData("hide", "Hidden")]
    [InlineData("useGlobalSetting", "UseGlobalSetting")]
    [InlineData("use_global", "UseGlobalSetting")]
    [InlineData("default", "UseGlobalSetting")]
    [InlineData("halftone", null)]
    [InlineData("", null)]
    public void Visibility_words_map_to_Revit_values(string word, string? expected)
        => Assert.Equal(expected, WorksetEditPlanner.ParseVisibility(word));

    // ── Delete parameters ────────────────────────────────────────────────────

    private const string GuidA = "6f1a2b3c-0000-4000-8000-000000000001";
    private const string GuidB = "6f1a2b3c-0000-4000-8000-000000000002";

    private static readonly List<DeletableParameter> Bound = new()
    {
        new DeletableParameter { Name = "EULE_Code", Guid = GuidA, ParameterElementId = 5001, IsShared = true },
        new DeletableParameter { Name = "Room Note", ParameterElementId = 5002 },
        new DeletableParameter { Name = "Twin", Guid = GuidB, ParameterElementId = 5003, IsShared = true },
        new DeletableParameter { Name = "twin", ParameterElementId = 5004 }
    };

    [Fact]
    public void Delete_matches_by_name_guid_or_parameter_element_id()
    {
        var plan = ParameterDeletePlanner.Plan(new[] { "room note", GuidB.ToUpperInvariant(), "5004" }, Bound);
        Assert.All(plan, p => Assert.Equal(ParameterDeletePlanner.Delete, p.Action));
        Assert.Equal(new long?[] { 5002, 5003, 5004 }, plan.Select(p => p.Target!.ParameterElementId));
        Assert.True(ParameterDeletePlanner.Ready(plan));
    }

    [Fact]
    public void Delete_of_a_name_two_parameters_share_is_ambiguous_and_refuses_the_call()
    {
        var plan = ParameterDeletePlanner.Plan(new[] { "EULE_Code", "Twin" }, Bound);
        Assert.Equal(ParameterDeletePlanner.Ambiguous, plan[1].Action);
        Assert.Equal(2, plan[1].Matches.Count);
        Assert.False(ParameterDeletePlanner.Ready(plan));
    }

    [Fact]
    public void Delete_of_an_unknown_or_built_in_parameter_refuses_the_call()
    {
        var plan = ParameterDeletePlanner.Plan(new[] { "EULE_Code", "Mark" }, Bound);
        Assert.Equal(ParameterDeletePlanner.NotFound, plan[1].Action);
        Assert.False(ParameterDeletePlanner.Ready(plan));
    }

    [Fact]
    public void Delete_of_the_same_parameter_twice_plans_it_once()
    {
        var plan = ParameterDeletePlanner.Plan(new[] { "EULE_Code", GuidA, "5001" }, Bound);
        Assert.Equal(new[] { ParameterDeletePlanner.Delete, ParameterDeletePlanner.Duplicate, ParameterDeletePlanner.Duplicate }, plan.Select(p => p.Action));
        Assert.True(ParameterDeletePlanner.Ready(plan));
    }

    [Fact]
    public void Delete_with_nothing_to_delete_is_not_ready()
    {
        Assert.False(ParameterDeletePlanner.Ready(ParameterDeletePlanner.Plan(Array.Empty<string>(), Bound)));
        Assert.False(ParameterDeletePlanner.Ready(ParameterDeletePlanner.Plan(new[] { "" }, Bound)));
    }

    // ── Tool surface ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("revit_preview_create_worksets", "ReadOnly", "documents")]
    [InlineData("revit_create_worksets", "RequiresApproval", "documents")]
    [InlineData("revit_preview_rename_worksets", "ReadOnly", "documents")]
    [InlineData("revit_rename_worksets", "RequiresApproval", "documents")]
    [InlineData("revit_preview_set_workset_visibility", "ReadOnly", "documents")]
    [InlineData("revit_set_workset_visibility", "RequiresApproval", "documents")]
    [InlineData("revit_preview_delete_parameters", "ReadOnly", "edit")]
    [InlineData("revit_delete_parameters", "DestructiveRequiresManualApproval", "edit")]
    public void The_tools_match_on_both_sides(string tool, string permission, string group)
    {
        Assert.Equal(group, BridgeToolGroups.GroupOf(tool));
        Assert.Equal(permission, ToolSourceScan.Addin.Value[tool].Permission);
        var bridge = Assert.Single(ToolSourceScan.Bridge.Value, b => b.Name == tool);
        Assert.Equal(permission == "ReadOnly", bridge.ReadOnly);
        Assert.Contains(tool, bridge.Targets);
        Assert.Contains("\"document\"", bridge.Source);
    }

    [Theory]
    [InlineData("revit_create_worksets")]
    [InlineData("revit_rename_worksets")]
    [InlineData("revit_set_workset_visibility")]
    [InlineData("revit_delete_parameters")]
    public void Write_tools_build_their_own_approval_summary(string tool)
        => Assert.Contains("IApprovalSummaryTool", ToolSourceScan.Addin.Value[tool].Source);

    [Fact]
    public void Deleting_parameters_is_classified_like_the_other_deletes()
    {
        Assert.Contains("[McpServerTool(Name = \"revit_delete_parameters\", Destructive = true)",
            ToolSourceScan.Bridge.Value.Single(b => b.Name == "revit_delete_parameters").Source);
        Assert.Contains("IApprovalRevalidatesTargets", ToolSourceScan.Addin.Value["revit_delete_parameters"].Source);
        Assert.Equal(PlanToolKind.Modifies, PlanToolClassification.Classify("revit_delete_parameters"));
    }

    [Fact]
    public void A_shared_parameter_only_loses_its_binding()
    {
        // Deleting a SharedParameterElement purges it from the whole project, families included (PR 182 review).
        var source = File.ReadAllText(ToolSourceScan.AddinClasses.Value.First(c => c.Class == "DeleteParametersExecutor").File);
        Assert.Contains("if (!row.IsShared && row.ParameterElementId is long elementId)", source);
        Assert.Contains("doc.ParameterBindings.Remove(row.Definition)", source);
        Assert.Contains("removeBinding", source);
    }

    [Theory]
    [InlineData("revit_create_worksets", PlanToolKind.Creates)]
    [InlineData("revit_rename_worksets", PlanToolKind.Modifies)]
    [InlineData("revit_set_workset_visibility", PlanToolKind.Modifies)]
    public void Plans_classify_the_workset_tools(string tool, PlanToolKind kind)
        => Assert.Equal(kind, PlanToolClassification.Classify(tool));
}
