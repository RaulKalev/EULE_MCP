using System.Globalization;
using Autodesk.Revit.DB;

namespace RevitMCP.Addin.Documentation.Viewports;

/// <summary>
/// Finds viewports and viewport types and works out where a viewport has to go to line up with another one
/// (revit_set_viewports, revit_place_views_on_sheets). Sheet coordinates are feet inside, mm at the edges.
/// </summary>
internal static class ViewportService
{
    public const double MmPerFoot = 304.8;

    /// <summary>A viewport by its id, or the one viewport that shows the view with that id.</summary>
    public static Viewport? Find(Document doc, long id, out string? problem)
    {
        problem = null;
        var element = doc.GetElement(new ElementId(id));
        if (element is Viewport viewport)
        {
            if (viewport.SheetId == ElementId.InvalidElementId)
            {
                problem = $"viewport {id} is not on a sheet.";
                return null;
            }
            return viewport;
        }
        if (element is ViewSchedule)
        {
            problem = $"{id} is a schedule; schedules on sheets are not viewports (revit_place_schedule_on_sheet moves them).";
            return null;
        }
        if (element is View view)
        {
            var found = new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>()
                .Where(vp => vp.ViewId == view.Id && vp.SheetId != ElementId.InvalidElementId).ToList();
            if (found.Count == 1) return found[0];
            problem = found.Count == 0
                ? $"view '{view.Name}' ({id}) is not placed on a sheet."
                : $"view '{view.Name}' ({id}) is on {found.Count} sheets; use the viewport id (revit_get_sheet_viewports).";
            return null;
        }
        problem = element == null ? $"no element {id} in '{doc.Title}'." : $"{id} is a {element.GetType().Name}, not a viewport or a placed view.";
        return null;
    }

