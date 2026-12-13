using Newtonsoft.Json.Linq;
using RevitMCP.Addin.PanelSchematics;
using Xunit;
using Protocol = RevitMCP.Addin.PanelSchematics.PluginAutomationProtocol;

namespace RevitMCP.Tests;

/// <summary>The JSON the connector exchanges with the PanelSchematics plugin's automation API (docs/ai-automation-api.md there).</summary>
public class PanelSchematicsPluginAutomationTests
{
    [Theory]
    [InlineData(null, "draw")]
    [InlineData("", "draw")]
    [InlineData("Draw", "draw")]
    [InlineData("updatevalues", "updateValues")]
    [InlineData("update_values", "updateValues")]
    [InlineData("createPages", null)]
    [InlineData("redraw", null)]
    public void Draw_operation_is_normalised(string? typed, string? expected)
        => Assert.Equal(expected, Protocol.NormaliseOperation(typed, Protocol.DrawOperations, Protocol.OpDraw));

    [Theory]
    [InlineData(null, "stop")]
    [InlineData("USETABLE", "useTable")]
    [InlineData("use_table", "useTable")]
    [InlineData("overwrite", null)]
    public void Conflict_choice_is_normalised(string? typed, string? expected)
        => Assert.Equal(expected, Protocol.NormaliseConflict(typed));

    [Fact]
    public void Request_carries_rows_only_when_given()
    {
        var all = JObject.Parse(Protocol.BuildRequest("draw", "123", null, "stop", dryRun: true));
        Assert.Equal("draw", (string?)all["operation"]);
        Assert.Equal("123", (string?)all["panel"]);
        Assert.True((bool)all["dryRun"]!);
        Assert.Null(all["rows"]);
        Assert.Equal("stop", (string?)all["onDrawingConflict"]);

        var some = JObject.Parse(Protocol.BuildRequest("updateValues", "123", new JArray("C:abc", "#4"), null, dryRun: false));
        Assert.Equal(new[] { "C:abc", "#4" }, some["rows"]!.Values<string>());
        Assert.False((bool)some["dryRun"]!);
        Assert.Null(some["onDrawingConflict"]);
    }

    [Fact]
    public void Answer_is_read_with_notices_and_conflicts()
    {
        var answer = Protocol.ParseAnswer(
            "{\"ok\":false,\"status\":\"conflicts\",\"message\":\"2 value(s) differ\",\"apiVersion\":1," +
            "\"conflicts\":[{\"reaNr\":3},{\"reaNr\":4}],\"notices\":[\"Viga: x\"]}");
        Assert.False(answer.Ok);
        Assert.Equal("conflicts", answer.Status);
        Assert.Equal(1, answer.ApiVersion);
        Assert.Equal(2, answer.ConflictCount);
        Assert.Equal(new[] { "Viga: x" }, answer.Notices);
        Assert.Equal("drawing_conflicts", Protocol.ToolStatus(answer));
    }

