using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Plans;
using RevitMCP.Addin.Revisions;
using RevitMCP.Bridge;
using RevitMCP.Village;
using Xunit;

namespace RevitMCP.Tests;

/// <summary>Revision tools (docs/revisions.md): references, sheet revision lists, edits and the issue lock, cloud outlines.</summary>
public class RevisionToolsTests
{
    private static readonly List<RevisionInfo> Revisions = new()
    {
        new() { Id = 1001, SequenceNumber = 1, RevisionNumber = "A", Description = "Issued for permit", Issued = true },
        new() { Id = 1002, SequenceNumber = 2, RevisionNumber = "B", Description = "For coordination" },
        new() { Id = 1003, SequenceNumber = 3, RevisionNumber = "C", Description = "Client comments", NumberingSequenceId = 77 },
        new() { Id = 1004, SequenceNumber = 4, RevisionNumber = "1", Description = "Tender", NumberingSequenceId = 78 }
    };

    private static Dictionary<long, RevisionInfo> ById => Revisions.ToDictionary(r => r.Id);

    // ── References ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("1002", 1002)]                                       // element id
    [InlineData("3", 1003)]                                          // sequence number
    [InlineData("\"3\"", 1003)]                                      // numeric string: sequence number
    [InlineData("\"b\"", 1002)]                                      // revision number, any case
    [InlineData("\"client comments\"", 1003)]                        // description
    [InlineData("{\"revisionNumber\":\"1\"}", 1004)]                 // a numeric revision number, by name
    [InlineData("{\"sequenceNumber\":1}", 1001)]
    [InlineData("{\"id\":1004}", 1004)]
    [InlineData("{\"description\":\"Tender\"}", 1004)]
    public void Finds_a_revision(string json, long expected)
    {
        var (revision, problem) = RevisionMatcher.Resolve(JToken.Parse(json), Revisions);
        Assert.Null(problem);
        Assert.Equal(expected, revision!.Id);
    }

    [Theory]
    [InlineData("99", "No revision has id or sequence number 99")]
    [InlineData("\"Z\"", "No revision has revision number or description 'Z'")]
    [InlineData("{\"foo\":1}", "names none of")]
    [InlineData("\"\"", "empty")]
    public void Explains_a_reference_it_cannot_find(string json, string expected)
    {
        var (revision, problem) = RevisionMatcher.Resolve(JToken.Parse(json), Revisions);
        Assert.Null(revision);
        Assert.Contains(expected, problem);
    }

    [Fact]
    public void A_revision_number_used_twice_must_be_named_by_id()
    {
        var revisions = new List<RevisionInfo>
        {
            new() { Id = 1, SequenceNumber = 1, RevisionNumber = "A" },
            new() { Id = 2, SequenceNumber = 2, RevisionNumber = "A" }
        };
        var (revision, problem) = RevisionMatcher.Resolve(new JValue("A"), revisions);
        Assert.Null(revision);
        Assert.Contains("2 revisions have revision number 'A'", problem);
        Assert.Contains("name one by id", problem);
    }

    [Fact]
    public void The_default_cloud_revision_is_the_last_one_not_issued()
    {
        Assert.Equal(1004, RevisionMatcher.LatestOpen(Revisions)!.Id);
        Assert.Null(RevisionMatcher.LatestOpen(Revisions.Where(r => r.Issued)));
    }

    // ── Revisions on Sheet ─────────────────────────────────────────────────

    private static SheetRevisionState Sheet(long[] additional, long[]? clouds = null) => new()
    {
        SheetId = 5, SheetNumber = "E-01", Additional = additional.ToList(), FromClouds = (clouds ?? []).ToList()
    };

    [Fact]
    public void Add_keeps_what_the_sheet_has_and_orders_by_sequence()
    {
        var change = SheetRevisionPlanner.Plan(Sheet([1003]), SheetRevisionMode.Add, [ById[1002]], ById);
        Assert.Equal(new long[] { 1002, 1003 }, change.After);
        Assert.Equal(new long[] { 1002 }, change.Added);
        Assert.Empty(change.Removed);
        Assert.True(change.Changed);
        Assert.Empty(change.Problems);
    }

    [Fact]
    public void Adding_what_is_there_changes_nothing()
    {
        var change = SheetRevisionPlanner.Plan(Sheet([1002]), SheetRevisionMode.Add, [ById[1002]], ById);
        Assert.False(change.Changed);
    }

