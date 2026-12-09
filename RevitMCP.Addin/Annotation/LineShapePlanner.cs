using Newtonsoft.Json.Linq;

namespace RevitMCP.Addin.Annotation;

/// <summary>What one entry of revit_set_line_geometry changes.</summary>
public static class LineEditMode
{
    /// <summary>New start and end points of a straight line.</summary>
    public const string Endpoints = "endpoints";
    /// <summary>Moves any curve (line, arc, ellipse, spline) by deltaXmm/deltaYmm/deltaZmm (#179).</summary>
    public const string Translate = "translate";
    /// <summary>Centre, radius or radii, rotation and angles of an arc, circle or ellipse; what is left out stays (#179).</summary>
    public const string Conic = "conic";
    /// <summary>Only the line style changes.</summary>
    public const string Style = "style";
}

/// <summary>
/// One line of revit_set_line_geometry, in mm. Endpoints for a straight line (a missing z keeps the line in its own plane),
/// a translation for any curve, or centre / radius / angles for an arc or ellipse (#179).
/// </summary>
public sealed class LineGeometryEdit
{
    public long ElementId { get; set; }
    public string Mode { get; set; } = LineEditMode.Endpoints;
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
    public double? Z1 { get; set; }
    public double? Z2 { get; set; }

    public double DeltaX { get; set; }
    public double DeltaY { get; set; }
    public double DeltaZ { get; set; }

    public double? CenterX { get; set; }
    public double? CenterY { get; set; }
    public double? CenterZ { get; set; }
    public double? Radius { get; set; }
    public double? RadiusX { get; set; }
    public double? RadiusY { get; set; }
    public double? RotationDeg { get; set; }
    public double? StartAngleDeg { get; set; }
    public double? EndAngleDeg { get; set; }

    /// <summary>This entry's line style; overrides the call's lineStyle.</summary>
    public string? LineStyle { get; set; }
}

/// <summary>
/// An arc, circle or ellipse in the frame of its sketch plane, in mm and degrees. Angles count counter-clockwise from the
/// plane's first axis (for an ellipse the start and end are parameter angles from its own x axis, whose direction is
/// <see cref="RotationDeg"/>). End is always above start; a closed curve runs 0 to 360.
/// </summary>
public sealed class ConicState
{
    public bool IsEllipse { get; set; }
    public double RadiusX { get; set; }
    public double RadiusY { get; set; }
    public double RotationDeg { get; set; }
    public double StartDeg { get; set; }
    public double EndDeg { get; set; }
    public bool Closed { get; set; }

    public double SweepDeg => EndDeg - StartDeg;

    public double LengthMm => IsEllipse
        ? CurveShapePlanner.EllipseLength(RadiusX, RadiusY, StartDeg * Math.PI / 180, EndDeg * Math.PI / 180)
        : RadiusX * SweepDeg * Math.PI / 180;
}

/// <summary>A rectangle in the view's plane: its corners in order around it, in mm.</summary>
public sealed class RectanglePlan
{
    public IReadOnlyList<(double X, double Y)> Corners { get; set; } = Array.Empty<(double, double)>();
    public double CenterX { get; set; }
    public double CenterY { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public double RotationDegrees { get; set; }
}

/// <summary>Argument validation and geometry of the line edit and rectangle tools (#140). Pure, unit tested.</summary>
public static class LineShapePlanner
{
    private static readonly string[] EndpointKeys = { "x1", "y1", "x2", "y2", "z1", "z2" };
    private static readonly string[] DeltaKeys = { "deltaXmm", "deltaYmm", "deltaZmm" };
    private static readonly string[] ConicKeys = { "center", "radius", "radiusX", "radiusY", "rotationDeg", "startAngleDeg", "endAngleDeg" };

