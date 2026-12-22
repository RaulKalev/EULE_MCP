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

    [Fact]
    public void Run_CarriesOnlyWhatWasGiven_SoTheRestIsAskedFromTheUser()
    {
        var args = new Dictionary<string, object?>
        {
            ["rooms"] = new JArray("T4"), ["area"] = "", ["mode"] = "Normal", ["heightM"] = 0.8, ["gridSpacingM"] = null,
            ["leaveOutTypes"] = new string[0], ["withoutVerdict"] = false, ["document"] = "Test", ["planId"] = "p1"
        };
        Assert.Equal("{\"operation\":\"run\",\"rooms\":[\"T4\"],\"mode\":\"Normal\",\"heightM\":0.8,\"leaveOutTypes\":[],\"withoutVerdict\":false}",
            Protocol.RunRequest(args));
        Assert.Equal("{\"operation\":\"job\"}", Protocol.JobRequest("", false));
        Assert.Equal("{\"operation\":\"job\",\"jobId\":\"job_1\",\"cancel\":true}", Protocol.JobRequest("job_1", true));
        Assert.Equal("{\"operation\":\"getResults\",\"area\":\"T4\",\"mode\":\"Normal\"}", Protocol.GetResultsRequest(null, "T4", "Normal"));
    }

    [Fact]
    public void Run_NeedsTheNewerPlugin_AndTellsWhatToAsk()
    {
        Assert.Null(Protocol.CheckApiVersion(1));
        Assert.Contains("needs 2", Protocol.CheckApiVersion(1, Protocol.RunApiVersion));
        Assert.Contains("missing", Assert.Single(Protocol.Warnings(JObject.Parse("{\"missing\":[{\"field\":\"maintenanceFactor\"}]}"))));
        Assert.Contains("outdated", Assert.Single(Protocol.Warnings(JObject.Parse("{\"results\":\"Outdated\"}"))));
        Assert.Empty(Protocol.Warnings(JObject.Parse("{\"missing\":[],\"results\":\"Current\"}")));
    }

    [Fact]
    public void LightFile_SendsTheTurnOnlyWhenGiven_AndTellsWhatIsOutdated()
    {
        Assert.Equal("{\"operation\":\"setLightFile\",\"type\":\"F : A\",\"path\":\"C:\\\\a.ldt\"}", Protocol.SetLightFileRequest("F : A", @" C:\a.ldt ", null, ""));
        Assert.Contains("\"turnDeg\":0", Protocol.SetLightFileRequest("F : A", "a", 0, null));
        Assert.Contains("needs 3", Protocol.CheckApiVersion(2, Protocol.LightFileApiVersion));
        Assert.Contains("Class 204", Assert.Single(Protocol.Warnings(JObject.Parse("{\"areasToCalculateAgain\":[\"Class 204\"]}"))));
    }

    [Fact]
    public void Trial_CarriesOnlyWhatWasGiven_AndSaysNothingIsPlaced()
    {
        var args = new Dictionary<string, object?>
        {
            ["room"] = "204", ["layouts"] = JArray.Parse("[{\"columns\":3,\"rows\":2}]"), ["type"] = null, ["keepTypes"] = new string[0],
            ["requiredAverageLx"] = 500.0, ["rooms"] = new[] { "1" }, ["document"] = ""
        };
        Assert.Equal("{\"operation\":\"tryLayout\",\"room\":\"204\",\"keepTypes\":[],\"layouts\":[{\"columns\":3,\"rows\":2}],\"requiredAverageLx\":500.0}",
            Protocol.TryLayoutRequest(args));
        Assert.Contains("needs 4", Protocol.CheckApiVersion(3, Protocol.TrialApiVersion));
        Assert.Contains("not placed", Assert.Single(Protocol.Warnings(JObject.Parse("{\"trial\":true,\"layouts\":[{}]}"))));
        Assert.Empty(Protocol.Warnings(JObject.Parse("{\"trial\":true,\"state\":\"canceled\",\"layouts\":[]}")));
    }

    [Fact]
    public void Zones_CarryOnlyWhatWasGiven_AndNeedTheNewerPlugin()
    {
        var zones = JArray.Parse("[{\"kind\":\"EscapeRoute\",\"points\":[{\"x\":1,\"y\":2},{\"x\":3,\"y\":2}],\"widthM\":2}]");
        var args = new Dictionary<string, object?> { ["area"] = "T4", ["zones"] = zones, ["remove"] = null, ["document"] = "" };
        Assert.Equal("{\"operation\":\"setZones\",\"area\":\"T4\",\"zones\":" + zones.ToString(Newtonsoft.Json.Formatting.None) + "}", Protocol.SetZonesRequest(args));
        Assert.Equal("{\"operation\":\"setZones\",\"area\":\"T4\"}", Protocol.SetZonesRequest(new Dictionary<string, object?> { ["area"] = "T4" }));
        Assert.Contains("needs 6", Protocol.CheckApiVersion(5, Protocol.ZonesApiVersion));
        // An older plugin would refuse zones it does not know; a run without them still works there
        Assert.Equal(Protocol.ZonesApiVersion, Protocol.RunVersionFor(args));
        Assert.Equal(Protocol.RunApiVersion, Protocol.RunVersionFor(new Dictionary<string, object?> { ["area"] = "T4", ["zones"] = null }));
        Assert.DoesNotContain("zones", Protocol.TrialFields);
    }

    [Fact]
    public void ReportAndDrawing_CarryOnlyWhatWasGiven_AndWarnOfOutdatedResults()
    {
        var args = new Dictionary<string, object?> { ["areas"] = new[] { "T1" }, ["mode"] = null, ["path"] = "", ["csv"] = false, ["document"] = "Test" };
        Assert.Equal("{\"operation\":\"report\",\"areas\":[\"T1\"],\"csv\":false}", Protocol.ReportRequest(args));
        args = new Dictionary<string, object?> { ["area"] = "T1", ["view"] = "Plan", ["zonesOnly"] = false, ["planId"] = "p" };
        Assert.Equal("{\"operation\":\"draw\",\"area\":\"T1\",\"view\":\"Plan\",\"zonesOnly\":false}", Protocol.DrawRequest(args, false));
        Assert.EndsWith("\"preview\":true}", Protocol.DrawRequest(args, true));
        Assert.Contains("needs 5", Protocol.CheckApiVersion(4, Protocol.OutputApiVersion));
        Assert.Contains("T2 (Normal)", Assert.Single(Protocol.Warnings(JObject.Parse(
            "{\"report\":true,\"areas\":[{\"name\":\"T1\",\"mode\":\"Normal\",\"results\":\"Current\"},{\"name\":\"T2\",\"mode\":\"Normal\",\"results\":\"Outdated\"}]}"))));
        Assert.Equal("Another level.", Assert.Single(Protocol.Warnings(JObject.Parse("{\"viewId\":1,\"notes\":[\"Another level.\"]}"))));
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
