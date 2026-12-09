using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Annotation;
using RevitMCP.Addin.Placement;
using Xunit;

namespace RevitMCP.Tests;

/// <summary>#179: ellipses in revit_create_curves, several translations per copy, arcs and ellipses in revit_set_line_geometry.</summary>
public class LineArcWorkflowTests
{
    private const double Short = 0.78;

    private static PlannedShape Shape(string json, bool detail = true) =>
        CurveShapePlanner.PlanOne(JObject.Parse(json), 1, detail, Short);

    // ── create_curves: ellipse ─────────────────────────────────────────────

    [Fact]
    public void WholeEllipse_WhenNoAnglesAreGiven()
    {
        var shape = Shape("{shape:'ellipse', center:{x:100,y:50}, radiusX:200, radiusY:50}");
        Assert.Null(shape.Error);
        var c = Assert.Single(shape.Curves);
        Assert.Equal("ellipse", c.Kind);
        Assert.True(shape.Closed);
        Assert.Equal(0, c.StartParam, 9);
        Assert.Equal(2 * Math.PI, c.EndParam, 9);
        Assert.Equal(360, c.SweepDeg, 9);
        // Ramanujan's approximation of the perimeter.
        double a = 200, b = 50, h = Math.Pow(a - b, 2) / Math.Pow(a + b, 2);
        Assert.Equal(Math.PI * (a + b) * (1 + 3 * h / (10 + Math.Sqrt(4 - 3 * h))), c.LengthMm, 1);
    }

    [Fact]
    public void HalfEllipseHop_200By50_FromAngles()
    {
        // The jump over a crossing cable: 200 mm wide, 50 mm high.
        var shape = Shape("{shape:'ellipse', center:{x:1000,y:500}, radiusX:100, radiusY:50, startAngleDeg:0, endAngleDeg:180}");
        Assert.Null(shape.Error);
        var c = shape.Curves[0];
        Assert.False(shape.Closed);
        Assert.Equal(1100, c.Start.X, 6);
        Assert.Equal(500, c.Start.Y, 6);
        Assert.Equal(900, c.End.X, 6);
        Assert.Equal(500, c.End.Y, 6);
        Assert.Equal(1000, c.Mid.X, 6);
        Assert.Equal(550, c.Mid.Y, 6);
        Assert.Equal(Math.PI, c.EndParam - c.StartParam, 9);
    }

    [Fact]
    public void HalfEllipseShape_DefaultsToTheUpperHalf()
    {
        var shape = Shape("{shape:'halfEllipse', center:{x:0,y:0}, radiusX:100, radiusY:50}");
        Assert.Null(shape.Error);
        Assert.Equal("ellipse", shape.Shape);
        Assert.Equal(180, shape.Curves[0].SweepDeg, 9);
        Assert.Equal(50, shape.Curves[0].Mid.Y, 6);
    }

    [Fact]
    public void RotatedEllipse_TurnsItsAxes()
    {
        var shape = Shape("{shape:'halfEllipse', center:{x:0,y:0}, radiusX:100, radiusY:50, rotationDeg:90}");
        var c = shape.Curves[0];
        Assert.Equal(0, c.Start.X, 6);
        Assert.Equal(100, c.Start.Y, 6);
        Assert.Equal(-50, c.Mid.X, 6);
    }

    [Fact]
    public void ClockwiseSweep_IsTheSameCurveRunTheOtherWay()
    {
        var c = Shape("{shape:'ellipse', center:{x:0,y:0}, radiusX:100, radiusY:50, startAngleDeg:180, sweepDeg:-180}").Curves[0];
        Assert.True(c.StartParam < c.EndParam);
        Assert.Equal(Math.PI, c.EndParam - c.StartParam, 9);
    }

    [Fact]
    public void ModelEllipse_InTheXzPlane()
    {
        var c = Shape("{shape:'ellipse', center:{x:0,y:0,z:1000}, radiusX:100, radiusY:50, plane:'xz', startAngleDeg:0, endAngleDeg:180}", detail: false).Curves[0];
        Assert.Equal(1050, c.Mid.Z, 6);
        Assert.Equal(0, c.Mid.Y, 6);
    }

    [Fact]
    public void RadiusXAndRadiusY_InferTheEllipseShape()
    {
        Assert.Equal("ellipse", Shape("{center:{x:0,y:0}, radiusX:100, radiusY:50}").Shape);
    }