    /// <summary>
    /// Reads the entries of revit_set_line_geometry; null with the reason when any is unusable. Each entry is one of
    /// {elementId, x1, y1, x2, y2, z1?, z2?} (a straight line), {elementId, deltaXmm?, deltaYmm?, deltaZmm?} (move any curve),
    /// {elementId, center?, radius? | radiusX?, radiusY?, rotationDeg?, startAngleDeg?, endAngleDeg?} (an arc or ellipse:
    /// what is left out stays) or {elementId} alone to change only the line style. Any entry may carry its own lineStyle.
    /// </summary>
    public static List<LineGeometryEdit>? ParseEdits(JArray? lines, out string? error, bool styleGiven = false)
    {
        error = null;
        if (lines == null || lines.Count == 0)
        {
            error = "Provide 'lines': a JSON array of {elementId, x1, y1, x2, y2} in millimetres (z1, z2 optional), " +
                    "{elementId, deltaXmm, deltaYmm} to move any curve, or {elementId, center, radius, startAngleDeg, endAngleDeg} for an arc.";
            return null;
        }

        var edits = new List<LineGeometryEdit>();
        var seen = new HashSet<long>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i] as JObject;
            var id = Number(line, "elementId");
            if (line == null || id == null)
            {
                error = $"Line {i + 1}: elementId is required (with x1, y1, x2 and y2, deltaXmm/deltaYmm, or center/radius/angles).";
                return null;
            }
            if (!seen.Add((long)id.Value))
            {
                error = $"Line {i + 1}: element {(long)id.Value} is listed twice.";
                return null;
            }

            var edit = new LineGeometryEdit { ElementId = (long)id.Value };
            var style = line["lineStyle"]?.Type == JTokenType.String ? line["lineStyle"]!.Value<string>() : null;
            edit.LineStyle = string.IsNullOrWhiteSpace(style) ? null : style!.Trim();

            var hasEndpoints = EndpointKeys.Any(k => Present(line, k));
            var hasDelta = DeltaKeys.Any(k => Present(line, k));
            var hasConic = ConicKeys.Any(k => Present(line, k));
            if ((hasEndpoints ? 1 : 0) + (hasDelta ? 1 : 0) + (hasConic ? 1 : 0) > 1)
            {
                error = $"Line {i + 1}: give endpoints (x1, y1, x2, y2), a move (deltaXmm, deltaYmm, deltaZmm) or arc/ellipse values " +
                        "(center, radius, radiusX, radiusY, rotationDeg, startAngleDeg, endAngleDeg), not a mix.";
                return null;
            }

            var bad = (hasEndpoints ? EndpointKeys : hasDelta ? DeltaKeys : ConicKeys)
                .FirstOrDefault(k => k != "center" && Present(line, k) && Number(line, k) == null);
            if (bad != null)
            {
                error = $"Line {i + 1}: '{bad}' must be a number.";
                return null;
            }

