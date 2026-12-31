using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Plans;
using RevitMCP.Addin.Tagging;
using RevitMCP.Bridge;
using Xunit;

namespace RevitMCP.Tests;

/// <summary>Pure parts of revit_set_tag_hosts (Add/Remove Host).</summary>
public class TagHostTests
{
    private static Dictionary<string, object?> Args(string json) =>
        JObject.Parse(json).Properties().ToDictionary(p => p.Name, p => (object?)p.Value);

    private static TagHostEdit Edit(string json)
    {
        var edit = TagHostPlanner.ParseEdit(Args(json), "", out var error);
        Assert.Null(error);
        return edit!;
    }

    [Fact]
    public void ReadsHostAndLinkedElements()
    {
        var edit = Edit("{\"tagId\":7,\"addElementIds\":[11,12,11],\"removeElementIds\":[13],\"addLinkedElements\":[\"link:900:5\"],\"removeLinkedElements\":[\"LINK:900:6\"],\"leaders\":\"One\",\"mergeElbows\":true}");
        Assert.Equal(7, edit.TagId);
        Assert.Equal(new[] { "host:11", "host:12", "link:900:5" }, edit.Add);
        Assert.Equal(new[] { "host:13", "link:900:6" }, edit.Remove);
        Assert.Equal("one", edit.Leaders);
        Assert.True(edit.MergeElbows);
    }

    /// <summary>What the bridge sends for a call with only tagId: every other argument is empty.</summary>
    [Fact]
    public void EmptyArgumentsChangeNothing()
    {
        var edit = Edit("{\"tagId\":7,\"addElementIds\":[],\"removeElementIds\":[],\"addLinkedElements\":[],\"removeLinkedElements\":[],\"useSelection\":false,\"leaders\":\"\",\"leaderEndCondition\":\"\",\"leaderEnds\":null,\"mergeElbows\":null,\"items\":null}");
        Assert.False(edit.HasAnything);
        Assert.Null(edit.Leaders);
        Assert.Null(edit.MergeElbows);
    }

    [Fact]
    public void LeadersAloneAreAnEdit()
    {
        var edit = Edit("{\"tagId\":7,\"mergeElbows\":false}");
        Assert.True(edit.HasAnything);
        Assert.False(edit.ChangesHosts);
    }

    [Theory]
    [InlineData("{\"tagId\":7,\"addElementIds\":[\"x\"]}", "addElementIds: 'x' is not an element id")]
    [InlineData("{\"tagId\":7,\"addElementIds\":[-4]}", "'-4' is not an element id")]
    [InlineData("{\"tagId\":7,\"addLinkedElements\":[\"900:5\"]}", "addLinkedElements[0]")]
    [InlineData("{\"tagId\":7,\"leaders\":\"some\"}", "not all, one or none")]
    [InlineData("{\"tagId\":7,\"mergeElbows\":\"maybe\"}", "not true or false")]
    [InlineData("{\"tagId\":7,\"leaderEndCondition\":\"loose\"}", "not Attached or Free")]
    [InlineData("{\"tagId\":7,\"leaderEnds\":[{\"elementId\":1}]}", "leaderEnds[0] has no xMm")]
    [InlineData("{\"tagId\":7,\"leaderEnds\":[{\"xMm\":\"left\"}]}", "leaderEnds[0].xMm: 'left' is not a number")]
    [InlineData("{\"tagId\":7,\"leaderEnds\":[5]}", "leaderEnds[0] is not an object")]
    [InlineData("{\"tagId\":7,\"leaderEnds\":[{\"linkedElement\":\"900:5\",\"xMm\":1}]}", "linkedElement: '900:5'")]
    [InlineData("{\"tagId\":7,\"leaderEndCondition\":\"Attached\",\"leaderEnds\":[{\"xMm\":1}]}", "needs free leader ends")]
    [InlineData("{\"tagId\":7,\"addElementIds\":[5],\"removeElementIds\":[5]}", "host:5 is in both")]
    [InlineData("{\"tagId\":7,\"addElementIds\":[7]}", "the tag itself")]
    public void RejectsBadValues(string json, string expected)
    {
        Assert.Null(TagHostPlanner.ParseEdit(Args(json), "", out var error));
        Assert.Contains(expected, error);
    }

