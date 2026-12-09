using Newtonsoft.Json.Linq;
using RevitMCP.Addin.CrossDocument;
using RevitMCP.Addin.Plans;
using RevitMCP.Bridge;
using Xunit;

namespace RevitMCP.Tests;

/// <summary>revit_copy_from_document: copying drafting views, legends, schedules, types and elements between open documents.</summary>
public class CrossDocumentCopyTests
{
    private static Dictionary<string, object?> Args(string json) =>
        JObject.Parse(json).Properties().ToDictionary(p => p.Name, p => (object?)p.Value);

    private static CrossDocumentTypeEntry Type(long id, string name, string family = "Text", string category = "Text Notes",
        string className = "TextNoteType", bool symbol = false) => new(id, className, category, family, name, symbol);

    private static CrossDocumentViewEntry View(long id, string name, string viewType = "DraftingView", bool template = false) =>
        new(id, name, viewType, template);

    // ── Arguments ────────────────────────────────────────────────────────────

    [Fact]
    public void Parse_reads_every_argument_with_the_defaults()
    {
        var request = CrossDocumentCopyPlanning.Parse(Args("""
            { "sourceDocument": " EULE mall ", "views": ["Detail A", 1234], "types": "Arial 2.5", "elementIds": [5, 5, 6], "targetView": "Drafting 1" }
            """), out var error);

        Assert.Null(error);
        Assert.NotNull(request);
        Assert.Equal("EULE mall", request!.SourceDocument);
        Assert.Equal(new[] { "Detail A", "1234" }, request.Views);
        Assert.Equal(new[] { "Arial 2.5" }, request.Types);
        Assert.Equal(new long[] { 5, 6 }, request.ElementIds);
        Assert.Equal("Drafting 1", request.TargetView);
        Assert.Equal(CrossDocumentModes.Rename, request.IfViewExists);
        Assert.Equal(CrossDocumentModes.UseTarget, request.IfTypeExists);
        Assert.False(request.Atomic);
    }

    [Theory]
    [InlineData("""{ "views": ["A"] }""", "sourceDocument is required")]
    [InlineData("""{ "sourceDocument": "T" }""", "Nothing to copy")]
    [InlineData("""{ "sourceDocument": "T", "views": ["A"], "ifViewExists": "overwrite" }""", "ifViewExists must be rename, skip or fail")]
    [InlineData("""{ "sourceDocument": "T", "types": ["A"], "ifTypeExists": "replace" }""", "ifTypeExists must be useTarget, rename or fail")]
    [InlineData("""{ "sourceDocument": "T", "elementIds": ["abc"] }""", "elementIds must be element ids")]
    public void Parse_refuses_bad_requests_with_a_reason(string json, string expected)
    {
        Assert.Null(CrossDocumentCopyPlanning.Parse(Args(json), out var error));
        Assert.Contains(expected, error);
    }

    [Fact]
    public void Parse_accepts_modes_in_any_case_and_normalises_them()
    {
        var request = CrossDocumentCopyPlanning.Parse(Args("""{ "sourceDocument": "T", "types": ["A"], "ifTypeExists": "USETARGET", "ifViewExists": "Skip", "atomic": true }"""), out _);
        Assert.Equal(CrossDocumentModes.UseTarget, request!.IfTypeExists);
        Assert.Equal(CrossDocumentModes.Skip, request.IfViewExists);
        Assert.True(request.Atomic);
    }

    [Fact]
    public void Parse_caps_the_request_size()
    {
        var ids = string.Join(",", Enumerable.Range(1, CrossDocumentCopyPlanning.MaxItems + 1));
        Assert.Null(CrossDocumentCopyPlanning.Parse(Args($$"""{ "sourceDocument": "T", "elementIds": [{{ids}}] }"""), out var error));
        Assert.Contains("limit", error);
    }