    [Fact]
    public void Remove_and_set()
    {
        var removed = SheetRevisionPlanner.Plan(Sheet([1002, 1003]), SheetRevisionMode.Remove, [ById[1002]], ById);
        Assert.Equal(new long[] { 1003 }, removed.After);
        Assert.Equal(new long[] { 1002 }, removed.Removed);

        var set = SheetRevisionPlanner.Plan(Sheet([1002, 1003]), SheetRevisionMode.Set, [ById[1004], ById[1003]], ById);
        Assert.Equal(new long[] { 1003, 1004 }, set.After);
        Assert.Equal(new long[] { 1004 }, set.Added);
        Assert.Equal(new long[] { 1002 }, set.Removed);
    }

    [Fact]
    public void An_issued_revision_is_neither_added_nor_taken_off()
    {
        var add = SheetRevisionPlanner.Plan(Sheet([]), SheetRevisionMode.Add, [ById[1001]], ById);
        Assert.Contains(add.Problems, p => p.Contains("is issued") && p.Contains("added to"));

        var set = SheetRevisionPlanner.Plan(Sheet([1001]), SheetRevisionMode.Set, [ById[1002]], ById);
        Assert.Contains(set.Problems, p => p.Contains("is issued") && p.Contains("taken off"));

        // An issued revision that stays where it is is no problem.
        var keep = SheetRevisionPlanner.Plan(Sheet([1001]), SheetRevisionMode.Add, [ById[1002]], ById);
        Assert.Empty(keep.Problems);
    }

    [Fact]
    public void A_revision_a_cloud_shows_stays_on_the_sheet()
    {
        var change = SheetRevisionPlanner.Plan(Sheet([1002], clouds: [1002]), SheetRevisionMode.Remove, [ById[1002]], ById);
        Assert.Empty(change.Problems);
        Assert.Contains(change.Notes, n => n.Contains("stays on the sheet"));

        var notAdded = SheetRevisionPlanner.Plan(Sheet([], clouds: [1003]), SheetRevisionMode.Remove, [ById[1003]], ById);
        Assert.False(notAdded.Changed);
        Assert.Contains(notAdded.Notes, n => n.Contains("delete or move the cloud"));
    }

    [Theory]
    [InlineData(null, "add")]
    [InlineData("", "add")]
    [InlineData("Replace", "set")]
    [InlineData("delete", "remove")]
    [InlineData("toggle", null)]
    public void Modes(string? given, string? expected) => Assert.Equal(expected, SheetRevisionMode.Normalize(given));

    // ── Edit and issue ─────────────────────────────────────────────────────

    private static List<RevisionEditPlan> PlanEdits(string json)
    {
        var (edits, problems) = RevisionEdit.Parse(JArray.Parse(json));
        Assert.Empty(problems);
        return RevisionEditPlanner.Plan(edits, Revisions, new long[] { 77, 78 });
    }

    [Fact]
    public void Edits_only_the_fields_given()
    {
        var plan = Assert.Single(PlanEdits("[{\"revision\":\"B\",\"description\":\"For coordination\",\"revisionDate\":\"2026-12-09\",\"visibility\":\"tag\"}]"));
        Assert.Empty(plan.Problems);
        Assert.Equal(new[] { "revisionDate", "visibility" }, plan.Changes.Select(c => c.Field));
        Assert.Equal("TagVisible", plan.To("visibility"));
        Assert.Null(plan.IssuedAfter);
        Assert.False(plan.UnlockFirst);
    }

    [Fact]
    public void Marking_issued_is_its_own_change()
    {
        var plan = Assert.Single(PlanEdits("[{\"revision\":2,\"issued\":true}]"));
        Assert.Empty(plan.Changes);
        Assert.True(plan.IssuedAfter);
        Assert.True(plan.Changed);
        Assert.False(plan.UnlockFirst);
    }

