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
}
