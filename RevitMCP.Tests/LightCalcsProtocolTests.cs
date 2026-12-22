using Newtonsoft.Json.Linq;
using RevitMCP.Addin.PanelSchematics;
using Xunit;
using Protocol = RevitMCP.Addin.LightCalcs.LightCalcsProtocol;

namespace RevitMCP.Tests;

/// <summary>The JSON the connector exchanges with the LightCalcs plugin's automation API (docs/ai-automation-api.md there).</summary>
public class LightCalcsProtocolTests
{
    [Fact]
    public void Requests_CarryOnlyWhatWasGiven()
    {
        Assert.Equal("{\"operation\":\"status\"}", Protocol.StatusRequest());
        Assert.Equal("{\"operation\":\"listRooms\",\"level\":\"02\"}", Protocol.ListRoomsRequest(" 02 ", "", null));
        Assert.Equal("{\"operation\":\"listLuminaires\",\"rooms\":[\"204\"],\"includeElementIds\":true}",
            Protocol.ListLuminairesRequest(new[] { "204", " " }, null, null, true));
        Assert.Equal("{\"operation\":\"listLuminaires\"}", Protocol.ListLuminairesRequest(null, null, null, false));
    }

    [Theory]
    [InlineData("{\"ok\":true,\"status\":\"done\",\"message\":\"2 room(s).\"}", "2 room(s).", null)]
    [InlineData("{\"ok\":false,\"status\":\"refused\",\"message\":\"There is no level 'x'.\"}", "There is no level 'x'.", "validation_failed")]
    [InlineData("{\"ok\":false,\"status\":\"failed\",\"message\":\"LightCalcs failed: x\"}", "LightCalcs failed: x", "plugin_failed")]
    [InlineData("{}", "The LightCalcs plugin gave no reason.", "plugin_failed")]
    [InlineData("nope", "The LightCalcs plugin returned an answer that is not JSON.", "plugin_failed")]
    [InlineData(null, "The LightCalcs plugin returned an answer that is not JSON.", "plugin_failed")]
    public void Answer_MapsToAToolStatus(string? json, string message, string? status)
    {
        var answer = Protocol.ParseAnswer(json);
        Assert.Equal(message, answer.Message);
        Assert.Equal(status, answer.ToolStatus);
    }

    [Fact]
    public void Warnings_NameTheMissingLightFiles_AndIncompleteReads()
    {
        var warnings = Protocol.Warnings(JObject.Parse(
            "{\"typesWithoutUsableLightFile\":[\"F : A\"],\"unloadedLinks\":2,\"notEnclosed\":1,\"windowOpen\":true}"));
        Assert.Equal(4, warnings.Count);
        Assert.Contains("F : A", warnings[0]);
        Assert.Empty(Protocol.Warnings(JObject.Parse("{\"typesWithoutUsableLightFile\":[],\"unloadedLinks\":0,\"notEnclosed\":0,\"windowOpen\":false}")));
    }

    [Fact]
    public void OldOrMissingPlugin_IsExplained()
    {
        Assert.Contains("not loaded", Protocol.Unavailable(false));
        Assert.Contains("no automation API", Protocol.Unavailable(true));
        Assert.Null(Protocol.CheckApiVersion(Protocol.RequiredApiVersion + 1));
        Assert.NotNull(Protocol.CheckApiVersion(0));
    }

    [Fact]
    public void SeveralBuilds_AreNamedByTheirPlugin()
    {
        var all = new[] { new PluginCandidates.Candidate { LoadOrder = 1 }, new PluginCandidates.Candidate { LoadOrder = 2 } };
        Assert.StartsWith("2 LightCalcs builds", PluginCandidates.Warning(all[1], all, Protocol.AssemblyName));
    }
}
