using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Annotation;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.Placement;
using RevitMCP.Addin.Transactions;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools;

/// <summary>Changes existing detail and model lines in place; their element ids stay (#140).</summary>
public class SetLineGeometryTool : IRevitMcpTool
{
    private const double FeetToMm = 304.8;
    private const double PlaneToleranceFt = 1.0 / FeetToMm;

    public string Name => "revit_set_line_geometry";
    public string Description =>
        "Changes existing detail and model curves in place; element ids, tags and dimensions stay. lines = [...] in mm, one " +
        "entry per element: {elementId, x1, y1, x2, y2, z1?, z2?} sets a straight line's endpoints (a missing z keeps the " +
        "point on the line's own sketch plane); {elementId, deltaXmm, deltaYmm, deltaZmm?} moves any curve, arcs and " +
        "ellipses included, without dragging joined neighbours; {elementId, center?, radius?, startAngleDeg?, endAngleDeg?} " +
        "edits an arc or circle and {elementId, center?, radiusX?, radiusY?, rotationDeg?, startAngleDeg?, endAngleDeg?} an " +
        "ellipse, keeping what is left out (angles counter-clockwise from the sketch plane's x axis; an ellipse's start and " +
        "end are parameter angles from its own x axis); {elementId} alone with a lineStyle changes only the style. Each " +
        "result has the curve's geometry before and after. Optional lineStyle for all, or per entry. Points off the plane, " +
        "pinned curves and missing ids are skipped per entry with the reason. Requires approval (Direct Edit allowed). " +
        "One transaction, one undo.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Elements;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (target == null) return Task.FromResult(documentFailure!);
        var doc = target.Document;

        var lineStyleName = ToolArguments.GetString(request.Arguments, "lineStyle");
        request.Arguments.TryGetValue("lines", out var rawLines);
        var parsed = rawLines as JArray ?? (rawLines is string s ? ToolArguments.TryParseJArray(s) : null);
        var edits = LineShapePlanner.ParseEdits(parsed, out var parseError, !string.IsNullOrWhiteSpace(lineStyleName));
        if (edits == null) return Task.FromResult(Fail(request, parseError!));

