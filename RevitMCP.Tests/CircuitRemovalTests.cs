using RevitMCP.Addin.Electrical;
using RevitMCP.Addin.Plans;
using RevitMCP.Bridge;
using RevitMCP.Village;
using Xunit;
using static RevitMCP.Addin.Electrical.CircuitRemovalPlanner;

namespace RevitMCP.Tests;

/// <summary>revit_remove_elements_from_circuit and revit_disconnect_circuit_panel: the plan and the tool surface.</summary>
public class CircuitRemovalTests
{
    private static ElementState On(long id, params long[] circuits) => new(id, circuits);

    private static Dictionary<long, int> Loads(params (long Circuit, int Count)[] loads) =>
        loads.ToDictionary(l => l.Circuit, l => l.Count);

    // ── Remove elements ──

    [Fact]
    public void RemovesFromEveryCircuitTheElementIsOn()
    {
        var plan = PlanRemoval(new[] { On(1, 100, 200) }, Loads((100, 3), (200, 2)), 0, false);
        var e = Assert.Single(plan.Elements);
        Assert.Equal(Remove, e.Status);
        Assert.Equal(new long[] { 100, 200 }, e.RemoveFromCircuitIds);
        Assert.Empty(plan.CircuitsEmptied);
    }

    [Fact]
    public void CircuitIdLimitsTheRemovalToThatCircuit()
    {
        var plan = PlanRemoval(new[] { On(1, 100, 200), On(2, 200) }, Loads((100, 3), (200, 5)), 100, false);
        Assert.Equal(new long[] { 100 }, plan.Elements[0].RemoveFromCircuitIds);
        Assert.Equal(Skip, plan.Elements[1].Status);
        Assert.Contains("Not on circuit 100", plan.Elements[1].Reason);
    }

    [Fact]
    public void ElementOnNoCircuitIsSkippedSoARepeatIsHarmless()
    {
        var plan = PlanRemoval(new[] { On(1) }, Loads(), 0, false);
        Assert.Equal(Skip, Assert.Single(plan.Elements).Status);
        Assert.Equal(0, plan.RejectCount);
    }

    [Fact]
    public void IneligibleElementIsRejectedWithItsReason()
    {
        var plan = PlanRemoval(new[] { new ElementState(1, new long[0], "Element has no MEP model.") }, Loads(), 0, false);
        var e = Assert.Single(plan.Elements);
        Assert.Equal(Reject, e.Status);
        Assert.Equal("Element has no MEP model.", e.Reason);
    }

    [Fact]
    public void EmptyingACircuitIsRefusedByDefault()
    {
        // Both loads of circuit 100 asked for: removing them would make Revit delete the circuit.
        var plan = PlanRemoval(new[] { On(1, 100), On(2, 100) }, Loads((100, 2)), 0, false);
        Assert.All(plan.Elements, e => Assert.Equal(Reject, e.Status));
        Assert.Contains("allowCircuitDeletion", plan.Elements[0].Reason);
        Assert.Empty(plan.CircuitsEmptied);
        Assert.Equal(2, plan.RefusedPairs.Count);
    }

    [Fact]
    public void EmptyingACircuitIsAllowedWhenAsked()
    {
        var plan = PlanRemoval(new[] { On(1, 100), On(2, 100) }, Loads((100, 2)), 0, true);
        Assert.All(plan.Elements, e => Assert.Equal(Remove, e.Status));
        Assert.Equal(new long[] { 100 }, plan.CircuitsEmptied);
    }

    [Fact]
    public void PartialRemovalKeepsTheCircuitAlive()
    {
        var plan = PlanRemoval(new[] { On(1, 100) }, Loads((100, 2)), 0, false);
        Assert.Equal(Remove, Assert.Single(plan.Elements).Status);
        Assert.Empty(plan.RefusedPairs);
    }

    [Fact]
    public void ElementOnTwoCircuitsLeavesOnlyTheOneThatSurvives()
    {
        // Circuit 100 has only element 1; circuit 200 has others too.
        var plan = PlanRemoval(new[] { On(1, 100, 200) }, Loads((100, 1), (200, 4)), 0, false);
        var e = Assert.Single(plan.Elements);
        Assert.Equal(Remove, e.Status);
        Assert.Equal(new long[] { 200 }, e.RemoveFromCircuitIds);
        Assert.Contains("circuit 100", e.Reason);
        Assert.Equal(1, Assert.Single(plan.RefusedPairs).ElementId);
    }

    [Fact]
    public void DuplicateIdsCountOnce()
    {
        // Element 1 listed twice must not count as two of the circuit's two loads.
        var plan = PlanRemoval(new[] { On(1, 100), On(1, 100) }, Loads((100, 2)), 0, false);
        Assert.Equal(Remove, Assert.Single(plan.Elements).Status);
    }

    [Fact]
    public void KeepsRequestOrder()
    {
        var plan = PlanRemoval(new[] { On(3, 100), On(1), On(2, 100) }, Loads((100, 5)), 0, false);
        Assert.Equal(new long[] { 3, 1, 2 }, plan.Elements.Select(e => e.ElementId));
        Assert.Equal(2, plan.RemoveCount);
        Assert.Equal(1, plan.SkipCount);
    }

    // ── Disconnect panel ──

    [Fact]
    public void DisconnectSkipsCircuitsWithoutPanelAndRejectsUnknownIds()
    {
        var plan = PlanDisconnect(new[]
        {
            new CircuitState(100, true, "DB-1"),
            new CircuitState(200, true, null),
            new CircuitState(300, false, null),
            new CircuitState(100, true, "DB-1")
        });
        Assert.Equal(3, plan.Count);
        Assert.Equal(Disconnect, plan[0].Status);
        Assert.Equal(Skip, plan[1].Status);
        Assert.Equal(Reject, plan[2].Status);
        Assert.Contains("300", plan[2].Reason);
    }

    // ── Surface ──

    [Theory]
    [InlineData("revit_remove_elements_from_circuit")]
    [InlineData("revit_disconnect_circuit_panel")]
    public void ToolsAreElectricalWritesNeedingApproval(string tool)
    {
        Assert.Equal("electrical", BridgeToolGroups.GroupOf(tool));
        Assert.Equal("RequiresApproval", ToolSourceScan.Addin.Value[tool].Permission);
        var bridge = Assert.Single(ToolSourceScan.Bridge.Value, b => b.Name == tool);
        Assert.False(bridge.ReadOnly);
        Assert.Contains(tool, bridge.Targets);
        Assert.Equal(PlanToolKind.Modifies, PlanToolClassification.Classify(tool));
        var village = VillageToolClassifier.Default.Classify(tool);
        Assert.Equal(VillageAreas.Electrical, village.Area);
        Assert.Equal(VillageActivities.Modify, village.Activity);
    }

    [Fact]
    public void ToolsAreRegisteredInTheAddin()
    {
        var app = File.ReadAllText(Path.Combine(ToolSourceScan.Root(), "RevitMCP.Addin", "App.cs"));
        Assert.Contains("new RemoveElementsFromCircuitTool()", app);
        Assert.Contains("new DisconnectCircuitPanelTool()", app);
    }
}
