using System.Text.Json.Nodes;
using RevitMCP.Addin.PanelSchematics;
using Xunit;
using Contract = RevitMCP.Addin.PanelSchematics.PanelSchematicsContract;

namespace RevitMCP.Tests;

/// <summary>
/// Table order, moves and renumbering as the PanelSchematics plugin does them (RowTieKey, ReaNrRenumber, row groups),
/// and the fields the connector must leave on detail items for Kirjuta + Joonista.
/// </summary>
public class PanelSchematicsRowOrderTests
{
    private static RowOrderPlanner.Row Circuit(long id, int reaNr)
        => new("C:c" + id, reaNr, true, RowOrderPlanner.TieKey(id, null, null, null));

    private static RowOrderPlanner.Row Empty(string uid, int reaNr)
        => new("E:" + uid, reaNr, false, RowOrderPlanner.TieKey(null, uid, null, null));

    private static readonly RowOrderPlanner.Row[] Table =
    [
        Circuit(101, 1), Circuit(102, 2), Empty("e3", 3), Circuit(104, 4), Empty("e5", 5), Circuit(106, 6)
    ];

    private static RowOrderPlanner.Move MoveRows(params string[] rows) => new() { Rows = rows.ToList() };

    [Fact]
    public void Ties_FollowThePlugin_CircuitsByElementId_ThenEmptyRowsByUniqueId_ZeroAtTheBottom()
    {
        var order = RowOrderPlanner.Order(new[]
        {
            Empty("b", 2), Circuit(900, 2), Circuit(80, 2), Empty("a", 2), Circuit(5, 0), Circuit(7, 1)
        }).Select(r => r.Identity);

        // 80 before 900 numerically (fixed-width key), circuits before empty rows, Rea Nr 0 last
        Assert.Equal(new[] { "C:c7", "C:c80", "C:c900", "E:a", "E:b", "C:c5" }, order);
    }

    [Fact]
    public void TieKey_MatchesThePluginsRowTieKey()
    {
        Assert.Equal("0|00000000000000001234", RowOrderPlanner.TieKey(1234, "ignored", "F1", "x"));
        Assert.Equal("1|guid", RowOrderPlanner.TieKey(null, "guid", "F1", "x"));
        Assert.Equal("2|F1_Valgus", RowOrderPlanner.TieKey(null, " ", "F1", "Valgus"));
    }

    [Fact]
    public void NoMoves_OnlyRenumbers_ClosingGapsInTableOrder()
    {
        var plan = RowOrderPlanner.Apply(new[] { Circuit(1, 2), Empty("x", 5), Circuit(2, 9) }, [], []);

        Assert.True(plan.Success);
        Assert.Equal(new[] { "C:c1", "E:x", "C:c2" }, plan.Order);
        Assert.Equal(new[] { (2, 1), (5, 2), (9, 3) }, plan.Changes.Select(c => (c.From, c.To)));
    }

    [Fact]
    public void Move_Before_RenumbersOnlyTheRowsInBetween()
    {
        var move = MoveRows("C:c106");
        move.Before = "C:c102";
        var plan = RowOrderPlanner.Apply(Table, [], [move]);

        Assert.True(plan.Success);
        Assert.Equal(new[] { "C:c101", "C:c106", "C:c102", "E:e3", "C:c104", "E:e5" }, plan.Order);
        Assert.Equal(5, plan.Changes.Count);
        Assert.DoesNotContain(plan.Changes, c => c.Identity == "C:c101");
        Assert.Contains(plan.Changes, c => c.Identity == "E:e3" && !c.IsCircuit && c.From == 3 && c.To == 4);
    }

    [Fact]
    public void Move_KeepsTheMovedRowsInTableOrder_AndToEndWorks()
    {
        var move = MoveRows("E:e5", "C:c101");
        move.ToEnd = true;
        var plan = RowOrderPlanner.Apply(Table, [], [move]);

        Assert.Equal(new[] { "C:c102", "E:e3", "C:c104", "C:c106", "C:c101", "E:e5" }, plan.Order);
    }