        var shortCurve = doc.Application.ShortCurveTolerance;
        var warnings = new List<string>();
        var results = new List<object>();
        var updated = 0;
        var missingStyles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var (txSuccess, diagnostics) = RevitTransactionRunner.Run(doc, "Revit MCP - Set Line Geometry", () =>
        {
            foreach (var edit in edits)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var curve = doc.GetElement(new ElementId(edit.ElementId)) as CurveElement;
                string? skip = null;
                Curve? newCurve = null;
                object? before = null;
                if (curve == null) skip = "not a detail or model curve";
                else if (curve.Pinned) skip = "pinned";
                else
                {
                    var plane = curve.SketchPlane?.GetPlane();
                    var old = curve.GeometryCurve;
                    before = Describe(old, plane);
                    newCurve = edit.Mode switch
                    {
                        LineEditMode.Endpoints => Endpoints(edit, old, plane, shortCurve, out skip),
                        LineEditMode.Translate => Translate(edit, old, plane, out skip),
                        LineEditMode.Conic => Conic(edit, old, plane, shortCurve, out skip),
                        _ => null
                    };
                }

                if (skip != null || curve == null || (newCurve == null && edit.Mode != LineEditMode.Style))
                {
                    results.Add(new { elementId = edit.ElementId, status = "skipped", reason = skip ?? "nothing to change", before });
                    continue;
                }

                try
                {
                    // overrideJoins: a curve joined to its neighbours would otherwise pull them along or refuse.
                    if (newCurve != null) curve.SetGeometryCurve(newCurve, true);
                    var styleName = edit.LineStyle ?? (string.IsNullOrWhiteSpace(lineStyleName) ? null : lineStyleName);
                    string? styleApplied = null;
                    if (styleName != null)
                    {
                        var styleId = CreateLinesTool.FindLineStyleId(doc, curve, styleName);
                        if (styleId != null && styleId != ElementId.InvalidElementId && doc.GetElement(styleId) is GraphicsStyle style)
                        {
                            curve.LineStyle = style;
                            styleApplied = style.Name;
                        }
                        else if (missingStyles.Add(styleName))
                            warnings.Add($"Line style '{styleName}' not found: those curves keep their style.");
                    }
                    if (newCurve == null && styleApplied == null)
                    {
                        results.Add(new { elementId = edit.ElementId, status = "skipped", reason = $"line style '{styleName}' not found", before });
                        continue;
                    }
                    updated++;
                    results.Add(new
                    {
                        elementId = edit.ElementId,
                        status = "updated",
                        mode = edit.Mode,
                        before,
                        after = Describe(curve.GeometryCurve, curve.SketchPlane?.GetPlane()),
                        lineStyle = styleApplied ?? curve.LineStyle?.Name
                    });
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    results.Add(new { elementId = edit.ElementId, status = "skipped", reason = $"Revit refused it: {ex.Message}", before });
                }
            }
        });
        sw.Stop();

        if (!txSuccess)
            return Task.FromResult(new McpToolResult
            {
                RequestId = request.RequestId,
                Success = false,
                Message = diagnostics.OriginalError ?? "Transaction failed: no curves were changed.",
                Data = new { transactionDiagnostics = diagnostics },
                DurationMs = sw.ElapsedMilliseconds
            });

        return Task.FromResult(new McpToolResult
        {
            RequestId = request.RequestId,
            Success = updated > 0,
            Message = $"Changed {updated} of {edits.Count} curve(s).",
            Data = new { updated, skipped = edits.Count - updated, lines = results },
            Warnings = warnings,
            DurationMs = sw.ElapsedMilliseconds
        });
    }

    private static Curve? Endpoints(LineGeometryEdit edit, Curve old, Plane? plane, double shortCurve, out string? skip)
    {
        skip = null;
        if (old is not Line oldLine)
        {
            skip = $"this is {KindOf(old)}, not a straight line: give deltaXmm/deltaYmm to move it" +
                   (old is Arc or Ellipse ? ", or center, radius/radiusX/radiusY and startAngleDeg/endAngleDeg to reshape it" : string.Empty);
            return null;
        }
        var start = OnPlane(edit.X1, edit.Y1, edit.Z1, oldLine.GetEndPoint(0), plane);
        var end = OnPlane(edit.X2, edit.Y2, edit.Z2, oldLine.GetEndPoint(1), plane);
        if (start.DistanceTo(end) < shortCurve) { skip = "too short (below Revit's short curve tolerance)"; return null; }
        if (plane != null && (OffPlane(start, plane) > PlaneToleranceFt || OffPlane(end, plane) > PlaneToleranceFt))
        {
            skip = "a point is off the line's sketch plane; pass z1 and z2 on the plane, or redraw the line";
            return null;
        }
        return Line.CreateBound(start, end);
    }

    private static Curve? Translate(LineGeometryEdit edit, Curve old, Plane? plane, out string? skip)
    {
        skip = null;
        var delta = new XYZ(edit.DeltaX / FeetToMm, edit.DeltaY / FeetToMm, edit.DeltaZ / FeetToMm);
        if (delta.GetLength() < 1e-9) { skip = "the move is zero"; return null; }
        if (plane != null && Math.Abs(plane.Normal.DotProduct(delta)) > PlaneToleranceFt)
        {
            skip = $"the move leaves the curve's sketch plane by {Math.Abs(plane.Normal.DotProduct(delta)) * FeetToMm:0.#} mm; move it within its plane";
            return null;
        }
        return old.CreateTransformed(Transform.CreateTranslation(delta));
    }

    private static Curve? Conic(LineGeometryEdit edit, Curve old, Plane? plane, double shortCurve, out string? skip)
    {
        skip = null;
        if (old is not (Arc or Ellipse))
        {
            skip = $"this is {KindOf(old)}: center, radius and angles apply to arcs, circles and ellipses" +
                   (old is Line ? "; give x1, y1, x2, y2 or deltaXmm/deltaYmm" : "; give deltaXmm/deltaYmm to move it");
            return null;
        }
        var frame = Frame(old, plane);
        var current = Read(old, frame);
        var next = LineShapePlanner.ResolveConic(current, edit, shortCurve * FeetToMm, out var error);
        if (next == null) { skip = error; return null; }

        var oldCenter = old is Arc a ? a.Center : ((Ellipse)old).Center;
        var center = edit.CenterX != null
            ? OnPlane(edit.CenterX.Value, edit.CenterY!.Value, edit.CenterZ, oldCenter, plane)
            : oldCenter;
        if (plane != null && OffPlane(center, plane) > PlaneToleranceFt)
        {
            skip = "the centre is off the curve's sketch plane; pass center.z on the plane, or redraw the curve";
            return null;
        }

        // Revit takes start in [0, 2pi) and end above it.
        var startDeg = next.Closed ? 0 : ((next.StartDeg % 360) + 360) % 360;
        var t0 = startDeg * Math.PI / 180;
        var t1 = (startDeg + (next.Closed ? 360 : next.SweepDeg)) * Math.PI / 180;
        if (!next.IsEllipse)
            return Arc.Create(center, next.RadiusX / FeetToMm, t0, t1, frame.U, frame.V);

        var rot = next.RotationDeg * Math.PI / 180;
        var xAxis = (frame.U * Math.Cos(rot) + frame.V * Math.Sin(rot)).Normalize();
        var yAxis = frame.N.CrossProduct(xAxis).Normalize();
        return Ellipse.CreateCurve(center, next.RadiusX / FeetToMm, next.RadiusY / FeetToMm, xAxis, yAxis, t0, t1);
    }

    /// <summary>The right-handed frame angles are read in: the sketch plane's axes, else the curve's own.</summary>
    private readonly struct PlaneFrame
    {
        public PlaneFrame(XYZ u, XYZ v) { U = u; V = v; N = u.CrossProduct(v).Normalize(); }
        public XYZ U { get; }
        public XYZ V { get; }
        public XYZ N { get; }
    }

    private static PlaneFrame Frame(Curve curve, Plane? plane)
    {
        var (normal, xDir) = curve switch
        {
            Arc a => (a.Normal, a.XDirection),
            Ellipse e => (e.Normal, e.XDirection),
            _ => (XYZ.BasisZ, XYZ.BasisX)
        };
        if (plane != null && Math.Abs(plane.Normal.DotProduct(normal)) > 1 - 1e-6)
            return new PlaneFrame(plane.XVec.Normalize(), plane.YVec.Normalize());
        var u = xDir.Normalize();
        return new PlaneFrame(u, normal.CrossProduct(u).Normalize());
    }

    /// <summary>An arc or ellipse as centre-free values in <paramref name="f"/>: radii, rotation and angles with end above start.</summary>
    private static ConicState Read(Curve curve, PlaneFrame f)
    {
        double Ang(XYZ d) => LineShapePlanner.AngleDeg(d.DotProduct(f.U), d.DotProduct(f.V));
        if (curve is Arc arc)
        {
            var closed = !arc.IsBound || Math.Abs(Math.Abs(arc.GetEndParameter(1) - arc.GetEndParameter(0)) - 2 * Math.PI) < 1e-9;
            var state = new ConicState { RadiusX = arc.Radius * FeetToMm, RadiusY = arc.Radius * FeetToMm, Closed = closed, StartDeg = 0, EndDeg = 360 };
            if (closed) return state;
            var p0 = arc.GetEndPoint(0) - arc.Center;
            var p1 = arc.GetEndPoint(1) - arc.Center;
            // Revit runs an arc counter-clockwise about its own normal; about the opposite normal it runs from end to start.
            if (arc.Normal.DotProduct(f.N) < 0) (p0, p1) = (p1, p0);
            state.StartDeg = Ang(p0);
            state.EndDeg = Ang(p1);
            if (state.EndDeg <= state.StartDeg) state.EndDeg += 360;
            return state;
        }

        var e = (Ellipse)curve;
        var t0 = e.IsBound ? e.GetEndParameter(0) : 0;
        var t1 = e.IsBound ? e.GetEndParameter(1) : 2 * Math.PI;
        // A left-handed ellipse (its y axis against the frame) runs the other way: parameter t there is -t here.
        if (e.XDirection.CrossProduct(e.YDirection).DotProduct(f.N) < 0) (t0, t1) = (-t1, -t0);
        var sweep = (t1 - t0) * 180 / Math.PI;
        var start = t0 * 180 / Math.PI;
        start = ((start % 360) + 360) % 360;
        var closedEllipse = !e.IsBound || Math.Abs(sweep - 360) < 1e-6;
        return new ConicState
        {
            IsEllipse = true,
            RadiusX = e.RadiusX * FeetToMm,
            RadiusY = e.RadiusY * FeetToMm,
            RotationDeg = Ang(e.XDirection),
            Closed = closedEllipse,
            StartDeg = closedEllipse ? 0 : start,
            EndDeg = closedEllipse ? 360 : start + sweep
        };
    }

    /// <summary>A curve's geometry in mm for the result: endpoints, and for an arc or ellipse its centre, radii and angles.</summary>
    private static object Describe(Curve curve, Plane? plane)
    {
        object? Pt(XYZ? p) => p == null ? null : Mm(p);
        XYZ? End(int i) { try { return curve.IsBound ? curve.GetEndPoint(i) : null; } catch { return null; } }
        double? length = null;
        try { length = Math.Round(curve.Length * FeetToMm, 1); } catch { }
        if (curve is Arc or Ellipse)
        {
            var state = Read(curve, Frame(curve, plane));
            return new
            {
                kind = state.IsEllipse ? "ellipse" : state.Closed ? "circle" : "arc",
                center = Mm(curve is Arc a ? a.Center : ((Ellipse)curve).Center),
                radiusMm = state.IsEllipse ? (double?)null : Math.Round(state.RadiusX, 2),
                radiusXMm = state.IsEllipse ? Math.Round(state.RadiusX, 2) : (double?)null,
                radiusYMm = state.IsEllipse ? Math.Round(state.RadiusY, 2) : (double?)null,
                rotationDeg = state.IsEllipse ? Math.Round(state.RotationDeg, 3) : (double?)null,
                startAngleDeg = Math.Round(state.StartDeg, 3),
                endAngleDeg = Math.Round(state.EndDeg, 3),
                closed = state.Closed,
                start = state.Closed ? null : Pt(End(0)),
                end = state.Closed ? null : Pt(End(1)),
                lengthMm = length
            };
        }
        return new { kind = KindOf(curve), start = Pt(End(0)), end = Pt(End(1)), lengthMm = length };
    }

    private static string KindOf(Curve curve) => curve switch
    {
        Line => "line",
        Arc => "arc",
        Ellipse => "ellipse",
        NurbSpline or HermiteSpline => "spline",
        _ => curve.GetType().Name
    };

    /// <summary>The new point: its z as given, else on a non-vertical plane through x and y, else the old point's z.</summary>
    private static XYZ OnPlane(double xMm, double yMm, double? zMm, XYZ old, Plane? plane)
    {
        var x = xMm / FeetToMm;
        var y = yMm / FeetToMm;
        if (zMm != null) return new XYZ(x, y, zMm.Value / FeetToMm);
        if (plane != null && Math.Abs(plane.Normal.Z) > 1e-6)
        {
            var d = plane.Normal.DotProduct(plane.Origin);
            return new XYZ(x, y, (d - plane.Normal.X * x - plane.Normal.Y * y) / plane.Normal.Z);
        }
        return new XYZ(x, y, old.Z);
    }

    private static double OffPlane(XYZ point, Plane plane) =>
        Math.Abs(plane.Normal.DotProduct(point - plane.Origin));

    private static object Mm(XYZ p) => new
    {
        x = Math.Round(p.X * FeetToMm, 1),
        y = Math.Round(p.Y * FeetToMm, 1),
        z = Math.Round(p.Z * FeetToMm, 1)
    };

    private static McpToolResult Fail(McpToolRequest r, string msg) =>
        new() { RequestId = r.RequestId, Success = false, Message = msg };
}

