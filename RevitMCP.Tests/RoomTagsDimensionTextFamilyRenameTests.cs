using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Annotation;
using RevitMCP.Addin.Families;
using RevitMCP.Addin.Tagging;
using Xunit;

namespace RevitMCP.Tests;

/// <summary>Pure parts of room/space/area tags, dimension text overrides and family rename.</summary>
public class RoomTagsDimensionTextFamilyRenameTests
{
    // ── Room, space and area tags ────────────────────────────────────────────

    [Fact]
    public void SpatialTagOptions_DefaultsAndParsing()
    {
        var options = SpatialTagPlanner.ParseOptions(null, null, 0, 0, false, null, true, out var error);
        Assert.Null(error);
        Assert.NotNull(options);
        Assert.Null(options!.Kind);
        Assert.Equal(SpatialTagPosition.Location, options.Position);
        Assert.Null(options.Orientation);
        Assert.True(options.SkipAlreadyTagged);
        Assert.False(options.HasOffset);

        options = SpatialTagPlanner.ParseOptions("Spaces", "centre", 5, -2, true, "Vertical", false, out error);
        Assert.Null(error);
        Assert.Equal(SpatialTagKind.Spaces, options!.Kind);
        Assert.Equal(SpatialTagPosition.Center, options.Position);
        Assert.Equal("vertical", options.Orientation);
        Assert.True(options.HasOffset);
        Assert.True(options.AddLeader);
        Assert.False(options.SkipAlreadyTagged);
    }

    [Theory]
    [InlineData("walls", null, null, "kind")]
    [InlineData(null, "corner", null, "position")]
    [InlineData(null, null, "diagonal", "orientation")]
    public void SpatialTagOptions_RejectUnknownValues(string? kind, string? position, string? orientation, string mentions)
    {
        var options = SpatialTagPlanner.ParseOptions(kind, position, 0, 0, false, orientation, true, out var error);
        Assert.Null(options);
        Assert.Contains(mentions, error);
    }

    [Fact]
    public void SpatialTagOptions_RejectHugeOffsets()
    {
        Assert.Null(SpatialTagPlanner.ParseOptions(null, null, 5000, 0, false, null, true, out var error));
        Assert.Contains("offsetXMm", error);
    }

    [Theory]
    [InlineData("room", SpatialTagKind.Rooms)]
    [InlineData("MEPSpaces", SpatialTagKind.Spaces)]
    [InlineData(" Areas ", SpatialTagKind.Areas)]
    public void SpatialTagKind_Parses(string text, SpatialTagKind expected) =>
        Assert.Equal(expected, SpatialTagPlanner.ParseKind(text));

    [Fact]
    public void ModelOffset_ScalesPaperMillimetresByTheViewScale()
    {
        var (x, y) = SpatialTagPlanner.ModelOffsetFeet(3, -1.5, 100);
        Assert.Equal(300 / 304.8, x, 9);
        Assert.Equal(-150 / 304.8, y, 9);
        // A missing scale counts as 1:1.
        Assert.Equal(3 / 304.8, SpatialTagPlanner.ModelOffsetFeet(3, 0, 0).X, 9);
    }

    [Fact]
    public void SameLevel_ToleratesLessThanTenMillimetres()
    {
        Assert.True(SpatialTagPlanner.SameLevel(10.0, 10.0 + 9.0 / 304.8));
        Assert.False(SpatialTagPlanner.SameLevel(10.0, 10.0 + 11.0 / 304.8));
    }

    [Fact]
    public void TaggedKey_MatchesTheGraphsLinkedIds()
    {
        Assert.Equal("123", SpatialTagPlanner.TaggedKey(0, 123));
        Assert.Equal("link:5:123", SpatialTagPlanner.TaggedKey(5, 123));
    }

    private static readonly List<(string Family, string Type)> TagTypes = new()
    {
        ("M_Room Tag", "Room Tag"),
        ("M_Room Tag", "Room Tag With Area"),
        ("EULE Room Tag", "Room Tag"),
        ("EULE Space Tag", "Standard")
    };

    [Theory]
    [InlineData("M_Room Tag: Room Tag With Area", 1)]
    [InlineData("eule room tag : room tag", 2)]
    [InlineData("Room Tag With Area", 1)]
    [InlineData("EULE Space Tag", 3)]
    public void MatchTagType_FindsFamilyTypeOrUniqueName(string name, int expected)
    {
        Assert.Equal(expected, SpatialTagPlanner.MatchTagType(TagTypes, name, out var error));
        Assert.Null(error);
    }