            if (hasEndpoints)
            {
                var x1 = Number(line, "x1");
                var y1 = Number(line, "y1");
                var x2 = Number(line, "x2");
                var y2 = Number(line, "y2");
                if (x1 == null || y1 == null || x2 == null || y2 == null)
                {
                    error = $"Line {i + 1}: elementId, x1, y1, x2 and y2 are all required.";
                    return null;
                }
                edit.Mode = LineEditMode.Endpoints;
                edit.X1 = x1.Value;
                edit.Y1 = y1.Value;
                edit.X2 = x2.Value;
                edit.Y2 = y2.Value;
                edit.Z1 = Number(line, "z1");
                edit.Z2 = Number(line, "z2");
            }
            else if (hasDelta)
            {
                edit.Mode = LineEditMode.Translate;
                edit.DeltaX = Number(line, "deltaXmm") ?? 0;
                edit.DeltaY = Number(line, "deltaYmm") ?? 0;
                edit.DeltaZ = Number(line, "deltaZmm") ?? 0;
            }
            else if (hasConic)
            {
                edit.Mode = LineEditMode.Conic;
                if (Present(line, "center"))
                {
                    if (line["center"] is not JObject c || Number(c, "x") == null || Number(c, "y") == null ||
                        (Present(c, "z") && Number(c, "z") == null))
                    {
                        error = $"Line {i + 1}: 'center' must be a point {{x, y}} (z optional) in mm.";
                        return null;
                    }
                    edit.CenterX = Number(c, "x");
                    edit.CenterY = Number(c, "y");
                    edit.CenterZ = Number(c, "z");
                }
                edit.Radius = Number(line, "radius");
                edit.RadiusX = Number(line, "radiusX");
                edit.RadiusY = Number(line, "radiusY");
                edit.RotationDeg = Number(line, "rotationDeg");
                edit.StartAngleDeg = Number(line, "startAngleDeg");
                edit.EndAngleDeg = Number(line, "endAngleDeg");
                if (edit.Radius != null && (edit.RadiusX != null || edit.RadiusY != null))
                {
                    error = $"Line {i + 1}: 'radius' is for arcs and circles, radiusX/radiusY for ellipses. Give one or the other.";
                    return null;
                }
            }
            else if (edit.LineStyle != null || styleGiven)
            {
                edit.Mode = LineEditMode.Style;
            }
            else
            {
                error = $"Line {i + 1}: nothing to change. Give x1, y1, x2, y2; deltaXmm/deltaYmm; center/radius/angles; or a lineStyle.";
                return null;
            }
            edits.Add(edit);
        }
        return edits;
    }

    /// <summary>
    /// The arc or ellipse after an edit: what the edit gives replaces the current value, the rest stays. Null with the
    /// reason when the result is not a curve Revit can hold (a radius at or below zero or under the short curve tolerance,
    /// a zero sweep, one angle for a closed curve).
    /// </summary>
    public static ConicState? ResolveConic(ConicState current, LineGeometryEdit edit, double shortMm, out string? error)
    {
        error = null;
        if (!current.IsEllipse && (edit.RadiusX != null || edit.RadiusY != null || edit.RotationDeg != null))
        {
            error = "This is an arc or circle: give radius, not radiusX, radiusY or rotationDeg.";
            return null;
        }
        if (current.IsEllipse && edit.Radius != null)
        {
            error = "This is an ellipse: give radiusX and radiusY, not radius.";
            return null;
        }

        var next = new ConicState
        {
            IsEllipse = current.IsEllipse,
            RadiusX = current.IsEllipse ? edit.RadiusX ?? current.RadiusX : edit.Radius ?? current.RadiusX,
            RadiusY = current.IsEllipse ? edit.RadiusY ?? current.RadiusY : edit.Radius ?? current.RadiusY,
            RotationDeg = edit.RotationDeg ?? current.RotationDeg
        };
        foreach (var (r, what) in new[] { (next.RadiusX, current.IsEllipse ? "radiusX" : "radius"), (next.RadiusY, "radiusY") })
        {
            if (r <= 0) { error = $"{what} must be above zero (got {r:0.###} mm)."; return null; }
            if (r < shortMm) { error = $"{what} {r:0.###} mm is below Revit's short curve tolerance ({shortMm:0.###} mm)."; return null; }
        }

        if (edit.StartAngleDeg == null && edit.EndAngleDeg == null)
        {
            next.StartDeg = current.StartDeg;
            next.EndDeg = current.EndDeg;
            next.Closed = current.Closed;
        }
        else
        {
            if (current.Closed && (edit.StartAngleDeg == null || edit.EndAngleDeg == null))
            {
                error = "This curve is closed (a whole circle or ellipse): it has no start or end to keep. Give both startAngleDeg and endAngleDeg to open it.";
                return null;
            }
            var start = edit.StartAngleDeg ?? current.StartDeg;
            var end = edit.EndAngleDeg ?? current.EndDeg;
            var d = end - start;
            double sweep;
            if (Math.Abs(Math.Abs(d) - 360) < 1e-9) sweep = 360;
            else
            {
                sweep = ((d % 360) + 360) % 360;
                if (sweep < 1e-6)
                {
                    error = $"startAngleDeg {start:0.###} and endAngleDeg {end:0.###} are the same angle: the sweep is 0.";
                    return null;
                }
            }
            next.StartDeg = start;
            next.EndDeg = start + sweep;
            next.Closed = Math.Abs(sweep - 360) < 1e-9;
        }

        if (!next.Closed && next.LengthMm < shortMm)
        {
            error = $"The curve would be {next.LengthMm:0.###} mm long, below Revit's short curve tolerance ({shortMm:0.###} mm).";
            return null;
        }
        return next;
    }

    /// <summary>
    /// An angle in degrees in [0, 360) from the plane axes' components of a direction; used to read a curve's start and end.
    /// </summary>
    public static double AngleDeg(double alongU, double alongV)
    {
        var a = Math.Atan2(alongV, alongU) * 180 / Math.PI;
        return a < 0 ? a + 360 : a;
    }

    /// <summary>
    /// A rectangle from {minX, minY, maxX, maxY} or from a centre, width, height and rotation; null with the reason
    /// when neither form is complete, both are given, or the rectangle has no size.
    /// </summary>
    public static RectanglePlan? PlanRectangle(
        double? minX, double? minY, double? maxX, double? maxY,
        double? centerX, double? centerY, double? width, double? height, double rotationDegrees,
        out string? error)
    {
        error = null;
        var anyBox = minX != null || minY != null || maxX != null || maxY != null;
        var anyCenter = centerX != null || centerY != null || width != null || height != null;
        if (anyBox && anyCenter)
        {
            error = "Give either minX, minY, maxX, maxY or center, width, height, not both.";
            return null;
        }

        double cx, cy, w, h;
        if (anyBox)
        {
            if (minX == null || minY == null || maxX == null || maxY == null)
            {
                error = "minX, minY, maxX and maxY are all required.";
                return null;
            }
            if (rotationDegrees != 0)
            {
                error = "rotationDeg needs center, width and height: a min/max box is not rotated.";
                return null;
            }
            w = maxX.Value - minX.Value;
            h = maxY.Value - minY.Value;
            cx = (minX.Value + maxX.Value) / 2;
            cy = (minY.Value + maxY.Value) / 2;
        }
        else if (anyCenter)
        {
            if (centerX == null || centerY == null || width == null || height == null)
            {
                error = "center {x, y}, width and height are all required.";
                return null;
            }
            cx = centerX.Value;
            cy = centerY.Value;
            w = width.Value;
            h = height.Value;
        }
        else
        {
            error = "Give minX, minY, maxX, maxY, or center, width, height (optional rotationDeg).";
            return null;
        }

        if (w <= 0 || h <= 0)
        {
            error = $"The rectangle has no size ({w:0.###} x {h:0.###} mm): width and height must be above zero, and max above min.";
            return null;
        }

        var radians = rotationDegrees * Math.PI / 180.0;
        var cos = Math.Cos(radians);
        var sin = Math.Sin(radians);
        (double, double) Corner(double u, double v) => (cx + u * cos - v * sin, cy + u * sin + v * cos);
        return new RectanglePlan
        {
            Corners = new[] { Corner(-w / 2, -h / 2), Corner(w / 2, -h / 2), Corner(w / 2, h / 2), Corner(-w / 2, h / 2) },
            CenterX = cx,
            CenterY = cy,
            Width = w,
            Height = h,
            RotationDegrees = rotationDegrees
        };
    }

    private static bool Present(JObject token, string key) => token[key] != null && token[key]!.Type != JTokenType.Null;

    private static double? Number(JObject? token, string key)
    {
        var value = token?[key];
        if (value == null || value.Type == JTokenType.Null) return null;
        try { return value.Value<double>(); }
        catch (Exception) { return null; }
    }
}