    // ── Views ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("DraftingView", true)]
    [InlineData("Legend", true)]
    [InlineData("Schedule", true)]
    [InlineData("FloorPlan", false)]
    [InlineData("ThreeD", false)]
    [InlineData("Section", false)]
    public void Only_drafting_views_legends_and_schedules_copy_whole(string viewType, bool copyable)
    {
        Assert.Equal(copyable, CrossDocumentCopyPlanning.WhyViewNotCopyable(View(1, "V", viewType)) == null);
    }

    [Fact]
    public void Templates_and_revision_schedules_are_not_copied_as_views()
    {
        Assert.Contains("revit_copy_view_filters", CrossDocumentCopyPlanning.WhyViewNotCopyable(View(1, "T", "FloorPlan", template: true)));
        Assert.Contains("title block", CrossDocumentCopyPlanning.WhyViewNotCopyable(View(2, "Revisions", "Schedule"), isRevisionSchedule: true));
        Assert.Contains("elementIds and targetView", CrossDocumentCopyPlanning.WhyViewNotCopyable(View(3, "Level 1", "FloorPlan")));
    }

    [Fact]
    public void FindView_matches_id_then_name_and_prefers_the_copyable_one()
    {
        var views = new[] { View(10, "Detail A"), View(11, "Key", "Legend"), View(12, "Key", "FloorPlan"), View(13, "Two"), View(14, "two", "Legend") };

        Assert.Equal(10, CrossDocumentCopyPlanning.FindView("10", views, "S").Found!.Id);
        Assert.Equal(10, CrossDocumentCopyPlanning.FindView("detail a", views, "S").Found!.Id);
        Assert.Equal(11, CrossDocumentCopyPlanning.FindView("Key", views, "S").Found!.Id);

        var ambiguous = CrossDocumentCopyPlanning.FindView("Two", views, "S");
        Assert.Null(ambiguous.Found);
        Assert.Equal(CrossDocumentCodes.ViewAmbiguous, ambiguous.Code);
        Assert.Contains("pass the id", ambiguous.Reason);

        var missing = CrossDocumentCopyPlanning.FindView("Nope", views, "S");
        Assert.Equal(CrossDocumentCodes.ViewNotFound, missing.Code);
        Assert.Contains("document='S'", missing.Reason);
    }

    [Fact]
    public void A_view_clashes_only_with_a_view_of_the_same_type_and_name()
    {
        var target = new[] { View(1, "detail a", "Legend"), View(2, "DETAIL A"), View(3, "Detail A", "DraftingView", template: true) };
        Assert.Equal(2, CrossDocumentCopyPlanning.ViewNameClash(View(9, "Detail A"), target)!.Id);
        Assert.Null(CrossDocumentCopyPlanning.ViewNameClash(View(9, "Detail A", "Schedule"), target));
    }

    [Theory]
    [InlineData(false, "fail", CrossDocumentActions.Copy)]
    [InlineData(true, "rename", CrossDocumentActions.CopyRenamed)]
    [InlineData(true, "skip", CrossDocumentActions.Skip)]
    [InlineData(true, "fail", CrossDocumentActions.Fail)]
    public void ViewAction_follows_ifViewExists(bool exists, string mode, string expected)
    {
        Assert.Equal(expected, CrossDocumentCopyPlanning.ViewAction(exists, mode));
    }

    [Fact]
    public void FindTargetView_never_picks_a_template()
    {
        var views = new[] { View(1, "Drafting 1", "DraftingView", template: true), View(2, "Drafting 1") };
        Assert.Equal(2, CrossDocumentCopyPlanning.FindTargetView("Drafting 1", views, "T").Found!.Id);
        Assert.Equal(CrossDocumentCodes.TargetViewNotFound, CrossDocumentCopyPlanning.FindTargetView("1", views, "T").Code);
    }

    [Theory]
    [InlineData("DraftingView", "DraftingView", true)]
    [InlineData("FloorPlan", "CeilingPlan", true)]
    [InlineData("Section", "Elevation", true)]
    [InlineData("DraftingView", "FloorPlan", false)]
    [InlineData("Legend", "DraftingView", false)]
    public void View_elements_copy_between_views_of_a_kind(string source, string target, bool compatible)
    {
        Assert.Equal(compatible, CrossDocumentCopyPlanning.ViewsCompatible(source, target));
    }