    [Fact]
    public void ItemsAreReadPerTag()
    {
        var items = TagHostPlanner.ParseItems("[{\"tagId\":7,\"addElementIds\":[1]},{\"tagId\":8,\"leaders\":\"none\"}]", out var error);
        Assert.Null(error);
        Assert.Equal(new long[] { 7, 8 }, items!.Select(i => i.TagId));
        Assert.Equal("none", items[1].Leaders);
    }

    [Theory]
    [InlineData("[]", "items is empty")]
    [InlineData("[5]", "items[0]: not an object")]
    [InlineData("[{\"addElementIds\":[1]}]", "items[0]: tagId is missing")]
    [InlineData("[{\"tagId\":7}]", "items[0]: nothing to change")]
    [InlineData("[{\"tagId\":7,\"addElementIds\":[1]},{\"tagId\":7,\"addElementIds\":[2]}]", "listed twice")]
    [InlineData("[{\"tagId\":7,\"addElementIds\":[1]},{\"tagId\":8,\"leaders\":\"x\"}]", "items[1]: leaders")]
    [InlineData("{}", "must be a JSON array")]
    public void RejectsBadItems(string raw, string expected)
    {
        Assert.Null(TagHostPlanner.ParseItems(raw, out var error));
        Assert.Contains(expected, error);
    }

    [Fact]
    public void PlanSortsOutWhatIsAlreadyDone()
    {
        var plan = TagHostPlanner.Plan(new[] { "host:1", "host:2" },
            Edit("{\"tagId\":7,\"addElementIds\":[2,3],\"removeElementIds\":[1,9]}"));
        Assert.Null(plan.Error);
        Assert.Equal(new[] { "host:3" }, plan.ToAdd);
        Assert.Equal(new[] { "host:2" }, plan.AlreadyHosts);
        Assert.Equal(new[] { "host:1" }, plan.ToRemove);
        Assert.Equal(new[] { "host:9" }, plan.NotHosts);
        Assert.Equal(2, plan.HostCountAfter);
    }

    [Fact]
    public void TheLastHostStays()
    {
        var plan = TagHostPlanner.Plan(new[] { "host:1" }, Edit("{\"tagId\":7,\"removeElementIds\":[1]}"));
        Assert.Contains("at least one host", plan.Error);

        // Swapping it for another host is fine.
        plan = TagHostPlanner.Plan(new[] { "host:1" }, Edit("{\"tagId\":7,\"removeElementIds\":[1],\"addElementIds\":[2]}"));
        Assert.Null(plan.Error);
        Assert.Equal(1, plan.HostCountAfter);
    }

    [Fact]
    public void OneLeaderNeedsTwoHosts()
    {
        Assert.Contains("two hosts", TagHostPlanner.Plan(new[] { "host:1" }, Edit("{\"tagId\":7,\"leaders\":\"one\"}")).Error);
        Assert.Null(TagHostPlanner.Plan(new[] { "host:1" }, Edit("{\"tagId\":7,\"leaders\":\"one\",\"addElementIds\":[2]}")).Error);
    }

    [Fact]
    public void LeaderEndsAreFreeAndNameTheirHost()
    {
        var edit = Edit("{\"tagId\":7,\"leaderEnds\":[{\"elementId\":1,\"xMm\":1200.5,\"yMm\":-30},{\"linkedElement\":\"link:9:5\",\"zMm\":0}]}");
        Assert.Equal("free", edit.LeaderEndCondition);
        Assert.Equal(1200.5, edit.LeaderEnds[0].XMm);
        Assert.Equal(-30, edit.LeaderEnds[0].YMm);
        Assert.Null(edit.LeaderEnds[0].ZMm);
        Assert.Equal(0, edit.LeaderEnds[1].ZMm);

        var plan = TagHostPlanner.Plan(new[] { "host:1", "link:9:5" }, edit);
        Assert.Null(plan.Error);
        Assert.Equal(new[] { "host:1", "link:9:5" }, plan.LeaderEnds.Select(e => e.Key));
        Assert.Contains("link:9:5, which is not a host", TagHostPlanner.Plan(new[] { "host:1" }, edit).Error);
    }