    [Fact]
    public void GroupMember_BringsItsWholeGroup_AndADropNeverSplitsAnotherGroup()
    {
        var groups = new List<RowGroupsPayload.Group>
        {
            new() { Id = "g1", Parent = "C:c104", Dependents = { "E:e5" } },
            new() { Id = "g2", Parent = "C:c101", Dependents = { "C:c102" } }
        };

        // Moving the dependent e5 moves 104 too; "after 101" lands after the whole group g2
        var move = MoveRows("E:e5");
        move.After = "C:c101";
        var plan = RowOrderPlanner.Apply(Table, groups, [move]);

        Assert.True(plan.Success);
        Assert.Equal(new[] { "C:c101", "C:c102", "C:c104", "E:e5", "E:e3", "C:c106" }, plan.Order);

        // "before 102" lands before g2's first row
        var second = MoveRows("C:c106");
        second.Before = "C:c102";
        Assert.Equal(new[] { "C:c106", "C:c101", "C:c102", "E:e3", "C:c104", "E:e5" },
            RowOrderPlanner.Apply(Table, groups, [second]).Order);
    }

    [Fact]
    public void GroupWithoutItsParentInTheTable_IsNotABlock_AsInThePlugin()
    {
        // The plugin's ResolveEffective skips a stored group whose parent is not in the table
        var groups = new List<RowGroupsPayload.Group>
        {
            new() { Id = "stale", Parent = "C:gone", Dependents = { "C:c101", "C:c102" } }
        };
        var move = MoveRows("C:c101");
        move.ToEnd = true;
        var plan = RowOrderPlanner.Apply(Table, groups, [move]);

        Assert.True(plan.Success);
        Assert.Equal(new[] { "C:c102", "E:e3", "C:c104", "E:e5", "C:c106", "C:c101" }, plan.Order);
    }

    [Fact]
    public void Move_IsRefused_WhenTheTargetMovesToo_OrNoTargetIsGiven()
    {
        var onto = MoveRows("C:c101", "C:c102");
        onto.Before = "C:c102";
        Assert.False(RowOrderPlanner.Apply(Table, [], [onto]).Success);

        Assert.False(RowOrderPlanner.Apply(Table, [], [MoveRows("C:c101")]).Success);

        var unknown = MoveRows("C:nope");
        unknown.ToStart = true;
        Assert.False(RowOrderPlanner.Apply(Table, [], [unknown]).Success);
    }

    [Fact]
    public void SetEmptyRowNumbers_ChangesOnlyReaNr_OfTheNamedRows()
    {
        const string stored =
            "[{\"ReaNr\":3,\"UniqueId\":\"a\",\"GroupName\":\"Küte\",\"FutureField\":{\"x\":1.50}},{\"ReaNr\":5,\"UniqueId\":\"b\"}]";
        var json = RowOrderPlanner.SetEmptyRowNumbers(stored, new Dictionary<string, int> { ["a"] = 7 }, out var error);

        Assert.Null(error);
        Assert.Equal("[{\"ReaNr\":7,\"UniqueId\":\"a\",\"GroupName\":\"Küte\",\"FutureField\":{\"x\":1.50}},{\"ReaNr\":5,\"UniqueId\":\"b\"}]", json);

        Assert.Null(RowOrderPlanner.SetEmptyRowNumbers(stored, new Dictionary<string, int> { ["zz"] = 1 }, out error));
        Assert.NotNull(error);
    }

    [Fact]
    public void ReaNrAndSymbol_AreNeverWrittenToDetailItems_OtherFieldsAre()
    {
        Assert.False(Contract.WritesToDetailItems(Contract.FindRowField("ReaNr")!));
        Assert.False(Contract.WritesToDetailItems(Contract.FindRowField("Symbol")!));
        Assert.True(Contract.WritesToDetailItems(Contract.FindRowField("GroupName")!));
        Assert.True(Contract.WritesToDetailItems(Contract.FindRowField("CircuitBreaker")!));
        Assert.False(Contract.WritesToDetailItems(Contract.FindRowField("IsChecked")!)); // no detail-item parameter at all
    }
}
