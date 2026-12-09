using Autodesk.Revit.DB;
using RevitMCP.Addin.Tools;

namespace RevitMCP.Addin.Documentation.Viewports;

/// <summary>
/// Where and how revit_place_views_on_sheets puts a new viewport: xMm/yMm (box centre, sheet mm), viewportType, and
/// alignTo (line the new viewport up with a placed reference, e.g. the same floor on the ATS sheet). None given keeps
/// the old behaviour: the sheet centre and the default viewport type.
/// </summary>
internal sealed class ViewportPlacementOptions
{
    public double? XMm { get; private set; }
    public double? YMm { get; private set; }
    public string? TypeReference { get; private set; }
    public long? AlignToId { get; private set; }
    public string AlignBy { get; private set; } = ViewportRequestParser.AlignByModel;

    public ElementType? Type { get; private set; }
    public Viewport? Reference { get; private set; }

    public bool Any => XMm != null || YMm != null || TypeReference != null || AlignToId != null;

    /// <summary>Reads and resolves the options; problems when they cannot be used (nothing is placed then).</summary>
    public static ViewportPlacementOptions Read(Document doc, Dictionary<string, object?> args, List<string> problems)
    {
        var options = new ViewportPlacementOptions
        {
            XMm = ViewportRequestParser.Number(ViewportRequestParser.Token(args, "xMm"), "xMm", problems),
            YMm = ViewportRequestParser.Number(ViewportRequestParser.Token(args, "yMm"), "yMm", problems),
            TypeReference = NonEmpty(ToolArguments.GetString(args, "viewportType")),
            AlignToId = ViewportRequestParser.OptionalId(ViewportRequestParser.Token(args, "alignTo"), "alignTo", problems)
        };
        options.AlignBy = ViewportRequestParser.ReadAlignBy(ViewportRequestParser.Token(args, "alignBy"), "alignBy", problems)
                          ?? ViewportRequestParser.AlignByModel;

        if ((options.XMm == null) != (options.YMm == null))
            problems.Add("Give both xMm and yMm (the viewport's box centre on the sheet, mm).");
        if (options.AlignToId != null && options.XMm != null)
            problems.Add("Give either alignTo or xMm/yMm, not both.");
        foreach (var (name, value) in new[] { ("xMm", options.XMm), ("yMm", options.YMm) })
            if (value != null && Math.Abs(value.Value) > ViewportRequestParser.MaxSheetMm)
                problems.Add($"{name} = {value.Value} mm is outside any sheet; sheet positions are paper mm.");

        if (options.TypeReference != null)
        {
            options.Type = ViewportService.FindType(doc, options.TypeReference, null, out var typeProblem);
            if (options.Type == null) problems.Add($"viewportType: {typeProblem}");
        }
        if (options.AlignToId != null)
        {
            options.Reference = ViewportService.Find(doc, options.AlignToId.Value, out var referenceProblem);
            if (options.Reference == null) problems.Add($"alignTo: {referenceProblem}");
        }
        return options;
    }

    /// <summary>The point to create the viewport at: xMm/yMm, else <paramref name="fallback"/>.</summary>
    public XYZ Center(XYZ fallback) =>
        XMm != null && YMm != null ? ViewportService.ToSheet((XMm.Value, YMm.Value)) : fallback;

    /// <summary>Sets the type and lines the viewport up after Viewport.Create. Returns the final centre in mm.</summary>
    public (double X, double Y) AfterCreate(Document doc, Viewport viewport, string source, List<string> warnings)
    {
        if (Type != null && viewport.GetTypeId() != Type.Id)
        {
            try { viewport.ChangeTypeId(Type.Id); }
            catch (Exception ex) { warnings.Add($"{source}: viewport type '{Type.Name}' was not applied ({ex.Message})."); }
        }
        if (Reference != null && Reference.Id != viewport.Id)
        {
            doc.Regenerate();
            var aligned = ViewportService.AlignedCenter(doc, viewport, Reference, AlignBy, source, warnings, out var problem);
            if (aligned == null) warnings.Add($"{problem} The viewport stays where it was placed.");
            else viewport.SetBoxCenter(ViewportService.ToSheet(aligned.Value));
        }
        return ViewportService.CenterMm(viewport);
    }

    /// <summary>For preview results.</summary>
    public object? Describe() => !Any ? null : new
    {
        centerMm = XMm != null && YMm != null ? new { xMm = XMm, yMm = YMm } : null,
        viewportType = Type == null ? TypeReference : $"{Type.Name} ({Type.Id.Value})",
        alignTo = Reference == null ? null : new
        {
            viewportId = Reference.Id.Value,
            sheet = ViewportService.SheetLabel(Reference.Document, Reference),
            alignBy = AlignBy
        }
    };

    private static string? NonEmpty(string text)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        return trimmed.Length == 0 ? null : trimmed;
    }
}