    [Theory]
    [InlineData("{\"ok\":true,\"status\":\"done\",\"message\":\"m\"}", null)]
    [InlineData("{\"ok\":true,\"status\":\"dry_run\",\"message\":\"m\"}", null)]
    [InlineData("{\"ok\":true,\"status\":\"nothing\",\"message\":\"m\"}", null)]
    [InlineData("{\"ok\":false,\"status\":\"refused\",\"message\":\"m\"}", "validation_failed")]
    [InlineData("{\"ok\":false,\"status\":\"failed\",\"message\":\"m\"}", "plugin_failed")]
    public void Plugin_status_maps_to_tool_status(string json, string? expected)
        => Assert.Equal(expected, Protocol.ToolStatus(Protocol.ParseAnswer(json)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    public void Broken_answers_fail(string? json)
    {
        var answer = Protocol.ParseAnswer(json);
        Assert.False(answer.Ok);
        Assert.Equal("plugin_failed", Protocol.ToolStatus(answer));
    }

    [Fact]
    public void Older_plugin_api_is_refused()
    {
        Assert.NotNull(Protocol.CheckApiVersion(null));
        Assert.NotNull(Protocol.CheckApiVersion(0));
        Assert.Null(Protocol.CheckApiVersion(Protocol.RequiredApiVersion));
        Assert.Null(Protocol.CheckApiVersion(Protocol.RequiredApiVersion + 1));
    }

    [Fact]
    public void Draw_tools_still_accept_a_version_1_plugin()
    {
        Assert.Equal(1, Protocol.RequiredApiVersion);
        Assert.Null(Protocol.CheckApiVersion(1));
        Assert.Null(Protocol.CheckApiVersion(2));
    }

    [Fact]
    public void Test_operations_need_api_version_2()
    {
        Assert.Equal(2, Protocol.TestApiVersion);
        var problem = Protocol.CheckApiVersion(1, Protocol.TestApiVersion);
        Assert.NotNull(problem);
        Assert.Contains("Update the plugin", problem);
        Assert.NotNull(Protocol.CheckApiVersion(null, Protocol.TestApiVersion));
        Assert.Null(Protocol.CheckApiVersion(2, Protocol.TestApiVersion));
        Assert.Null(Protocol.CheckApiVersion(3, Protocol.TestApiVersion));
    }

    [Fact]
    public void Version_1_requests_are_unchanged_without_requireDocument()
    {
        Assert.Equal("{\"operation\":\"draw\",\"panel\":\"123\",\"dryRun\":true,\"onDrawingConflict\":\"stop\"}",
            Protocol.BuildRequest("draw", "123", null, "stop", dryRun: true));
        Assert.Equal("{\"operation\":\"createPages\",\"panel\":\"123\",\"dryRun\":false}",
            Protocol.BuildRequest(Protocol.OpCreatePages, "123", null, null, dryRun: false));
        Assert.Equal(Protocol.BuildRequest("draw", "123", new JArray("#4"), "useTable", dryRun: false),
            Protocol.BuildRequest("draw", "123", new JArray("#4"), "useTable", dryRun: false, requireDocument: "  "));
    }

    [Fact]
    public void Draw_request_carries_requireDocument_when_given()
    {
        var request = JObject.Parse(Protocol.BuildRequest("draw", "123", null, "stop", dryRun: true, requireDocument: " _AITEST "));
        Assert.Equal("_AITEST", (string?)request["requireDocument"]);
        Assert.Equal("draw", (string?)request["operation"]);
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData("", false, false)]
    [InlineData(null, true, true)]
    [InlineData("  ", true, true)]
    [InlineData("_A", false, true)]
    [InlineData("_A", true, true)]
    [InlineData("_AITEST", false, false)]
    [InlineData("_AITEST", true, false)]
    public void RequireDocument_is_checked(string? given, bool required, bool refused)
        => Assert.Equal(refused, Protocol.CheckRequireDocument(given, required) != null);

    [Fact]
    public void Snapshot_request_is_read_only()
    {
        var bare = JObject.Parse(Protocol.BuildSnapshotRequest(null, includeSnapshot: true));
        Assert.Equal("snapshot", (string?)bare["operation"]);
        Assert.Null(bare["requireDocument"]);
        Assert.True((bool)bare["includeSnapshot"]!);

        var guarded = JObject.Parse(Protocol.BuildSnapshotRequest("_AITEST", includeSnapshot: false));
        Assert.Equal("_AITEST", (string?)guarded["requireDocument"]);
        Assert.False((bool)guarded["includeSnapshot"]!);

        // Never a file: the plugin's path / overwrite are not part of the connector's request
        foreach (var request in new[] { bare, guarded })
        {
            Assert.Null(request["path"]);
            Assert.Null(request["overwrite"]);
        }
    }

    [Fact]
    public void SelfTest_request_always_carries_requireDocument()
    {
        var request = JObject.Parse(Protocol.BuildSelfTestRequest("_AITEST", "456", allowWorkshared: true));
        Assert.Equal("selfTest", (string?)request["operation"]);
        Assert.Equal("_AITEST", (string?)request["requireDocument"]);
        Assert.Equal("456", (string?)request["panel"]);
        Assert.True((bool)request["allowWorkshared"]!);

        var noPanel = JObject.Parse(Protocol.BuildSelfTestRequest("_AITEST", null, allowWorkshared: false));
        Assert.Null(noPanel["panel"]);
        Assert.False((bool)noPanel["allowWorkshared"]!);

        Assert.Throws<ArgumentException>(() => Protocol.BuildSelfTestRequest("", null, false));
        Assert.Throws<ArgumentException>(() => Protocol.BuildSelfTestRequest("ab", null, false));
    }

    [Fact]
    public void SelfTest_warns_when_it_cannot_prove_nothing_persisted()
    {
        var clean = Protocol.ParseAnswer(
            "{\"ok\":true,\"status\":\"done\",\"message\":\"m\",\"apiVersion\":2,\"rollBack\":\"rolledBack\"," +
            "\"persisted\":{\"unchanged\":true,\"differences\":[]},\"summary\":{\"pass\":10,\"fail\":0}}");
        Assert.Empty(Protocol.SelfTestWarnings(clean));
        Assert.Null(Protocol.ToolStatus(clean));

        var dirty = Protocol.ParseAnswer(
            "{\"ok\":false,\"status\":\"failed\",\"message\":\"m\",\"rollBack\":\"rollBackFailed\"," +
            "\"persisted\":{\"unchanged\":false},\"summary\":{\"pass\":9,\"fail\":1}}");
        var warnings = Protocol.SelfTestWarnings(dirty);
        Assert.Equal(2, warnings.Count);
        Assert.Contains("without saving", warnings[0]);
        Assert.Equal("plugin_failed", Protocol.ToolStatus(dirty));

        var refused = Protocol.ParseAnswer("{\"ok\":false,\"status\":\"refused\",\"message\":\"requireDocument does not match\"}");
        Assert.Empty(Protocol.SelfTestWarnings(refused));
        Assert.Equal("validation_failed", Protocol.ToolStatus(refused));
    }
    private const string WideConflicts =
        "{\"ok\":false,\"status\":\"conflicts\",\"message\":\"m\",\"apiVersion\":2,\"conflicts\":[" +
        "{\"identity\":\"C:1\",\"reaNr\":12,\"groupNr\":\"12\",\"groupName\":\"Valgustus\",\"field\":\"circuitBreaker\"," +
        "\"label\":\"Kaitse lüliti\",\"parameter\":\"Circuit Breaker\",\"drawing\":\"C​​​20\",\"drawingShown\":\"C20\"," +
        "\"drawingHasInvisibleCharacters\":true,\"table\":\"C16\",\"drawingValueCanBeKept\":true,\"note\":\"Joonise väärtuses on nähtamatuid märke.\"}," +
        "{\"identity\":\"C:2\",\"reaNr\":13,\"groupNr\":\"13\",\"groupName\":\"Pistik\",\"field\":\"kW\",\"label\":\"kW\",\"parameter\":\"kW\"," +
        "\"drawing\":\"2.5\",\"drawingShown\":\"2.5\",\"drawingHasInvisibleCharacters\":false,\"table\":\"1.2\",\"drawingValueCanBeKept\":false," +
        "\"note\":\"Revit arvutab koormuse.\"}," +
        "{\"identity\":\"C:3\",\"reaNr\":14,\"groupNr\":\"14\",\"groupName\":\"X\",\"field\":\"phase\",\"label\":\"Faas\",\"parameter\":\"Phase\"," +
        "\"drawing\":\"2\",\"drawingShown\":\"2\",\"drawingHasInvisibleCharacters\":false,\"table\":\"1\",\"drawingValueCanBeKept\":true,\"note\":null}]}";

    [Fact]
    public void Wide_conflicts_are_read_with_every_field()
    {
        var conflicts = Protocol.ReadConflicts(Protocol.ParseAnswer(WideConflicts));
        Assert.Equal(3, conflicts.Count);
        var breaker = conflicts[0];
        Assert.Equal("circuitBreaker", breaker.Field);
        Assert.Equal("Kaitse lüliti", breaker.Label);
        Assert.Equal("C20", breaker.DrawingShown);
        Assert.Equal("C​​​20", breaker.Drawing);
        Assert.True(breaker.DrawingHasInvisibleCharacters);
        Assert.True(breaker.Protected);
        Assert.Equal("12", breaker.GroupNr);
        Assert.False(conflicts[1].DrawingValueCanBeKept);
        Assert.False(conflicts[2].Protected);
        Assert.Null(conflicts[2].Note);

        var table = Protocol.ConflictTable(conflicts);
        Assert.Equal("C20", (string?)table[0]["drawingShown"]);
        Assert.Equal("C16", (string?)table[0]["table"]);
        Assert.True((bool)table[0]["protected"]!);
    }

    [Fact]
    public void Conflicts_from_an_older_plugin_get_field_and_shown_value()
    {
        var conflicts = Protocol.ReadConflicts(Protocol.ParseAnswer(
            "{\"ok\":false,\"status\":\"conflicts\",\"message\":\"m\",\"conflicts\":[" +
            "{\"identity\":\"C:1\",\"reaNr\":3,\"parameter\":\"Paigaldus - Samm\",\"drawing\":\" 2​ \",\"table\":\"3\"}]}"));
        var only = Assert.Single(conflicts);
        Assert.Equal("samm", only.Field);
        Assert.Equal("2", only.DrawingShown);
        Assert.True(only.DrawingHasInvisibleCharacters);
        Assert.Null(only.DrawingValueCanBeKept);
    }

    [Fact]
    public void Conflict_warnings_flag_invisible_characters_and_protected_fields()
    {
        var warnings = Protocol.ConflictWarnings(Protocol.ReadConflicts(Protocol.ParseAnswer(WideConflicts)));
        Assert.Contains(warnings, w => w.Contains("useTable OVERWRITES"));
        Assert.Contains(warnings, w => w.Contains("invisible characters") && w.Contains("Rea Nr 12") && w.Contains("'C20'") && w.Contains("'C16'"));
        Assert.Contains(warnings, w => w.Contains("circuitBreaker, kW") && w.Contains("overwriteFields"));
        Assert.Contains(warnings, w => w.Contains("cannot be taken into the row") && w.Contains("Revit arvutab"));
        Assert.Empty(Protocol.ConflictWarnings(Array.Empty<Protocol.Conflict>()));
    }

    [Fact]
    public void UseTable_needs_the_user_to_name_each_protected_field()
    {
        var conflicts = Protocol.ReadConflicts(Protocol.ParseAnswer(WideConflicts));
        Assert.Equal(new[] { "circuitBreaker", "kW" }, Protocol.UnconfirmedProtectedFields(conflicts, Array.Empty<string>()));
        Assert.Equal(new[] { "kW" }, Protocol.UnconfirmedProtectedFields(conflicts, new[] { "CircuitBreaker" }));
        Assert.Empty(Protocol.UnconfirmedProtectedFields(conflicts, new[] { "circuit_breaker", "Kw" }));
        // phase is not protected: it needs no overwriteFields
        Assert.Empty(Protocol.UnconfirmedProtectedFields(conflicts.Where(c => c.Field == "phase"), Array.Empty<string>()));
    }

    [Theory]
    [InlineData("wireType", "wireType")]
    [InlineData("wire_type", "wireType")]
    [InlineData("Wire Type", "wireType")]
    [InlineData("Lisa kW", "lisaKW")]
    [InlineData("lisakw", "lisaKW")]
    [InlineData("Rea Nr", null)]
    [InlineData("", null)]
    public void Conflict_fields_are_normalised(string typed, string? expected)
        => Assert.Equal(expected, Protocol.NormaliseConflictField(typed));

    [Fact]
    public void Drawing_values_are_cleaned_like_the_plugin()
    {
        Assert.Equal("C20", Protocol.CleanDrawingValue("C​‌‍﻿­⁠" + "20"));
        Assert.Equal("a b", Protocol.CleanDrawingValue("  a \r\n  b "));
        Assert.Equal(string.Empty, Protocol.CleanDrawingValue(null));
    }
}

/// <summary>Circuits moved to another panel (PanelSchematics #92 / PR #98).</summary>
public class PanelSchematicsMovedRowsTests
{
    [Fact]
    public void Symbol_on_another_panels_schematic_gets_no_values()
    {
        // not a panel schematic, or unknown: as before
        Assert.True(PanelSchematicsMovedRows.MaySyncDrawnSymbol(null, 5));
        Assert.True(PanelSchematicsMovedRows.MaySyncDrawnSymbol(new List<long>(), 5));
        // circuit on no panel: nothing proves the symbol stale
        Assert.True(PanelSchematicsMovedRows.MaySyncDrawnSymbol(new List<long> { 7 }, null));
        // on the circuit's own panel's schematic
        Assert.True(PanelSchematicsMovedRows.MaySyncDrawnSymbol(new List<long> { 7, 5 }, 5));
        // left on the old panel's schematic
        Assert.False(PanelSchematicsMovedRows.MaySyncDrawnSymbol(new List<long> { 7 }, 5));
    }

    [Fact]
    public void MovedAway_is_read_and_warned_about()
    {
        var answer = JObject.Parse(
            "{\"ok\":true,\"status\":\"dry_run\",\"message\":\"m\",\"movedAway\":[" +
            "{\"reaNr\":4,\"groupNr\":\"F2\",\"groupName\":\"Valgustus\",\"nowOnPanel\":\"K2\",\"handling\":\"kept on the drawing\"}," +
            "{\"reaNr\":0,\"groupNr\":null,\"groupName\":null,\"nowOnPanel\":\"ühegi kilbita\",\"handling\":\"kept on the drawing\"}]}");
        var moved = PanelSchematicsMovedRows.Read(answer);
        Assert.Equal(2, moved.Count);
        Assert.Equal(4, moved[0].ReaNr);
        Assert.Equal("K2", moved[0].NowOnPanel);
        Assert.Equal("kept on the drawing", moved[0].Handling);
        Assert.Equal("Rea Nr 4 (F2 Valgustus) → now on K2", moved[0].Text);
        Assert.Null(moved[1].GroupNr);

        var warning = PanelSchematicsMovedRows.Warning(moved);
        Assert.NotNull(warning);
        Assert.Contains("Kilbiskeemid window", warning);
        Assert.Contains("Do NOT delete", warning);
        Assert.Contains("Rea Nr 4", warning);
    }

    [Fact]
    public void Answer_without_movedAway_has_none()
    {
        Assert.Empty(PanelSchematicsMovedRows.Read(JObject.Parse("{\"ok\":true,\"status\":\"done\"}")));
        Assert.Null(PanelSchematicsMovedRows.Warning(new List<PanelSchematicsMovedRows.MovedAway>()));
    }
}