    public static List<ElementType> Types(Document doc) =>
        new FilteredElementCollector(doc).OfClass(typeof(ElementType)).Cast<ElementType>()
            .Where(t => IsViewportType(t)).OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private static bool IsViewportType(ElementType type)
    {
        try
        {
            // Viewport types are the "Viewport" system family; FamilyName is localised, so the type's own
            // VIEWPORT_ATTR_* parameters decide.
            return string.Equals(type.FamilyName, "Viewport", StringComparison.OrdinalIgnoreCase) ||
                   type.get_Parameter(BuiltInParameter.VIEWPORT_ATTR_SHOW_LABEL) != null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>A viewport type by name or id among the types valid for <paramref name="viewport"/> (or all viewport types).</summary>
    public static ElementType? FindType(Document doc, string reference, Viewport? viewport, out string? problem)
    {
        problem = null;
        var types = Types(doc);
        if (viewport != null)
        {
            try
            {
                var valid = new HashSet<long>(viewport.GetValidTypes().Select(i => i.Value));
                if (valid.Count > 0) types = types.Where(t => valid.Contains(t.Id.Value)).ToList();
            }
            catch (Exception)
            {
                // Keep every viewport type.
            }
        }
        var text = reference.Trim();
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        {
            var byId = types.FirstOrDefault(t => t.Id.Value == id);
            if (byId != null) return byId;
        }
        var byName = types.Where(t => string.Equals(t.Name, text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byName.Count == 1) return byName[0];
        problem = byName.Count > 1
            ? $"viewport type '{text}' matches {byName.Count} types; use the id (revit_list_viewport_types)."
            : $"no viewport type '{text}'. Types: {string.Join(", ", types.Take(15).Select(t => $"'{t.Name}'"))}{(types.Count > 15 ? ", …" : string.Empty)}.";
        return null;
    }

    public static (double X, double Y) CenterMm(Viewport viewport)
    {
        var c = viewport.GetBoxCenter();
        return (c.X * MmPerFoot, c.Y * MmPerFoot);
    }

    public static XYZ ToSheet((double X, double Y) mm) => new(mm.X / MmPerFoot, mm.Y / MmPerFoot, 0);

    public static object Mm((double X, double Y) point) => new { xMm = Math.Round(point.X, 1), yMm = Math.Round(point.Y, 1) };

    /// <summary>
    /// Where <paramref name="target"/>'s box centre has to go (sheet mm) to line up with <paramref name="reference"/>.
    /// By model: a model point shown in the reference (its crop centre, else the view origin) lands at the same sheet
    /// point in both. By box centre: the box centres match. Null with a problem when it cannot be worked out.
    /// </summary>
    public static (double X, double Y)? AlignedCenter(Document doc, Viewport target, Viewport reference, string alignBy, string source,
        List<string> warnings, out string? problem)
    {
        problem = null;
        if (alignBy == ViewportRequestParser.AlignByBoxCenter) return CenterMm(reference);

        var referenceView = doc.GetElement(reference.ViewId) as View;
        var targetView = doc.GetElement(target.ViewId) as View;
        if (referenceView == null || targetView == null)
        {
            problem = $"{source}: the view of the viewport or of the reference was not found.";
            return null;
        }
        if (!SafeHasTransforms(reference) || !SafeHasTransforms(target))
        {
            problem = $"{source}: legends, schedules and drafting-like views have no model transform; use alignBy=boxCenter.";
            return null;
        }

        try
        {
            var point = ModelPoint(referenceView);
            var referenceSheet = SheetPoint(reference, referenceView, point);
            var targetSheet = SheetPoint(target, targetView, point);
            if (referenceSheet == null || targetSheet == null)
            {
                problem = $"{source}: the model point used to line up is outside a split crop region; use alignBy=boxCenter.";
                return null;
            }

            warnings.AddRange(ViewportRequestParser.AlignmentWarnings(source, SafeScale(referenceView), SafeScale(targetView),
                RotationDegrees(reference), RotationDegrees(target), SameDirection(referenceView, targetView)));

            var center = CenterMm(target);
            return ViewportRequestParser.AlignedCenter(center,
                (referenceSheet.X * MmPerFoot, referenceSheet.Y * MmPerFoot),
                (targetSheet.X * MmPerFoot, targetSheet.Y * MmPerFoot));
        }
        catch (Exception ex)
        {
            problem = $"{source}: could not work out the alignment ({ex.Message}); try alignBy=boxCenter.";
            return null;
        }
    }

    /// <summary>The reference view's crop centre in model coordinates when its crop is on; else its origin.</summary>
    private static XYZ ModelPoint(View view)
    {
        try
        {
            if (view.CropBoxActive && view.CropBox is { } box)
            {
                var mid = (box.Min + box.Max) / 2.0;
                return box.Transform.OfPoint(new XYZ(mid.X, mid.Y, box.Min.Z));
            }
        }
        catch (Exception)
        {
            // Fall back to the origin.
        }
        return view.Origin;
    }

    /// <summary>The model point on the sheet (feet), through the view's projection and the viewport's placement.</summary>
    private static XYZ? SheetPoint(Viewport viewport, View view, XYZ modelPoint)
    {
        var transforms = view.GetModelToProjectionTransforms();
        if (transforms == null || transforms.Count == 0) return null;
        TransformWithBoundary? chosen = transforms.Count == 1 ? transforms[0] : null;
        if (chosen == null)
        {
            // Split crop: the region whose boundary, taken into projection space, holds the point.
            foreach (var candidate in transforms)
            {
                var transform = candidate.GetModelToProjectionTransform();
                var boundary = candidate.GetBoundary();
                if (boundary == null) continue;
                var p = transform.OfPoint(modelPoint);
                var corners = boundary.SelectMany(c => c.Tessellate()).Select(transform.OfPoint).ToList();
                if (corners.Count == 0) continue;
                if (p.X >= corners.Min(c => c.X) - 1e-6 && p.X <= corners.Max(c => c.X) + 1e-6 &&
                    p.Y >= corners.Min(c => c.Y) - 1e-6 && p.Y <= corners.Max(c => c.Y) + 1e-6)
                {
                    chosen = candidate;
                    break;
                }
            }
        }
        if (chosen == null) return null;
        var projected = chosen.GetModelToProjectionTransform().OfPoint(modelPoint);
        return viewport.GetProjectionToSheetTransform().OfPoint(projected);
    }

    private static bool SafeHasTransforms(Viewport viewport)
    {
        try { return viewport.HasViewportTransforms(); }
        catch (Exception) { return false; }
    }

    private static int SafeScale(View view)
    {
        try { return view.Scale; }
        catch (Exception) { return 0; }
    }

    private static double RotationDegrees(Viewport viewport)
    {
        try
        {
            return viewport.Rotation switch
            {
                ViewportRotation.Clockwise => -90,
                ViewportRotation.Counterclockwise => 90,
                _ => 0
            };
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static bool SameDirection(View a, View b)
    {
        try
        {
            return a.ViewDirection.IsAlmostEqualTo(b.ViewDirection, 1e-6) && a.RightDirection.IsAlmostEqualTo(b.RightDirection, 1e-6);
        }
        catch (Exception)
        {
            return true;
        }
    }

    public static string TypeName(Document doc, Viewport viewport) => doc.GetElement(viewport.GetTypeId())?.Name ?? string.Empty;

    public static string SheetLabel(Document doc, Viewport viewport) =>
        doc.GetElement(viewport.SheetId) is ViewSheet sheet ? $"{sheet.SheetNumber} - {sheet.Name}" : viewport.SheetId.Value.ToString(CultureInfo.InvariantCulture);
}