/// <summary>Draws one rectangle as four detail lines in one call, optionally with centred text and as a group (#140).</summary>
public class CreateRectangleTool : IRevitMcpTool
{
    public string Name => "revit_create_rectangle";
    public string Description =>
        "Draws one rectangle as 4 detail lines in a view (viewId, default active). Give minX, minY, maxX, maxY, or center " +
        "{x, y}, width, height and optional rotationDeg, in mm. In a plan, drafting view or sheet these are model (sheet) " +
        "x and y; in a section or elevation they run along the view's right and up directions. Optional lineStyle, text " +
        "centred in it (textTypeId, default the document's text type) and asGroup=true for a detail group, so later moves " +
        "and deletes are one element. Returns the line ids, text id and group id. Requires approval (Direct Edit allowed). " +
        "One transaction, one undo.";
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Elements;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (target == null) return Task.FromResult(documentFailure!);
        var doc = target.Document;
        var uidoc = ToolDocument.UiDocumentOf(uiapp, target);
        var args = request.Arguments;

        var plan = PlanFrom(args, out var planError);
        if (plan == null) return Task.FromResult(Fail(request, planError!));

        var (view, viewError) = PlacementHelpers.ResolveGraphicalView(uidoc, doc, ToolArguments.GetLong(args, "viewId"));
        if (view == null) return Task.FromResult(Fail(request, viewError!));
        if (view is View3D) return Task.FromResult(Fail(request, $"View '{view.Name}' is a 3D view: detail lines cannot be drawn in it."));