    [Fact]
    public void MatchTagType_RefusesAmbiguousAndUnknownNames()
    {
        Assert.Equal(-1, SpatialTagPlanner.MatchTagType(TagTypes, "Room Tag", out var error));
        Assert.Contains("more than one", error);
        Assert.Equal(-1, SpatialTagPlanner.MatchTagType(TagTypes, "Door Tag", out error));
        Assert.Contains("No tag type", error);
        Assert.Equal(-1, SpatialTagPlanner.MatchTagType(new List<(string, string)>(), "x", out error));
        Assert.Contains("load", error);
    }

    // ── Dimension text ───────────────────────────────────────────────────────

    private static Dictionary<string, object?> Args(params (string Key, object? Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value);

    [Fact]
    public void DimensionEdit_AbsentKeepsEmptyClears()
    {
        var edit = DimensionTextPlanner.ParseEdit(Args(("prefix", "~"), ("valueOverride", ""), ("suffix", null)), false, out var error);
        Assert.Null(error);
        Assert.Equal("~", edit!.Prefix);
        Assert.Equal(string.Empty, edit.ValueOverride);
        Assert.Null(edit.Suffix);
        Assert.Null(edit.Above);

        var changes = DimensionTextPlanner.Plan(
            new DimensionTextState { Prefix = "", Suffix = "mm", ValueOverride = "EQ" }, edit);
        Assert.Collection(changes,
            c => { Assert.Equal("prefix", c.Field); Assert.Equal("", c.From); Assert.Equal("~", c.To); },
            c => { Assert.Equal("valueOverride", c.Field); Assert.Equal("EQ", c.From); Assert.Equal("", c.To); });
    }

    [Fact]
    public void DimensionEdit_ClearOverridesClearsWhatIsNotGiven()
    {
        var edit = DimensionTextPlanner.ParseEdit(Args(("below", "TYP.")), true, out var error);
        Assert.Null(error);
        Assert.Equal("", edit!.Prefix);
        Assert.Equal("", edit.Suffix);
        Assert.Equal("", edit.Above);
        Assert.Equal("TYP.", edit.Below);
        Assert.Equal("", edit.ValueOverride);
    }

    [Fact]
    public void DimensionEdit_NothingToChangeAndLineBreaksAreRefused()
    {
        Assert.Null(DimensionTextPlanner.ParseEdit(Args(), false, out var error));
        Assert.Contains("Nothing to change", error);
        Assert.Null(DimensionTextPlanner.ParseEdit(Args(("above", "a\nb")), false, out error));
        Assert.Contains("line break", error);
        Assert.Null(DimensionTextPlanner.ParseEdit(Args(("suffix", new string('x', 300))), false, out error));
        Assert.Contains("at most", error);
    }

    [Fact]
    public void DimensionEdit_JsonNullKeepsTheField()
    {
        var edit = DimensionTextPlanner.ParseEdit(Args(("prefix", JValue.CreateNull()), ("suffix", new JValue(" mm"))), false, out _);
        Assert.Null(edit!.Prefix);
        Assert.Equal(" mm", edit.Suffix);
    }

    [Fact]
    public void DimensionPlan_UnchangedFieldsAreNotListed()
    {
        var edit = new DimensionTextEdit { Suffix = " mm", Above = "" };
        Assert.Empty(DimensionTextPlanner.Plan(new DimensionTextState { Suffix = " mm" }, edit));
    }

    [Fact]
    public void DimensionItems_ParsePerDimensionText()
    {
        var items = DimensionTextPlanner.ParseItems(JArray.Parse(
            "[{\"elementId\": 10, \"valueOverride\": \"VARIES\"}, {\"id\": 11, \"segmentIndex\": 2, \"clearOverrides\": true, \"below\": \"EQ\"}, {\"elementId\": 12, \"segments\": [0, 1, 1], \"prefix\": \"\"}]"),
            out var error);
        Assert.Null(error);
        Assert.Equal(3, items!.Count);
        Assert.Equal(10, items[0].ElementId);
        Assert.Equal("VARIES", items[0].ValueOverride);
        Assert.Null(items[0].Segments);
        Assert.Equal(new List<int> { 2 }, items[1].Segments);
        Assert.Equal("", items[1].Prefix);
        Assert.Equal("EQ", items[1].Below);
        Assert.Equal(new List<int> { 0, 1 }, items[2].Segments);
        Assert.Equal("", items[2].Prefix);
    }

    [Theory]
    [InlineData("{}", "JSON array")]
    [InlineData("[]", "empty")]
    [InlineData("[{\"prefix\": \"x\"}]", "elementId")]
    [InlineData("[{\"elementId\": 5}]", "nothing to change")]
    [InlineData("[{\"elementId\": 5, \"segmentIndex\": -1, \"prefix\": \"x\"}]", "segment")]
    [InlineData("[{\"elementId\": 5, \"suffix\": \"a\\nb\"}]", "line break")]
    public void DimensionItems_RefuseBadEntries(string json, string mentions)
    {
        object raw = json.StartsWith("[") ? JArray.Parse(json) : JObject.Parse(json);
        Assert.Null(DimensionTextPlanner.ParseItems(raw, out var error));
        Assert.Contains(mentions, error);
    }

    [Fact]
    public void DimensionItems_AcceptAJsonString()
    {
        var items = DimensionTextPlanner.ParseItems("[{\"elementId\": 4, \"suffix\": \" mm\"}]", out var error);
        Assert.Null(error);
        Assert.Single(items!);
    }

    [Fact]
    public void SegmentsToEdit_SingleAndMultiSegmentDimensions()
    {
        Assert.Equal(new[] { -1 }, DimensionTextPlanner.SegmentsToEdit(0, null, out var missing));
        Assert.Empty(missing);
        Assert.Equal(new[] { -1 }, DimensionTextPlanner.SegmentsToEdit(1, new List<int> { 0, 3 }, out missing));
        Assert.Equal(new[] { 3 }, missing);
        Assert.Equal(new[] { 0, 1, 2 }, DimensionTextPlanner.SegmentsToEdit(3, null, out missing));
        Assert.Equal(new[] { 2 }, DimensionTextPlanner.SegmentsToEdit(3, new List<int> { 2, 7 }, out missing));
        Assert.Equal(new[] { 7 }, missing);
    }

    // ── Family rename ────────────────────────────────────────────────────────

    private static FamilyRenameCandidate Family(long id, string name, string? blocked = null) =>
        new() { FamilyId = id, Name = name, Category = "Lighting Fixtures", BlockedReason = blocked };

    [Fact]
    public void FamilyRename_FindReplaceAndUnchanged()
    {
        var candidates = new[] { Family(1, "EL_Lamp_A"), Family(2, "Socket") };
        var plan = FamilyRenamePlanner.Plan(candidates, candidates.Select(c => c.Name), "FindReplace", "EL_", "EULE_", "", "", "");
        Assert.Equal(FamilyRenamePlanner.ActionRename, plan[0].Action);
        Assert.Equal("EULE_Lamp_A", plan[0].NewName);
        Assert.Equal(FamilyRenamePlanner.ActionUnchanged, plan[1].Action);
    }

    [Fact]
    public void FamilyRename_TemplateGivesOneFamilyAFixedName()
    {
        var plan = FamilyRenamePlanner.Plan(new[] { Family(1, "Old") }, new[] { "Old", "Other" }, "Template", "", "", "", "", "New Name");
        Assert.True(plan[0].WillRename);
        Assert.Equal("New Name", plan[0].NewName);
    }

    [Fact]
    public void FamilyRename_TakenNameIsBlockedIgnoringCase()
    {
        var plan = FamilyRenamePlanner.Plan(new[] { Family(1, "Lamp") }, new[] { "Lamp", "DOWNLIGHT" }, "Template", "", "", "", "", "Downlight");
        Assert.Equal(FamilyRenamePlanner.ActionBlocked, plan[0].Action);
        Assert.Contains("already exists", plan[0].Reason);
    }

    [Fact]
    public void FamilyRename_CaseOnlyChangeOfItsOwnNameIsAllowed()
    {
        var plan = FamilyRenamePlanner.Plan(new[] { Family(1, "lamp") }, new[] { "lamp" }, "Template", "", "", "", "", "Lamp");
        Assert.True(plan[0].WillRename);
    }

    [Fact]
    public void FamilyRename_TakingANameAnotherFamilyGivesUpIsAllowed()
    {
        // B → B_old frees "B" for A → B in the same batch (the tool renames through temporary names).
        var candidates = new[] { Family(1, "A"), Family(2, "B") };
        var plan = FamilyRenamePlanner.Plan(candidates, new[] { "A", "B" }, "RegexFindReplace", "^A$|^B$", "", "", "", "");
        Assert.All(plan, p => Assert.Equal(FamilyRenamePlanner.ActionBlocked, p.Action)); // empty names are invalid

        plan = FamilyRenamePlanner.Plan(candidates, new[] { "A", "B" }, "RegexFindReplace", "^(?:A|B)$", "${0}${0}", "", "", "");
        Assert.All(plan, p => Assert.True(p.WillRename));

        var swap = FamilyRenamePlanner.Plan(new[] { Family(1, "A"), Family(2, "AA") }, new[] { "A", "AA" },
            "PrefixSuffix", "", "", "A", "", "");
        // A → AA (given up by AA → AAA): allowed.
        Assert.All(swap, p => Assert.True(p.WillRename));
    }

    [Fact]
    public void FamilyRename_TwoFamiliesToOneNameAreBothBlocked()
    {
        var candidates = new[] { Family(1, "Lamp 1"), Family(2, "Lamp 2") };
        var plan = FamilyRenamePlanner.Plan(candidates, candidates.Select(c => c.Name), "Template", "", "", "", "", "Lamp");
        Assert.All(plan, p =>
        {
            Assert.Equal(FamilyRenamePlanner.ActionBlocked, p.Action);
            Assert.Contains("2 families", p.Reason);
        });
    }

    [Fact]
    public void FamilyRename_NameTakenOutsideTheBatchBlocksOnlyThatFamily()
    {
        var plan = FamilyRenamePlanner.Plan(new[] { Family(1, "A"), Family(2, "B") }, new[] { "A", "B", "Bnew" },
            "PrefixSuffix", "", "", "", "new", "");
        Assert.True(plan[0].WillRename);
        Assert.Equal("Anew", plan[0].NewName);
        Assert.Equal(FamilyRenamePlanner.ActionBlocked, plan[1].Action);
    }

    [Fact]
    public void FamilyRename_ChainCollisionCascades()
    {
        // X → Xx and Xx → Xxx; Xxx exists outside the batch, so Xx → Xxx is blocked, Xx keeps its name, and X → Xx
        // is blocked as well.
        var plan = FamilyRenamePlanner.Plan(new[] { Family(1, "X"), Family(2, "Xx") }, new[] { "X", "Xx", "Xxx" },
            "PrefixSuffix", "", "", "", "x", "");
        Assert.All(plan, p => Assert.Equal(FamilyRenamePlanner.ActionBlocked, p.Action));
        Assert.Contains("keeps its name", plan[0].Reason);

        // Without Xxx the same chain renames both: Xx gives its name up to X.
        plan = FamilyRenamePlanner.Plan(new[] { Family(1, "X"), Family(2, "Xx") }, new[] { "X", "Xx" },
            "PrefixSuffix", "", "", "", "x", "");
        Assert.All(plan, p => Assert.True(p.WillRename));
    }

    [Fact]
    public void FamilyRename_BlockedFamilyKeepsItsNameForOthers()
    {
        // Lamp is borrowed by someone else, so Lamp 2 → Lamp stays blocked even though the batch renames Lamp too.
        var plan = FamilyRenamePlanner.Plan(
            new[] { Family(1, "Lamp", "borrowed by another user (Mari)"), Family(2, "Lamp 2") }, new[] { "Lamp", "Lamp 2" },
            "RegexFindReplace", " 2$", "", "", "", "");
        Assert.Equal(FamilyRenamePlanner.ActionBlocked, plan[0].Action);
        Assert.Equal(FamilyRenamePlanner.ActionBlocked, plan[1].Action);
    }

    [Fact]
    public void FamilyRename_BlockedCandidateKeepsItsName()
    {
        var plan = FamilyRenamePlanner.Plan(new[] { Family(1, "Lamp", "borrowed by another user (Mari)") }, new[] { "Lamp" },
            "PrefixSuffix", "", "", "EL_", "", "");
        Assert.Equal(FamilyRenamePlanner.ActionBlocked, plan[0].Action);
        Assert.Equal("Lamp", plan[0].NewName);
        Assert.Contains("Mari", plan[0].Reason);
    }

    [Theory]
    [InlineData("Lamp [A]")]
    [InlineData("Lamp:1")]
    [InlineData(" Lamp")]
    [InlineData("")]
    public void FamilyRename_InvalidNamesAreBlocked(string newName)
    {
        var plan = FamilyRenamePlanner.Plan(new[] { Family(1, "Lamp") }, new[] { "Lamp" }, "Template", "", "", "", "", newName);
        if (newName.Length == 0)
        {
            // An empty template keeps the name (RenameEngine), so nothing is renamed.
            Assert.Equal(FamilyRenamePlanner.ActionUnchanged, plan[0].Action);
            return;
        }
        Assert.Equal(FamilyRenamePlanner.ActionBlocked, plan[0].Action);
        Assert.False(FamilyRenamePlanner.IsValidFamilyName(newName, out _));
    }
}