    [Fact]
    public void LeaderEndWithoutAnElementNeedsOneHost()
    {
        var edit = Edit("{\"tagId\":7,\"leaderEnds\":[{\"xMm\":10}]}");
        Assert.Equal("host:1", Assert.Single(TagHostPlanner.Plan(new[] { "host:1" }, edit).LeaderEnds).Key);
        Assert.Contains("2 hosts", TagHostPlanner.Plan(new[] { "host:1", "host:2" }, edit).Error);

        // A host added in the same call can get its end, one taken off cannot.
        edit = Edit("{\"tagId\":7,\"addElementIds\":[2],\"removeElementIds\":[1],\"leaderEnds\":[{\"elementId\":2,\"xMm\":10}]}");
        Assert.Null(TagHostPlanner.Plan(new[] { "host:1" }, edit).Error);
        edit = Edit("{\"tagId\":7,\"addElementIds\":[2],\"removeElementIds\":[1],\"leaderEnds\":[{\"elementId\":1,\"xMm\":10}]}");
        Assert.Contains("host:1, which is not a host", TagHostPlanner.Plan(new[] { "host:1" }, edit).Error);
    }

    [Fact]
    public void SeveralTagsTakeLeaderSettingsOnly()
    {
        var edits = TagHostPlanner.ForTags(Edit("{\"leaders\":\"all\",\"leaderEndCondition\":\"Free\"}"), new long[] { 7, 8 }, out var error);
        Assert.Null(error);
        Assert.Equal(new long[] { 7, 8 }, edits!.Select(e => e.TagId));
        Assert.All(edits, e => Assert.Equal("free", e.LeaderEndCondition));

        Assert.Null(TagHostPlanner.ForTags(Edit("{\"addElementIds\":[1]}"), new long[] { 7, 8 }, out error));
        Assert.Contains("belong to one tag", error);
        Assert.Null(TagHostPlanner.ForTags(Edit("{\"leaderEnds\":[{\"xMm\":1}]}"), new long[] { 7, 8 }, out error));
        Assert.Contains("belong to one tag", error);
    }

    [Fact]
    public void KeysRoundTrip()
    {
        Assert.True(TagHostPlanner.TryParseKey(TagHostPlanner.HostKey(5), out var link, out var id));
        Assert.Null(link);
        Assert.Equal(5, id);
        Assert.True(TagHostPlanner.TryParseKey(TagHostPlanner.LinkKey(9, 5), out link, out id));
        Assert.Equal(9, link);
        Assert.Equal(5, id);
        Assert.False(TagHostPlanner.TryParseKey("host:x", out _, out _));
    }

    /// <summary>A plan with an element list must see the tag and the host elements of a call, also inside items.</summary>
    [Fact]
    public void PlansSeeTheTagAndItsHosts()
    {
        var targets = PlanArgumentScope.Extract(Args("{\"tagId\":7,\"addElementIds\":[1],\"removeElementIds\":[2],\"items\":[{\"tagId\":8,\"addElementIds\":[3]}]}"));
        Assert.Equal(new long[] { 1, 2, 3, 7, 8 }, targets.ElementIds.OrderBy(i => i));
        Assert.Equal(PlanToolKind.Modifies, PlanToolClassification.Classify("revit_set_tag_hosts"));
    }

    [Fact]
    public void ToolsAreInTheTagsGroup()
    {
        Assert.Equal("tags", BridgeToolGroups.GroupOf("revit_set_tag_hosts"));
        Assert.Equal("tags", BridgeToolGroups.GroupOf("revit_preview_set_tag_hosts"));
    }
}