        var frame = new ViewPlaneFrame(view);
        var lineStyleName = ToolArguments.GetString(args, "lineStyle");
        var text = ToolArguments.GetString(args, "text");
        var textTypeId = ToolArguments.GetLong(args, "textTypeId");
        var asGroup = ToolArguments.GetBool(args, "asGroup");

        var warnings = new List<string>();
        var lineIds = new List<long>();
        long? textId = null;
        long? groupId = null;

        var (txSuccess, diagnostics) = RevitTransactionRunner.Run(doc, "Revit MCP - Create Rectangle", () =>
        {
            var corners = plan.Corners.Select(c => frame.ToModel(c.X, c.Y)).ToList();
            var created = new List<ElementId>();
            GraphicsStyle? style = null;
            for (var i = 0; i < corners.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var curve = doc.Create.NewDetailCurve(view, Line.CreateBound(corners[i], corners[(i + 1) % corners.Count]));
                if (!string.IsNullOrWhiteSpace(lineStyleName))
                {
                    if (style == null && i == 0)
                    {
                        var styleId = CreateLinesTool.FindLineStyleId(doc, curve, lineStyleName);
                        style = styleId == null ? null : doc.GetElement(styleId) as GraphicsStyle;
                        if (style == null) warnings.Add($"Line style '{lineStyleName}' not found: the lines keep the default style.");
                    }
                    if (style != null) curve.LineStyle = style;
                }
                created.Add(curve.Id);
                lineIds.Add(curve.Id.Value);
            }

            if (!string.IsNullOrEmpty(text))
            {
                var typeId = textTypeId > 0 ? new ElementId(textTypeId) : doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
                var options = new TextNoteOptions(typeId)
                {
                    HorizontalAlignment = HorizontalTextAlignment.Center,
                    VerticalAlignment = VerticalTextAlignment.Middle,
                    Rotation = plan.RotationDegrees * Math.PI / 180.0
                };
                var note = TextNote.Create(doc, view.Id, frame.ToModel(plan.CenterX, plan.CenterY), text, options);
                created.Add(note.Id);
                textId = note.Id.Value;
            }

            if (asGroup)
            {
                try { groupId = doc.Create.NewGroup(created).Id.Value; }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    warnings.Add($"The elements were not grouped: {ex.Message}");
                }
            }
        });
        sw.Stop();

        if (!txSuccess)
            return Task.FromResult(new McpToolResult
            {
                RequestId = request.RequestId,
                Success = false,
                Message = diagnostics.OriginalError ?? "Transaction failed: nothing was drawn.",
                Data = new { transactionDiagnostics = diagnostics },
                DurationMs = sw.ElapsedMilliseconds
            });

        return Task.FromResult(new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = $"Drew a {plan.Width:0.#} x {plan.Height:0.#} mm rectangle in view '{view.Name}'.",
            Data = new
            {
                viewId = view.Id.Value,
                viewName = view.Name,
                coordinateFrame = frame.Name,
                lineIds,
                textId,
                groupId,
                center = new { x = Math.Round(plan.CenterX, 1), y = Math.Round(plan.CenterY, 1) },
                widthMm = Math.Round(plan.Width, 1),
                heightMm = Math.Round(plan.Height, 1),
                rotationDeg = plan.RotationDegrees,
                corners = plan.Corners.Select(c => new { x = Math.Round(c.X, 1), y = Math.Round(c.Y, 1) }).ToList()
            },
            Warnings = warnings,
            DurationMs = sw.ElapsedMilliseconds
        });
    }

    private static RectanglePlan? PlanFrom(Dictionary<string, object?> args, out string? error)
    {
        double? Optional(string key) =>
            args.TryGetValue(key, out var v) && v != null && !(v is JValue { Type: JTokenType.Null }) && !(v is string { Length: 0 })
                ? ToolArguments.GetDouble(args, key)
                : null;

        args.TryGetValue("center", out var rawCenter);
        var center = rawCenter as JObject ?? (rawCenter is string s ? ToolArguments.TryParseJObject(s) : null);
        return LineShapePlanner.PlanRectangle(
            Optional("minX"), Optional("minY"), Optional("maxX"), Optional("maxY"),
            center?["x"]?.Value<double?>(), center?["y"]?.Value<double?>(), Optional("width"), Optional("height"),
            ToolArguments.GetDouble(args, "rotationDeg"),
            out error);
    }

    private static McpToolResult Fail(McpToolRequest r, string msg) =>
        new() { RequestId = r.RequestId, Success = false, Message = msg };
}