    [Theory]
    [InlineData("{shape:'ellipse', center:{x:0,y:0}, radius:100}", "radiusX and radiusY")]
    [InlineData("{shape:'ellipse', center:{x:0,y:0}, radiusX:100}", "both required")]
    [InlineData("{shape:'ellipse', radiusX:100, radiusY:50}", "'center'")]
    [InlineData("{shape:'ellipse', center:{x:0,y:0}, radiusX:0, radiusY:50}", "above zero")]
    [InlineData("{shape:'ellipse', center:{x:0,y:0}, radiusX:100, radiusY:0.1}", "short curve")]
    [InlineData("{shape:'ellipse', center:{x:0,y:0}, radiusX:100, radiusY:50, startAngleDeg:10}", "endAngleDeg or sweepDeg")]
    [InlineData("{shape:'ellipse', center:{x:0,y:0}, radiusX:100, radiusY:50, endAngleDeg:10}", "'startAngleDeg' is required")]
    [InlineData("{shape:'ellipse', center:{x:0,y:0}, radiusX:100, radiusY:50, startAngleDeg:10, endAngleDeg:10}", "same angle")]
    [InlineData("{shape:'ellipse', center:{x:0,y:0}, radiusX:100, radiusY:50, startAngleDeg:0, sweepDeg:400}", "more than 360")]
    [InlineData("{shape:'ellipse', start:{x:0,y:0}, through:{x:1,y:1}, end:{x:2,y:0}, radiusX:1, radiusY:1}", "three points")]
    [InlineData("{shape:'ellipse', center:{x:0,y:0,z:5}, radiusX:100, radiusY:50}", "has a z")]
    public void BadEllipses_AreRefusedWithTheReason(string json, string expected)
    {
        var shape = Shape(json);
        Assert.NotNull(shape.Error);
        Assert.Contains(expected, shape.Error);
        Assert.Empty(shape.Curves);
    }

    [Fact]
    public void EllipseLength_OfACircleIsItsCircumference() =>
        Assert.Equal(2 * Math.PI * 100, CurveShapePlanner.EllipseLength(100, 100, 0, 2 * Math.PI), 6);

    // ── copy_elements: translations ───────────────────────────────────────

    private static Dictionary<string, object?> Args(string json) =>
        JObject.Parse(json).Properties().ToDictionary(p => p.Name, p => (object?)p.Value);

    [Fact]
    public void Translations_ReadOneEntryPerCopy()
    {
        var request = CopyElementsMath.Parse(
            Args("{elementIds:[5], translations:[{deltaXmm:500}, {deltaXmm:1000, deltaYmm:-200}, {deltaRightMm:300, deltaUpMm:0}]}"), out var error);
        Assert.Null(error);
        Assert.Equal(3, request!.Translations.Count);
        Assert.Equal(1000, request.Translations[1].DeltaXMm);
        Assert.Equal(-200, request.Translations[1].DeltaYMm);
        Assert.Equal(300, request.Translations[2].DeltaRightMm);

        var second = request.WithTranslation(request.Translations[1]);
        Assert.Equal(1000, second.DeltaXMm);
        Assert.True(second.HasModelDelta);
        Assert.Empty(second.Translations);
        Assert.Equal(new List<long> { 5 }, second.ElementIds);
    }

    [Fact]
    public void Translations_AsAJsonString()
    {
        var request = CopyElementsMath.Parse(new Dictionary<string, object?>
        {
            ["elementIds"] = new long[] { 5 },
            ["translations"] = "[{\"deltaXmm\": 1}, {\"deltaYmm\": 2}]"
        }, out var error);
        Assert.Null(error);
        Assert.Equal(2, request!.Translations.Count);
    }

    [Fact]
    public void NoTranslations_KeepsTheSingleCopy()
    {
        var request = CopyElementsMath.Parse(Args("{elementIds:[5], deltaXmm:500}"), out var error);
        Assert.Null(error);
        Assert.Empty(request!.Translations);
    }