    // ── Types ────────────────────────────────────────────────────────────────

    [Fact]
    public void FindType_takes_an_id_a_family_and_type_or_a_unique_name()
    {
        var types = new[]
        {
            Type(1, "2.5mm Arial"), Type(2, "Standard", "Basic Wall", "Walls", "WallType"),
            Type(3, "Standard", "Pistik", "Electrical Fixtures", "FamilySymbol", symbol: true), Type(4, "A: B")
        };

        Assert.Equal(1, CrossDocumentCopyPlanning.FindType("1", types, "S").Found!.Id);
        Assert.Equal(1, CrossDocumentCopyPlanning.FindType("2.5MM ARIAL", types, "S").Found!.Id);
        Assert.Equal(3, CrossDocumentCopyPlanning.FindType("Pistik: Standard", types, "S").Found!.Id);
        Assert.Equal(4, CrossDocumentCopyPlanning.FindType("A: B", types, "S").Found!.Id);

        var ambiguous = CrossDocumentCopyPlanning.FindType("Standard", types, "S");
        Assert.Equal(CrossDocumentCodes.TypeAmbiguous, ambiguous.Code);
        Assert.Contains("Basic Wall: Standard (Walls, id 2)", ambiguous.Reason);
        Assert.Contains("Pistik: Standard", ambiguous.Reason);

        Assert.Equal(CrossDocumentCodes.TypeNotFound, CrossDocumentCopyPlanning.FindType("Nope", types, "S").Code);
    }

    [Fact]
    public void A_system_type_clashes_by_kind_and_name_and_a_family_type_also_by_family()
    {
        var target = new[]
        {
            Type(10, "2.5MM ARIAL"),
            Type(11, "Standard", "Pistik", "Electrical Fixtures", "FamilySymbol", symbol: true),
            Type(12, "Generic 200", "Basic Wall", "Walls", "WallType")
        };

        Assert.Equal(10, CrossDocumentCopyPlanning.TypeNameClash(Type(1, "2.5mm Arial"), target)!.Id);
        // Another class with the same name is not a clash.
        Assert.Null(CrossDocumentCopyPlanning.TypeNameClash(Type(2, "2.5mm Arial", "Linear Dimension Style", "Dimensions", "DimensionType"), target));
        // A family type clashes only within the same family.
        Assert.Equal(11, CrossDocumentCopyPlanning.TypeNameClash(Type(3, "Standard", "Pistik", "Electrical Fixtures", "FamilySymbol", true), target)!.Id);
        Assert.Null(CrossDocumentCopyPlanning.TypeNameClash(Type(4, "Standard", "Lüliti", "Electrical Fixtures", "FamilySymbol", true), target));
        // Wall type names are unique across wall families, so the family is not compared for system types.
        Assert.Equal(12, CrossDocumentCopyPlanning.TypeNameClash(Type(5, "Generic 200", "Stacked Wall", "Walls", "WallType"), target)!.Id);
    }

    [Fact]
    public void TypeAction_follows_ifTypeExists_and_refuses_renaming_a_family_type()
    {
        var text = Type(1, "2.5mm Arial");
        var symbol = Type(2, "Standard", "Pistik", "Electrical Fixtures", "FamilySymbol", symbol: true);

        Assert.Equal(CrossDocumentActions.Copy, CrossDocumentCopyPlanning.TypeAction(text, false, CrossDocumentModes.Fail, "T").Action);

        var useTarget = CrossDocumentCopyPlanning.TypeAction(text, true, CrossDocumentModes.UseTarget, "T");
        Assert.Equal(CrossDocumentActions.UseTarget, useTarget.Action);
        Assert.Equal(CrossDocumentCodes.TypeNameExists, useTarget.Code);
        Assert.Contains("ifTypeExists=rename", useTarget.Reason);

        Assert.Equal(CrossDocumentActions.CopyRenamed, CrossDocumentCopyPlanning.TypeAction(text, true, CrossDocumentModes.Rename, "T").Action);

        var renameSymbol = CrossDocumentCopyPlanning.TypeAction(symbol, true, CrossDocumentModes.Rename, "T");
        Assert.Equal(CrossDocumentActions.Fail, renameSymbol.Action);
        Assert.Equal(CrossDocumentCodes.TypeRenameNotSupported, renameSymbol.Code);

        var fail = CrossDocumentCopyPlanning.TypeAction(text, true, CrossDocumentModes.Fail, "T");
        Assert.Equal(CrossDocumentActions.Fail, fail.Action);
        Assert.Equal(CrossDocumentCodes.TypeNameExists, fail.Code);
    }