    [Fact]
    public void An_issued_revision_is_not_edited_without_issued()
    {
        var plan = Assert.Single(PlanEdits("[{\"revision\":\"A\",\"description\":\"Permit set\"}]"));
        Assert.Contains(plan.Problems, p => p.Contains("is issued") && p.Contains("issued=true"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_issued_revision_is_unlocked_edited_and_left_as_asked(bool issuedAfter)
    {
        var plan = Assert.Single(PlanEdits($"[{{\"revision\":\"A\",\"description\":\"Permit set\",\"issued\":{(issuedAfter ? "true" : "false")}}}]"));
        Assert.Empty(plan.Problems);
        Assert.True(plan.UnlockFirst);
        Assert.Equal(issuedAfter, plan.IssuedAfter);
    }

    [Fact]
    public void Reopening_an_issued_revision()
    {
        var plan = Assert.Single(PlanEdits("[{\"revision\":1,\"issued\":false}]"));
        Assert.Empty(plan.Problems);
        Assert.False(plan.IssuedAfter);
        Assert.True(plan.Changed);
    }

    [Fact]
    public void Same_values_change_nothing()
    {
        var plan = Assert.Single(PlanEdits("[{\"revision\":2,\"description\":\"For coordination\",\"issued\":false,\"numberingSequenceId\":0}]"));
        Assert.False(plan.Changed);
    }

    [Fact]
    public void Edit_problems()
    {
        var plans = PlanEdits("[{\"revision\":\"B\",\"visibility\":\"sometimes\"},{\"revision\":\"B\",\"issuedBy\":\"MB\"},{\"revision\":\"C\",\"numberingSequenceId\":5}]");
        Assert.Contains(plans[0].Problems, p => p.Contains("visibility 'sometimes'"));
        Assert.Contains(plans[1].Problems, p => p.Contains("more than one entry"));
        Assert.Contains(plans[2].Problems, p => p.Contains("numbering sequence 5 does not exist"));

        var (_, parseProblems) = RevisionEdit.Parse(JArray.Parse("[{\"description\":\"x\"},{\"revision\":1,\"issued\":\"yes\"}]"));
        Assert.Contains(parseProblems, p => p.Contains("has no revision"));
        Assert.Contains(parseProblems, p => p.Contains("issued must be true or false"));
        Assert.Contains(RevisionEdit.Parse(new JArray()).Problems, p => p.Contains("revisions is empty"));
    }

    [Fact]
    public void A_numbering_sequence_change()
    {
        var plan = Assert.Single(PlanEdits("[{\"revision\":\"C\",\"numberingSequenceId\":78}]"));
        Assert.Equal("78", plan.To("numberingSequenceId"));
    }

    // ── Cloud outlines ─────────────────────────────────────────────────────

    [Fact]
    public void A_rectangle_becomes_a_clockwise_loop()
    {
        var (clouds, problems) = RevisionCloudPlanner.Parse(JArray.Parse("[{\"minX\":100,\"minY\":50,\"maxX\":0,\"maxY\":0,\"comments\":\"RFI 12\"}]"));
        Assert.Empty(problems);
        var cloud = Assert.Single(clouds);
        Assert.Equal(4, cloud.Points!.Count);
        Assert.True(RevisionCloudPlanner.SignedArea(cloud.Points) < 0);
        Assert.Equal(5000, -RevisionCloudPlanner.SignedArea(cloud.Points), 6);
        Assert.Equal("RFI 12", cloud.Comments);
    }

    [Fact]
    public void A_counter_clockwise_polygon_is_turned_round_and_closed_points_dropped()
    {
        var (clouds, problems) = RevisionCloudPlanner.Parse(JArray.Parse(
            "[{\"points\":[{\"x\":0,\"y\":0},{\"x\":100,\"y\":0},{\"x\":100,\"y\":100},[0,100],{\"x\":0,\"y\":0}]}]"));
        Assert.Empty(problems);
        var points = clouds[0].Points!;
        Assert.Equal(4, points.Count);
        Assert.True(RevisionCloudPlanner.SignedArea(points) < 0);
    }

    [Theory]
    [InlineData("[{\"points\":[{\"x\":0,\"y\":0},{\"x\":10,\"y\":0}]}]", "at least 3")]
    [InlineData("[{\"points\":[{\"x\":0,\"y\":0},{\"x\":10,\"y\":0},{\"x\":20,\"y\":0}]}]", "no area")]
    [InlineData("[{\"points\":[{\"x\":0,\"y\":0},{\"x\":100,\"y\":100},{\"x\":100,\"y\":0},{\"x\":0,\"y\":50}]}]", "crosses itself")]
    [InlineData("[{\"points\":[{\"x\":0,\"y\":0},{\"x\":0.5,\"y\":0},{\"x\":0.5,\"y\":100}]}]", "shorter than")]
    [InlineData("[{\"minX\":0,\"minY\":0,\"maxX\":10}]", "needs all of")]
    [InlineData("[{\"comments\":\"x\"}]", "has no outline")]
    [InlineData("[{\"minX\":0,\"minY\":0,\"maxX\":10,\"maxY\":10,\"aroundElementIds\":[5]}]", "more than one outline")]
    [InlineData("[{\"aroundElementIds\":[]}]", "is empty")]
    [InlineData("[{\"aroundElementIds\":[5],\"offsetMm\":-1}]", "must not be negative")]
    [InlineData("[]", "clouds is empty")]
    [InlineData("[5]", "not an object")]
    public void Outline_problems(string json, string expected)
    {
        var (_, problems) = RevisionCloudPlanner.Parse(JArray.Parse(json));
        Assert.Contains(problems, p => p.Contains(expected));
    }

    [Fact]
    public void A_cloud_around_elements_grows_by_the_paper_offset_times_the_scale()
    {
        var (clouds, problems) = RevisionCloudPlanner.Parse(JArray.Parse("[{\"aroundElementIds\":[11,12,11]}]"));
        Assert.Empty(problems);
        Assert.Equal(new long[] { 11, 12 }, clouds[0].AroundElementIds);
        Assert.Null(clouds[0].Points);
        Assert.Equal(RevisionCloudPlanner.DefaultOffsetMm, clouds[0].OffsetMm);

        var offset = RevisionCloudPlanner.ViewOffset(5, 100, isSheet: false);
        Assert.Equal(500, offset);
        Assert.Equal(5, RevisionCloudPlanner.ViewOffset(5, 100, isSheet: true));

        var outline = RevisionCloudPlanner.AroundBoxes(new[] { (0.0, 0.0, 1000.0, 500.0), (2000.0, 100.0, 3000.0, 800.0) }, offset)!;
        Assert.Equal(-500, outline.Min(p => p.X));
        Assert.Equal(-500, outline.Min(p => p.Y));
        Assert.Equal(3500, outline.Max(p => p.X));
        Assert.Equal(1300, outline.Max(p => p.Y));
        Assert.Null(RevisionCloudPlanner.Check(outline));
        Assert.Null(RevisionCloudPlanner.AroundBoxes(Array.Empty<(double, double, double, double)>(), 5));
    }

    // ── Tool surface ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("revit_create_revision", "RequiresApproval")]
    [InlineData("revit_list_revision_clouds", "ReadOnly")]
    [InlineData("revit_preview_create_revision_clouds", "ReadOnly")]
    [InlineData("revit_create_revision_clouds", "RequiresApproval")]
    [InlineData("revit_preview_set_sheet_revisions", "ReadOnly")]
    [InlineData("revit_set_sheet_revisions", "RequiresApproval")]
    [InlineData("revit_preview_edit_revisions", "ReadOnly")]
    [InlineData("revit_edit_revisions", "RequiresApproval")]
    public void The_tools_match_on_both_sides(string tool, string permission)
    {
        Assert.Equal("views", BridgeToolGroups.GroupOf(tool));
        Assert.Equal(permission, ToolSourceScan.Addin.Value[tool].Permission);
        var bridge = Assert.Single(ToolSourceScan.Bridge.Value, b => b.Name == tool);
        Assert.Equal(permission == "ReadOnly", bridge.ReadOnly);
        Assert.Contains(tool, bridge.Targets);

        var village = VillageToolClassifier.Default.Classify(tool);
        Assert.Equal(VillageAreas.Sheets, village.Area);
        Assert.NotEqual(VillageActivities.Unknown, village.Activity);
    }

    [Theory]
    [InlineData("revit_create_revision", PlanToolKind.Creates)]
    [InlineData("revit_create_revision_clouds", PlanToolKind.Creates)]
    [InlineData("revit_set_sheet_revisions", PlanToolKind.Modifies)]
    [InlineData("revit_edit_revisions", PlanToolKind.Modifies)]
    public void Plans_classify_the_write_tools(string tool, PlanToolKind kind) => Assert.Equal(kind, PlanToolClassification.Classify(tool));

    [Fact]
    public void Every_registered_revision_tool_is_registered_in_the_addin()
    {
        var app = File.ReadAllText(Path.Combine(ToolSourceScan.Root(), "RevitMCP.Addin", "App.cs"));
        foreach (var cls in new[] { "CreateRevisionTool", "ListRevisionCloudsTool", "PreviewCreateRevisionCloudsTool", "CreateRevisionCloudsTool",
                     "PreviewSetSheetRevisionsTool", "SetSheetRevisionsTool", "PreviewEditRevisionsTool", "EditRevisionsTool" })
            Assert.Contains($"new {cls}()", app);
    }
}