    [Theory]
    [InlineData("{elementIds:[5], deltaXmm:1, translations:[{deltaXmm:500}]}", "not both")]
    [InlineData("{elementIds:[5], translations:[{deltaXmm:1, deltaUpMm:2}]}", "mixes model axes")]
    [InlineData("{elementIds:[5], translations:[{}]}", "no displacement")]
    [InlineData("{elementIds:[5], translations:[{dx:1}]}", "unknown key")]
    [InlineData("{elementIds:[5], translations:[{deltaXmm:'abc'}]}", "finite number")]
    [InlineData("{elementIds:[5], translations:[5]}", "must be an object")]
    [InlineData("{elementIds:[5], translations:{deltaXmm:1}}", "JSON array")]
    [InlineData("{elementIds:[5, 5], translations:[{deltaXmm:1}]}", "translations")]
    public void BadTranslations_AreRefused(string json, string expected)
    {
        Assert.Null(CopyElementsMath.Parse(Args(json), out var error));
        Assert.Contains(expected, error);
    }

    [Fact]
    public void TooManyCopies_AreRefused()
    {
        var ids = string.Join(",", Enumerable.Range(1, 20));
        var moves = string.Join(",", Enumerable.Range(1, 300).Select(i => $"{{deltaXmm:{i}}}"));
        Assert.Null(CopyElementsMath.Parse(Args($"{{elementIds:[{ids}], translations:[{moves}]}}"), out var error));
        Assert.Contains("6000 copies", error);
    }

    [Fact]
    public void MoreThan500Translations_AreRefused()
    {
        var moves = string.Join(",", Enumerable.Range(1, 501).Select(i => $"{{deltaXmm:{i}}}"));
        Assert.Null(CopyElementsMath.Parse(Args($"{{elementIds:[1], translations:[{moves}]}}"), out var error));
        Assert.Contains("limit is 500", error);
    }

    // ── set_line_geometry: modes ──────────────────────────────────────────

    [Fact]
    public void ParseEdits_ReadsEveryMode()
    {
        var edits = LineShapePlanner.ParseEdits(JArray.Parse(
            "[{elementId:1,x1:0,y1:0,x2:10,y2:0}," +
            " {elementId:2,deltaXmm:100,deltaYmm:-50}," +
            " {elementId:3,center:{x:5,y:6},radius:125,startAngleDeg:0,endAngleDeg:180}," +
            " {elementId:4,radiusX:100,radiusY:50,rotationDeg:30}," +
            " {elementId:5,lineStyle:'Thin Lines'}]"), out var error)!;
        Assert.Null(error);
        Assert.Equal(LineEditMode.Endpoints, edits[0].Mode);
        Assert.Equal(LineEditMode.Translate, edits[1].Mode);
        Assert.Equal(-50, edits[1].DeltaY);
        Assert.Equal(LineEditMode.Conic, edits[2].Mode);
        Assert.Equal(5, edits[2].CenterX);
        Assert.Equal(125, edits[2].Radius);
        Assert.Equal(LineEditMode.Conic, edits[3].Mode);
        Assert.Equal(30, edits[3].RotationDeg);
        Assert.Null(edits[3].CenterX);
        Assert.Equal(LineEditMode.Style, edits[4].Mode);
        Assert.Equal("Thin Lines", edits[4].LineStyle);
    }

    [Fact]
    public void ParseEdits_StyleOnlyEntriesNeedAStyle()
    {
        Assert.Null(LineShapePlanner.ParseEdits(JArray.Parse("[{elementId:5}]"), out var error));
        Assert.Contains("nothing to change", error);
        Assert.NotNull(LineShapePlanner.ParseEdits(JArray.Parse("[{elementId:5}]"), out _, styleGiven: true));
    }

    [Theory]
    [InlineData("[{elementId:5,x1:0,y1:0,x2:1,y2:1,deltaXmm:5}]", "not a mix")]
    [InlineData("[{elementId:5,deltaXmm:5,radius:3}]", "not a mix")]
    [InlineData("[{elementId:5,radius:3,radiusX:4}]", "one or the other")]
    [InlineData("[{elementId:5,center:[1,2]}]", "'center' must be a point")]
    [InlineData("[{elementId:5,radius:'big'}]", "must be a number")]
    public void ParseEdits_RefusesMixedOrBadEntries(string json, string expected)
    {
        Assert.Null(LineShapePlanner.ParseEdits(JArray.Parse(json), out var error));
        Assert.Contains(expected, error);
    }