    [Fact]
    public void NamesOfKind_lists_the_names_a_renamed_copy_must_avoid()
    {
        var target = new[] { Type(1, "2.5mm Arial"), Type(2, "2.5mm Arial 2"), Type(3, "2.5mm Arial 3", "Linear", "Dimensions", "DimensionType") };
        var names = CrossDocumentCopyPlanning.NamesOfKind(Type(9, "2.5mm Arial"), target).ToList();
        Assert.Equal(new[] { "2.5mm Arial", "2.5mm Arial 2" }, names);
        Assert.Equal("2.5mm Arial 3", CrossDocumentCopyPlanning.UniqueName("2.5mm Arial", names));
    }

    // ── Names ────────────────────────────────────────────────────────────────

    [Fact]
    public void UniqueName_numbers_like_revit_and_ignores_case()
    {
        Assert.Equal("Detail", CrossDocumentCopyPlanning.UniqueName("Detail", new[] { "Other" }));
        Assert.Equal("Detail 2", CrossDocumentCopyPlanning.UniqueName("Detail", new[] { "DETAIL" }));
        Assert.Equal("Detail 4", CrossDocumentCopyPlanning.UniqueName("Detail", new[] { "Detail", "detail 2", "Detail 3" }));
        Assert.Equal("Detail (mcp-parked)", CrossDocumentCopyPlanning.ParkingName("Detail", new[] { "Detail" }));
        Assert.Equal("Detail (mcp-parked) 2", CrossDocumentCopyPlanning.ParkingName("Detail", new[] { "Detail (mcp-parked)" }));
    }

    [Fact]
    public void The_approval_names_both_documents_counts_and_name_rules()
    {
        var request = CrossDocumentCopyPlanning.Parse(Args("""
            { "sourceDocument": "EULE mall", "views": ["A", "B"], "types": ["T"], "elementIds": [1], "targetView": "Drafting 1", "ifTypeExists": "rename" }
            """), out _)!;
        var summary = CrossDocumentCopyPlanning.Summary(request, "Projekt");
        Assert.Contains("2 view(s), 1 type(s), 1 element(s) (view elements into 'Drafting 1')", summary);
        Assert.Contains("from 'EULE mall' into 'Projekt'", summary);
        Assert.Contains("Same-name views: rename; same-name types: rename", summary);
        Assert.Contains("one undo", summary);
    }

    // ── Tool surface ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("revit_preview_copy_from_document", "ReadOnly")]
    [InlineData("revit_copy_from_document", "RequiresApproval")]
    public void The_tools_match_on_both_sides(string tool, string permission)
    {
        Assert.Equal("documents", BridgeToolGroups.GroupOf(tool));
        Assert.Equal(permission, ToolSourceScan.Addin.Value[tool].Permission);
        var bridge = Assert.Single(ToolSourceScan.Bridge.Value, b => b.Name == tool);
        Assert.Equal(permission == "ReadOnly", bridge.ReadOnly);
        Assert.Contains(tool, bridge.Targets);
        Assert.Contains("\"document\"", bridge.Source);
    }

    [Fact]
    public void Plans_count_copying_from_a_document_as_creating()
    {
        Assert.Equal(PlanToolKind.Creates, PlanToolClassification.Classify("revit_copy_from_document"));
    }
}