    private static LineGeometryEdit Edit(string json) => LineShapePlanner.ParseEdits(JArray.Parse("[" + json + "]"), out _)![0];

    private static ConicState Arc(double r, double start, double end, bool closed = false) =>
        new() { RadiusX = r, RadiusY = r, StartDeg = start, EndDeg = end, Closed = closed };

    [Fact]
    public void ResolveConic_KeepsWhatIsLeftOut()
    {
        var next = LineShapePlanner.ResolveConic(Arc(125, 0, 180), Edit("{elementId:1,radius:100}"), Short, out var error)!;
        Assert.Null(error);
        Assert.Equal(100, next.RadiusX);
        Assert.Equal(0, next.StartDeg);
        Assert.Equal(180, next.EndDeg);
        Assert.False(next.Closed);
    }

    [Fact]
    public void ResolveConic_EndBelowStartWrapsCounterClockwise()
    {
        var next = LineShapePlanner.ResolveConic(Arc(100, 0, 90), Edit("{elementId:1,startAngleDeg:270,endAngleDeg:90}"), Short, out _)!;
        Assert.Equal(270, next.StartDeg);
        Assert.Equal(450, next.EndDeg);
        Assert.Equal(180, next.SweepDeg);
    }

    [Fact]
    public void ResolveConic_ZeroTo360IsAWholeCircle()
    {
        var next = LineShapePlanner.ResolveConic(Arc(100, 0, 90), Edit("{elementId:1,startAngleDeg:0,endAngleDeg:360}"), Short, out _)!;
        Assert.True(next.Closed);
    }

    [Fact]
    public void ResolveConic_OpensAClosedCircleOnlyWithBothAngles()
    {
        Assert.Null(LineShapePlanner.ResolveConic(Arc(100, 0, 360, closed: true), Edit("{elementId:1,endAngleDeg:90}"), Short, out var error));
        Assert.Contains("closed", error);
        var open = LineShapePlanner.ResolveConic(Arc(100, 0, 360, closed: true), Edit("{elementId:1,startAngleDeg:0,endAngleDeg:90}"), Short, out _)!;
        Assert.False(open.Closed);
        Assert.Equal(90, open.SweepDeg);
    }

    [Fact]
    public void ResolveConic_ChangesAnEllipsesRadiiAndRotation()
    {
        var ellipse = new ConicState { IsEllipse = true, RadiusX = 100, RadiusY = 50, StartDeg = 0, EndDeg = 180 };
        var next = LineShapePlanner.ResolveConic(ellipse, Edit("{elementId:1,radiusY:25,rotationDeg:90}"), Short, out _)!;
        Assert.True(next.IsEllipse);
        Assert.Equal(100, next.RadiusX);
        Assert.Equal(25, next.RadiusY);
        Assert.Equal(90, next.RotationDeg);
        Assert.Equal(180, next.SweepDeg);
    }

    [Theory]
    [InlineData(false, "{elementId:1,radiusX:5}", "arc or circle")]
    [InlineData(true, "{elementId:1,radius:5}", "ellipse")]
    [InlineData(false, "{elementId:1,radius:0}", "above zero")]
    [InlineData(false, "{elementId:1,radius:0.5}", "short curve")]
    [InlineData(false, "{elementId:1,startAngleDeg:45,endAngleDeg:45}", "same angle")]
    [InlineData(false, "{elementId:1,startAngleDeg:0,endAngleDeg:0.0001}", "short curve")]
    public void ResolveConic_RefusesWhatRevitCannotHold(bool ellipse, string json, string expected)
    {
        var current = new ConicState { IsEllipse = ellipse, RadiusX = 100, RadiusY = ellipse ? 50 : 100, StartDeg = 0, EndDeg = 90 };
        Assert.Null(LineShapePlanner.ResolveConic(current, Edit(json), Short, out var error));
        Assert.Contains(expected, error);
    }

    [Theory]
    [InlineData(1, 0, 0)]
    [InlineData(0, 1, 90)]
    [InlineData(-1, 0, 180)]
    [InlineData(0, -1, 270)]
    public void AngleDeg_CountsCounterClockwiseFromTheFirstAxis(double u, double v, double expected) =>
        Assert.Equal(expected, LineShapePlanner.AngleDeg(u, v), 9);
}
