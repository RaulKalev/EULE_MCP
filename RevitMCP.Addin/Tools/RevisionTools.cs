using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Annotation;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.Placement;
using RevitMCP.Addin.Revisions;
using RevitMCP.Addin.Transactions;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools;

/// <summary>Reads revisions, sheets and clouds for the revision tools (docs/revisions.md).</summary>
internal static class RevisionToolSupport
{
    public static List<RevisionInfo> ReadRevisions(Document doc) =>
        Revision.GetAllRevisionIds(doc)
            .Select(doc.GetElement)
            .OfType<Revision>()
            .Select(ToInfo)
            .ToList();

    public static RevisionInfo ToInfo(Revision r) => new()
    {
        Id = r.Id.Value,
        SequenceNumber = r.SequenceNumber,
        RevisionNumber = RevisionNumberOf(r),
        Description = r.Description ?? string.Empty,
        RevisionDate = r.RevisionDate ?? string.Empty,
        IssuedTo = r.IssuedTo ?? string.Empty,
        IssuedBy = r.IssuedBy ?? string.Empty,
        Issued = r.Issued,
        Visibility = r.Visibility.ToString(),
        NumberingSequenceId = NumberingSequenceIdOf(r)
    };

    public static string RevisionNumberOf(Revision r)
    {
        // Only available when revisions are numbered per project.
        try { return r.RevisionNumber ?? string.Empty; }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { return string.Empty; }
    }

    private static long NumberingSequenceIdOf(Revision r)
    {
        try { return r.RevisionNumberingSequenceId is { } id && id != ElementId.InvalidElementId ? id.Value : 0L; }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { return 0L; }
    }

    public static object Describe(RevisionInfo r) => new
    {
        revisionId = r.Id,
        sequenceNumber = r.SequenceNumber,
        revisionNumber = r.RevisionNumber,
        revisionDate = r.RevisionDate,
        description = r.Description,
        issuedTo = r.IssuedTo,
        issuedBy = r.IssuedBy,
        issued = r.Issued,
        visibility = r.Visibility,
        numberingSequenceId = r.NumberingSequenceId == 0 ? (long?)null : r.NumberingSequenceId
    };

    /// <summary>Sheets by id and by number (placeholders excluded), in the order given, each once.</summary>
    public static List<ViewSheet> ResolveSheets(Document doc, long[] sheetIds, string[] sheetNumbers, bool allSheets, List<string> warnings)
    {
        var sheets = new FilteredElementCollector(doc)
            .OfClass(typeof(ViewSheet))
            .Cast<ViewSheet>()
            .Where(s => !s.IsPlaceholder && !s.IsTemplate)
            .ToList();
        if (allSheets) return sheets.OrderBy(s => s.SheetNumber, StringComparer.OrdinalIgnoreCase).ToList();

        var result = new List<ViewSheet>();
        foreach (var id in sheetIds.Distinct())
        {
            var sheet = sheets.FirstOrDefault(s => s.Id.Value == id);
            if (sheet == null) warnings.Add($"Sheet id {id} was not found.");
            else result.Add(sheet);
        }
        foreach (var number in sheetNumbers.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var sheet = sheets.FirstOrDefault(s => string.Equals(s.SheetNumber, number, StringComparison.OrdinalIgnoreCase));
            if (sheet == null) warnings.Add($"Sheet number '{number}' was not found.");
            else if (result.All(s => s.Id != sheet.Id)) result.Add(sheet);
        }
        return result;
    }

    /// <summary>The revisions of the clouds that appear on the sheet (on it or in its views).</summary>
    public static List<long> CloudRevisionIds(Document doc, ViewSheet sheet)
    {
        try
        {
            return sheet.GetAllRevisionCloudIds()
                .Select(doc.GetElement)
                .OfType<RevisionCloud>()
                .Select(c => c.RevisionId.Value)
                .Distinct()
                .ToList();
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { return new List<long>(); }
    }

    public static SheetRevisionState StateOf(Document doc, ViewSheet sheet) => new()
    {
        SheetId = sheet.Id.Value,
        SheetNumber = sheet.SheetNumber,
        Additional = sheet.GetAdditionalRevisionIds().Select(id => id.Value).ToList(),
        FromClouds = CloudRevisionIds(doc, sheet)
    };

    public static JArray? Array(Dictionary<string, object?> args, string key)
    {
        if (!args.TryGetValue(key, out var raw) || raw == null) return null;
        return raw switch
        {
            JArray array => array,
            string s => ToolArguments.TryParseJArray(s),
            JToken token when token.Type != JTokenType.Null => new JArray(token),
            _ => null
        };
    }

    public static McpToolResult Fail(McpToolRequest request, string message, List<string>? problems = null, object? data = null) => new()
    {
        RequestId = request.RequestId,
        Success = false,
        Message = message,
        Data = data,
        Warnings = problems ?? new List<string>()
    };
}

/// <summary>Lists revision clouds with their revision, owner view and the sheets they show on.</summary>
public class ListRevisionCloudsTool : IRevitMcpTool
{
    public string Name => "revit_list_revision_clouds";
    public string Description =>
        "Lists revision clouds: cloudId, revision (id, sequence, number, issued), the view that owns it, the sheets it shows on, " +
        "comments, mark and its box in mm in the owner view's frame. Filters (all optional): viewId (clouds drawn in that view or sheet), " +
        "sheetIds/sheetNumbers (clouds that show on those sheets, from the sheet or its views), revisions (ids, sequence numbers, revision numbers). " +
        "limit (default 500).";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (target == null) return Task.FromResult(documentFailure!);
        var doc = target.Document;
        var args = request.Arguments;

        var warnings = new List<string>();
        var revisions = RevisionToolSupport.ReadRevisions(doc);
        var byId = revisions.ToDictionary(r => r.Id);

        HashSet<long>? revisionFilter = null;
        if (RevisionToolSupport.Array(args, "revisions") is { Count: > 0 } refs)
        {
            var (found, problems) = RevisionMatcher.ResolveAll(refs, revisions);
            if (problems.Count > 0) return Task.FromResult(RevisionToolSupport.Fail(request, problems[0], problems));
            revisionFilter = found.Select(r => r.Id).ToHashSet();
        }

        var sheetIds = ToolArguments.GetLongArray(args, "sheetIds");
        var sheetNumbers = ToolArguments.GetStringArray(args, "sheetNumbers");
        HashSet<long>? sheetCloudFilter = null;
        if (sheetIds.Length > 0 || sheetNumbers.Length > 0)
        {
            var sheets = RevisionToolSupport.ResolveSheets(doc, sheetIds, sheetNumbers, false, warnings);
            sheetCloudFilter = sheets.SelectMany(s => s.GetAllRevisionCloudIds()).Select(id => id.Value).ToHashSet();
        }

        var viewId = ToolArguments.GetLong(args, "viewId");
        var limit = Math.Max(1, ToolArguments.GetInt(args, "limit", 500));

        if (viewId > 0 && doc.GetElement(new ElementId(viewId)) is not View)
            return Task.FromResult(RevisionToolSupport.Fail(request, $"Element {viewId} is not a view or sheet."));
        var clouds = new FilteredElementCollector(doc).OfClass(typeof(RevisionCloud)).Cast<RevisionCloud>()
            .Where(c => revisionFilter == null || revisionFilter.Contains(c.RevisionId.Value))
            .Where(c => sheetCloudFilter == null || sheetCloudFilter.Contains(c.Id.Value))
            .Where(c => viewId <= 0 || c.OwnerViewId.Value == viewId)
            .OrderBy(c => c.Id.Value)
            .ToList();

        var sheetNumberById = new Dictionary<long, string>();
        string SheetNumberOf(ElementId id)
        {
            if (!sheetNumberById.TryGetValue(id.Value, out var number))
                sheetNumberById[id.Value] = number = (doc.GetElement(id) as ViewSheet)?.SheetNumber ?? string.Empty;
            return number;
        }

        var rows = new List<object>();
        foreach (var cloud in clouds.Take(limit))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var owner = doc.GetElement(cloud.OwnerViewId) as View;
            byId.TryGetValue(cloud.RevisionId.Value, out var revision);
            ViewBox? box = null;
            string? frameName = null;
            if (owner != null)
            {
                var frame = new ViewPlaneFrame(owner);
                frameName = frame.Name;
                box = frame.BoxOf(cloud, owner);
            }
            rows.Add(new
            {
                cloudId = cloud.Id.Value,
                revisionId = cloud.RevisionId.Value,
                sequenceNumber = revision?.SequenceNumber,
                revisionNumber = revision?.RevisionNumber,
                revisionDescription = revision?.Description,
                revisionIssued = revision?.Issued,
                ownerViewId = cloud.OwnerViewId.Value,
                ownerViewName = owner?.Name,
                ownerIsSheet = owner is ViewSheet,
                sheets = SafeSheetIds(cloud).Select(id => new { sheetId = id.Value, sheetNumber = SheetNumberOf(id) }).ToList(),
                comments = cloud.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString(),
                mark = cloud.get_Parameter(BuiltInParameter.ALL_MODEL_MARK)?.AsString(),
                coordinateFrame = frameName,
                box = box is { } b ? new { minX = Math.Round(b.MinX, 1), minY = Math.Round(b.MinY, 1), maxX = Math.Round(b.MaxX, 1), maxY = Math.Round(b.MaxY, 1) } : null
            });
        }
        if (clouds.Count > limit) warnings.Add($"{clouds.Count} clouds match; the first {limit} are listed (raise limit for more).");

        sw.Stop();
        return Task.FromResult(new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = $"{clouds.Count} revision cloud(s).",
            Data = new { count = clouds.Count, clouds = rows },
            Warnings = warnings,
            DurationMs = sw.ElapsedMilliseconds
        });
    }

    private static IList<ElementId> SafeSheetIds(RevisionCloud cloud)
    {
        try { return cloud.GetSheetIds().ToList(); }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { return new List<ElementId>(); }
    }
}

/// <summary>Shared preparation of revit_create_revision_clouds and its preview.</summary>
internal static class RevisionCloudPreparation
{
    internal sealed class Prepared
    {
        public View View = null!;
        public ViewPlaneFrame Frame = null!;
        public RevisionInfo Revision = null!;
        public bool RevisionDefaulted;
        public List<(RevisionCloudSpec Spec, List<PlanePoint> Points)> Clouds = new();
        public List<string> Problems = new();
        public List<string> Warnings = new();
    }

    public const string Arguments =
        "viewId (a view or sheet; default the active view), revision (id, sequence number, revision number or description; " +
        "default the last revision that is not issued), clouds: [{minX, minY, maxX, maxY} | {points: [{x, y}, ...]} | " +
        "{aroundElementIds: [...], offsetMm (paper mm, default 5)}, comments?, mark?]. Coordinates are mm: model x/y in a plan, " +
        "sheet x/y on a sheet, the view's right/up in a section or elevation (as revit_create_rectangle). On a sheet, " +
        "aroundElementIds may be viewports, schedules on the sheet or other sheet elements.";

    public static Prepared? Prepare(UIApplication uiapp, RevitDocumentResolver.DocumentTarget target, McpToolRequest request, out McpToolResult? failure)
    {
        failure = null;
        var doc = target.Document;
        var args = request.Arguments;
        var uidoc = ToolDocument.UiDocumentOf(uiapp, target);

        var (view, viewError) = PlacementHelpers.ResolveGraphicalView(uidoc, doc, ToolArguments.GetLong(args, "viewId"));
        if (view == null)
        {
            failure = RevisionToolSupport.Fail(request, viewError!);
            return null;
        }
        if (view is View3D)
        {
            failure = RevisionToolSupport.Fail(request, $"View '{view.Name}' is a 3D view: Revit does not take revision clouds there.");
            return null;
        }

        var prepared = new Prepared { View = view, Frame = new ViewPlaneFrame(view) };
        var revisions = RevisionToolSupport.ReadRevisions(doc);
        args.TryGetValue("revision", out var rawRevision);
        var revisionToken = rawRevision switch
        {
            null => null,
            JToken token => token,
            _ => JToken.FromObject(rawRevision)
        };
        if (revisionToken == null || revisionToken.Type == JTokenType.Null || (revisionToken.Type == JTokenType.String && string.IsNullOrWhiteSpace(revisionToken.Value<string>())))
        {
            var latest = RevisionMatcher.LatestOpen(revisions);
            if (latest == null)
            {
                failure = RevisionToolSupport.Fail(request, "The document has no revision that is not issued. Create one with revit_create_revision, or name one.");
                return null;
            }
            prepared.Revision = latest;
            prepared.RevisionDefaulted = true;
        }
        else
        {
            var (revision, problem) = RevisionMatcher.Resolve(revisionToken, revisions);
            if (revision == null)
            {
                failure = RevisionToolSupport.Fail(request, problem!);
                return null;
            }
            prepared.Revision = revision;
        }
        if (prepared.Revision.Issued)
            prepared.Problems.Add($"Revision {prepared.Revision.Label} is issued: Revit takes no new clouds on it. Un-issue it (revit_edit_revisions issued=false) or use an open revision.");

        var (specs, parseProblems) = RevisionCloudPlanner.Parse(RevisionToolSupport.Array(args, "clouds"));
        prepared.Problems.AddRange(parseProblems);

        var isSheet = view is ViewSheet;
        foreach (var spec in specs)
        {
            if (spec.Points != null)
            {
                prepared.Clouds.Add((spec, spec.Points));
                continue;
            }
            if (spec.AroundElementIds.Count == 0) continue;

            var boxes = new List<(double, double, double, double)>();
            foreach (var id in spec.AroundElementIds)
            {
                var element = doc.GetElement(new ElementId(id));
                if (element == null)
                {
                    prepared.Problems.Add($"clouds[{spec.Index}]: element {id} does not exist.");
                    continue;
                }
                var box = element is Viewport viewport && isSheet
                    ? ViewportBox(viewport, prepared.Frame)
                    : prepared.Frame.BoxOf(element, view);
                if (box == null)
                {
                    prepared.Problems.Add($"clouds[{spec.Index}]: element {id} has no extent in view '{view.Name}' (not visible there).");
                    continue;
                }
                boxes.Add((box.Value.MinX, box.Value.MinY, box.Value.MaxX, box.Value.MaxY));
            }
            var offset = RevisionCloudPlanner.ViewOffset(spec.OffsetMm, view.Scale, isSheet);
            var outline = RevisionCloudPlanner.AroundBoxes(boxes, offset);
            if (outline == null) continue;
            if (RevisionCloudPlanner.Check(outline) is { } shapeProblem)
                prepared.Problems.Add($"clouds[{spec.Index}]: {shapeProblem} Give offsetMm above 0.");
            else
                prepared.Clouds.Add((spec, outline));
        }
        return prepared;
    }

    private static ViewBox? ViewportBox(Viewport viewport, ViewPlaneFrame frame)
    {
        try
        {
            var outline = viewport.GetBoxOutline();
            var (minX, minY) = frame.FromModel(outline.MinimumPoint);
            var (maxX, maxY) = frame.FromModel(outline.MaximumPoint);
            return new ViewBox(Math.Min(minX, maxX), Math.Min(minY, maxY), Math.Max(minX, maxX), Math.Max(minY, maxY));
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { return null; }
    }

    public static object Describe(Prepared prepared) => new
    {
        viewId = prepared.View.Id.Value,
        viewName = prepared.View.Name,
        isSheet = prepared.View is ViewSheet,
        coordinateFrame = prepared.Frame.Name,
        revision = RevisionToolSupport.Describe(prepared.Revision),
        revisionDefaulted = prepared.RevisionDefaulted,
        clouds = prepared.Clouds.Select(c => new
        {
            index = c.Spec.Index,
            aroundElementIds = c.Spec.AroundElementIds.Count > 0 ? c.Spec.AroundElementIds : null,
            points = c.Points.Select(p => new { x = Math.Round(p.X, 1), y = Math.Round(p.Y, 1) }).ToList(),
            comments = c.Spec.Comments,
            mark = c.Spec.Mark
        }).ToList()
    };
}

/// <summary>Previews revit_create_revision_clouds: the outlines and the revision, without changing the model.</summary>
public class PreviewCreateRevisionCloudsTool : IRevitMcpTool
{
    public string Name => "revit_preview_create_revision_clouds";
    public string Description =>
        "Previews revit_create_revision_clouds without changing the model: the view, the revision (and whether it was the default), " +
        "each cloud's outline in mm (clockwise) and problems. Same arguments: " + RevisionCloudPreparation.Arguments;
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (target == null) return Task.FromResult(documentFailure!);
        var prepared = RevisionCloudPreparation.Prepare(uiapp, target, request, out var failure);
        if (prepared == null) return Task.FromResult(failure!);
        sw.Stop();
        var ready = prepared.Problems.Count == 0 && prepared.Clouds.Count > 0;
        return Task.FromResult(new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = ready
                ? $"Ready: {prepared.Clouds.Count} cloud(s) on revision {prepared.Revision.Label} in '{prepared.View.Name}'."
                : $"Not ready: {prepared.Problems.Count} problem(s).",
            Data = new { ready, problems = prepared.Problems, plan = RevisionCloudPreparation.Describe(prepared) },
            Warnings = prepared.Warnings,
            DurationMs = sw.ElapsedMilliseconds
        });
    }
}

/// <summary>Draws revision clouds in a view or on a sheet, on one revision, in one transaction.</summary>
public class CreateRevisionCloudsTool : IRevitMcpTool
{
    public string Name => "revit_create_revision_clouds";
    public string Description =>
        "Draws revision clouds in a view or on a sheet, on one revision. Requires approval. One transaction, one undo; any problem " +
        "draws nothing. Returns cloudIds and the sheets each cloud shows on. Run revit_preview_create_revision_clouds first. " +
        RevisionCloudPreparation.Arguments;
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (target == null) return Task.FromResult(documentFailure!);
        var doc = target.Document;
        var prepared = RevisionCloudPreparation.Prepare(uiapp, target, request, out var failure);
        if (prepared == null) return Task.FromResult(failure!);
        if (prepared.Problems.Count > 0)
            return Task.FromResult(RevisionToolSupport.Fail(request, $"Nothing drawn: {prepared.Problems[0]}", prepared.Problems));
        if (prepared.Clouds.Count == 0)
            return Task.FromResult(RevisionToolSupport.Fail(request, "Nothing drawn: no cloud outline was given."));

        var created = new List<RevisionCloud>();
        var warnings = new List<string>(prepared.Warnings);
        var (ok, diagnostics) = RevitTransactionRunner.Run(doc, "Revit MCP - Create Revision Clouds", () =>
        {
            foreach (var (spec, points) in prepared.Clouds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var corners = points.Select(p => prepared.Frame.ToModel(p.X, p.Y)).ToList();
                var curves = new List<Curve>();
                for (var i = 0; i < corners.Count; i++)
                    curves.Add(Line.CreateBound(corners[i], corners[(i + 1) % corners.Count]));
                var cloud = RevisionCloud.Create(doc, prepared.View, new ElementId(prepared.Revision.Id), curves);
                if (!string.IsNullOrEmpty(spec.Comments))
                    SetText(cloud, BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS, spec.Comments!, warnings);
                if (!string.IsNullOrEmpty(spec.Mark))
                    SetText(cloud, BuiltInParameter.ALL_MODEL_MARK, spec.Mark!, warnings);
                created.Add(cloud);
            }
        });
        sw.Stop();

        if (!ok)
            return Task.FromResult(new McpToolResult
            {
                RequestId = request.RequestId,
                Success = false,
                Message = diagnostics.OriginalError ?? "Transaction failed: no cloud was drawn.",
                Data = new { transactionDiagnostics = diagnostics },
                DurationMs = sw.ElapsedMilliseconds
            });

        var clouds = created.Select(c => new
        {
            cloudId = c.Id.Value,
            sheets = SafeSheets(doc, c)
        }).ToList();
        return Task.FromResult(new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = $"Drew {created.Count} revision cloud(s) on revision {prepared.Revision.Label} in '{prepared.View.Name}'.",
            Data = new
            {
                cloudIds = created.Select(c => c.Id.Value).ToList(),
                clouds,
                plan = RevisionCloudPreparation.Describe(prepared)
            },
            Warnings = warnings,
            DurationMs = sw.ElapsedMilliseconds
        });
    }

    private static void SetText(Element element, BuiltInParameter parameter, string value, List<string> warnings)
    {
        var p = element.get_Parameter(parameter);
        if (p == null || p.IsReadOnly) warnings.Add($"Cloud {element.Id.Value}: {parameter} cannot be set.");
        else p.Set(value);
    }

    private static List<object> SafeSheets(Document doc, RevisionCloud cloud)
    {
        try
        {
            return cloud.GetSheetIds()
                .Select(id => (object)new { sheetId = id.Value, sheetNumber = (doc.GetElement(id) as ViewSheet)?.SheetNumber })
                .ToList();
        }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { return new List<object>(); }
    }
}

/// <summary>Shared planning of revit_set_sheet_revisions and its preview.</summary>
internal static class SheetRevisionPreparation
{
    public const string Arguments =
        "revisions: [ids, sequence numbers, revision numbers or descriptions; or {id|sequenceNumber|revisionNumber|description}], " +
        "sheetIds and/or sheetNumbers, or allSheets=true; mode add (default) | remove | set (the sheet's added revisions become exactly these).";

    public static (List<SheetRevisionChange>? Changes, Dictionary<long, RevisionInfo> All, List<string> Problems, List<string> Warnings) Plan(
        Document doc, McpToolRequest request)
    {
        var args = request.Arguments;
        var problems = new List<string>();
        var warnings = new List<string>();
        var revisions = RevisionToolSupport.ReadRevisions(doc);
        var all = revisions.ToDictionary(r => r.Id);

        var mode = SheetRevisionMode.Normalize(ToolArguments.GetString(args, "mode"));
        if (mode == null)
        {
            problems.Add($"mode '{ToolArguments.GetString(args, "mode")}' is not add, remove or set.");
            return (null, all, problems, warnings);
        }

        var refs = RevisionToolSupport.Array(args, "revisions");
        if ((refs == null || refs.Count == 0) && mode != SheetRevisionMode.Set)
        {
            problems.Add("revisions is empty: name the revisions to add or remove.");
            return (null, all, problems, warnings);
        }
        var (requested, refProblems) = RevisionMatcher.ResolveAll(refs ?? new JArray(), revisions);
        problems.AddRange(refProblems);

        var allSheets = ToolArguments.GetBool(args, "allSheets");
        var sheetIds = ToolArguments.GetLongArray(args, "sheetIds");
        var sheetNumbers = ToolArguments.GetStringArray(args, "sheetNumbers");
        if (!allSheets && sheetIds.Length == 0 && sheetNumbers.Length == 0)
        {
            problems.Add("Name the sheets: sheetIds, sheetNumbers or allSheets=true.");
            return (null, all, problems, warnings);
        }
        var sheets = RevisionToolSupport.ResolveSheets(doc, sheetIds, sheetNumbers, allSheets, warnings);
        if (sheets.Count == 0) problems.Add("No sheet was found.");

        var changes = sheets
            .Select(sheet => SheetRevisionPlanner.Plan(RevisionToolSupport.StateOf(doc, sheet), mode, requested, all))
            .ToList();
        problems.AddRange(changes.SelectMany(c => c.Problems));
        warnings.AddRange(changes.SelectMany(c => c.Notes));
        return (changes, all, problems, warnings);
    }

    public static object Describe(List<SheetRevisionChange> changes, Dictionary<long, RevisionInfo> all)
    {
        object Rev(long id) => all.TryGetValue(id, out var r)
            ? new { revisionId = id, sequenceNumber = r.SequenceNumber, revisionNumber = r.RevisionNumber, description = r.Description }
            : new { revisionId = id, sequenceNumber = 0, revisionNumber = string.Empty, description = string.Empty };
        return changes.Select(c => new
        {
            sheetId = c.SheetId,
            sheetNumber = c.SheetNumber,
            changed = c.Changed,
            added = c.Added.Select(Rev).ToList(),
            removed = c.Removed.Select(Rev).ToList(),
            after = c.After.Select(Rev).ToList()
        }).ToList();
    }
}

/// <summary>Previews revit_set_sheet_revisions.</summary>
public class PreviewSetSheetRevisionsTool : IRevitMcpTool
{
    public string Name => "revit_preview_set_sheet_revisions";
    public string Description =>
        "Previews revit_set_sheet_revisions without changing the model: per sheet the revisions added, removed and the list after, " +
        "problems (an issued revision cannot be added or taken off) and notes (a revision a cloud shows stays on the sheet). Same arguments: " +
        SheetRevisionPreparation.Arguments;
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (target == null) return Task.FromResult(documentFailure!);
        var (changes, all, problems, warnings) = SheetRevisionPreparation.Plan(target.Document, request);
        sw.Stop();
        var changedCount = changes?.Count(c => c.Changed) ?? 0;
        var ready = problems.Count == 0 && changes != null;
        return Task.FromResult(new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = ready ? $"Ready: {changedCount} of {changes!.Count} sheet(s) change." : $"Not ready: {problems.Count} problem(s).",
            Data = new { ready, problems, changedSheetCount = changedCount, sheets = changes == null ? null : SheetRevisionPreparation.Describe(changes, all) },
            Warnings = warnings,
            DurationMs = sw.ElapsedMilliseconds
        });
    }
}

/// <summary>Adds existing revisions to sheets, takes them off, or sets a sheet's list (Revisions on Sheet).</summary>
public class SetSheetRevisionsTool : IRevitMcpTool
{
    public string Name => "revit_set_sheet_revisions";
    public string Description =>
        "Adds existing revisions to sheets (Revisions on Sheet), takes them off, or sets the list. Requires approval. One transaction, " +
        "one undo; any problem changes nothing. A revision a revision cloud brings to the sheet stays there. Run " +
        "revit_preview_set_sheet_revisions first. " + SheetRevisionPreparation.Arguments;
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (target == null) return Task.FromResult(documentFailure!);
        var doc = target.Document;
        var (changes, all, problems, warnings) = SheetRevisionPreparation.Plan(doc, request);
        if (changes == null || problems.Count > 0)
            return Task.FromResult(RevisionToolSupport.Fail(request, $"Nothing changed: {problems.FirstOrDefault()}", problems));

        var toChange = changes.Where(c => c.Changed).ToList();
        if (toChange.Count == 0)
        {
            sw.Stop();
            return Task.FromResult(new McpToolResult
            {
                RequestId = request.RequestId,
                Success = true,
                Message = $"Nothing to change: the {changes.Count} sheet(s) already have these revisions.",
                Data = new { changedSheetCount = 0, sheets = SheetRevisionPreparation.Describe(changes, all) },
                Warnings = warnings,
                DurationMs = sw.ElapsedMilliseconds
            });
        }

        var (ok, diagnostics) = RevitTransactionRunner.Run(doc, "Revit MCP - Set Sheet Revisions", () =>
        {
            foreach (var change in toChange)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sheet = (ViewSheet)doc.GetElement(new ElementId(change.SheetId));
                sheet.SetAdditionalRevisionIds(change.After.Select(id => new ElementId(id)).ToList());
            }
        });
        sw.Stop();
        if (!ok)
            return Task.FromResult(new McpToolResult
            {
                RequestId = request.RequestId,
                Success = false,
                Message = diagnostics.OriginalError ?? "Transaction failed: no sheet was changed.",
                Data = new { transactionDiagnostics = diagnostics },
                DurationMs = sw.ElapsedMilliseconds
            });

        return Task.FromResult(new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = $"Changed the revisions of {toChange.Count} sheet(s).",
            Data = new { changedSheetCount = toChange.Count, sheets = SheetRevisionPreparation.Describe(changes, all) },
            Warnings = warnings,
            DurationMs = sw.ElapsedMilliseconds
        });
    }
}

/// <summary>Shared planning of revit_edit_revisions and its preview.</summary>
internal static class RevisionEditPreparation
{
    public const string Arguments =
        "revisions: [{revision (id, sequence number, revision number or description), description?, revisionDate?, issuedTo?, issuedBy?, " +
        "visibility? (Hidden | TagVisible | CloudAndTagVisible), numberingSequenceId? (revit_list_revision_numbering_sequences), issued? (true marks it issued, false reopens it)}]. " +
        "Fields left out stay. Revit locks an issued revision: to edit one, pass issued in the same entry (true: un-issue, edit, issue again; false: leave it open).";

    public static (List<RevisionEditPlan> Plans, List<string> Problems) Plan(Document doc, McpToolRequest request)
    {
        var (edits, problems) = RevisionEdit.Parse(RevisionToolSupport.Array(request.Arguments, "revisions"));
        var sequenceIds = new FilteredElementCollector(doc).OfClass(typeof(RevisionNumberingSequence))
            .ToElementIds().Select(id => id.Value).ToList();
        var plans = RevisionEditPlanner.Plan(edits, RevisionToolSupport.ReadRevisions(doc), sequenceIds);
        problems.AddRange(plans.SelectMany(p => p.Problems));
        return (plans, problems.Distinct().ToList());
    }

    public static object Describe(IEnumerable<RevisionEditPlan> plans) => plans.Where(p => p.Revision != null).Select(p => new
    {
        revisionId = p.Revision!.Id,
        label = p.Revision.Label,
        changed = p.Changed,
        changes = p.Changes.Select(c => new { field = c.Field, from = c.From, to = c.To }).ToList(),
        issuedBefore = p.Revision.Issued,
        issuedAfter = p.IssuedAfter ?? p.Revision.Issued,
        unlockedForEdit = p.UnlockFirst
    }).ToList();
}

/// <summary>Previews revit_edit_revisions.</summary>
public class PreviewEditRevisionsTool : IRevitMcpTool
{
    public string Name => "revit_preview_edit_revisions";
    public string Description =>
        "Previews revit_edit_revisions without changing the model: per revision the field changes (from/to), issued before and after, " +
        "and problems. Same arguments: " + RevisionEditPreparation.Arguments;
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (target == null) return Task.FromResult(documentFailure!);
        var (plans, problems) = RevisionEditPreparation.Plan(target.Document, request);
        sw.Stop();
        var ready = problems.Count == 0;
        var changed = plans.Count(p => p.Changed);
        return Task.FromResult(new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = ready ? $"Ready: {changed} revision(s) change." : $"Not ready: {problems.Count} problem(s).",
            Data = new { ready, problems, changedCount = changed, revisions = RevisionEditPreparation.Describe(plans) },
            DurationMs = sw.ElapsedMilliseconds
        });
    }
}

/// <summary>Edits revision fields and marks revisions issued or reopens them.</summary>
public class EditRevisionsTool : IRevitMcpTool
{
    public string Name => "revit_edit_revisions";
    public string Description =>
        "Edits revisions (description, date, issued to/by, visibility, numbering sequence) and marks them issued or reopens them. " +
        "Requires approval. One transaction, one undo; any problem changes nothing. Run revit_preview_edit_revisions first. " +
        RevisionEditPreparation.Arguments;
    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (target == null) return Task.FromResult(documentFailure!);
        var doc = target.Document;
        var (plans, problems) = RevisionEditPreparation.Plan(doc, request);
        if (problems.Count > 0)
            return Task.FromResult(RevisionToolSupport.Fail(request, $"Nothing changed: {problems[0]}", problems));

        var toChange = plans.Where(p => p.Changed).ToList();
        if (toChange.Count == 0)
        {
            sw.Stop();
            return Task.FromResult(new McpToolResult
            {
                RequestId = request.RequestId,
                Success = true,
                Message = "Nothing to change: the revisions already have these values.",
                Data = new { changedCount = 0, revisions = RevisionEditPreparation.Describe(plans) },
                DurationMs = sw.ElapsedMilliseconds
            });
        }

        var (ok, diagnostics) = RevitTransactionRunner.Run(doc, "Revit MCP - Edit Revisions", () =>
        {
            foreach (var plan in toChange)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var revision = (Revision)doc.GetElement(new ElementId(plan.Revision!.Id));
                if (plan.UnlockFirst) revision.Issued = false;

                if (plan.To(RevisionEditPlanner.FieldDescription) is { } description) revision.Description = description;
                if (plan.To(RevisionEditPlanner.FieldRevisionDate) is { } date) revision.RevisionDate = date;
                if (plan.To(RevisionEditPlanner.FieldIssuedTo) is { } issuedTo) revision.IssuedTo = issuedTo;
                if (plan.To(RevisionEditPlanner.FieldIssuedBy) is { } issuedBy) revision.IssuedBy = issuedBy;
                if (plan.To(RevisionEditPlanner.FieldVisibility) is { } visibility)
                    revision.Visibility = (RevisionVisibility)Enum.Parse(typeof(RevisionVisibility), visibility);
                if (plan.To(RevisionEditPlanner.FieldNumberingSequence) is { } sequence)
                    revision.RevisionNumberingSequenceId = new ElementId(long.Parse(sequence, System.Globalization.CultureInfo.InvariantCulture));

                // Issuing locks the revision, so it is the last change.
                if (plan.IssuedAfter.HasValue) revision.Issued = plan.IssuedAfter.Value;
            }
        });
        sw.Stop();
        if (!ok)
            return Task.FromResult(new McpToolResult
            {
                RequestId = request.RequestId,
                Success = false,
                Message = diagnostics.OriginalError ?? "Transaction failed: no revision was changed.",
                Data = new { transactionDiagnostics = diagnostics },
                DurationMs = sw.ElapsedMilliseconds
            });

        var after = RevisionToolSupport.ReadRevisions(doc).ToDictionary(r => r.Id);
        return Task.FromResult(new McpToolResult
        {
            RequestId = request.RequestId,
            Success = true,
            Message = $"Changed {toChange.Count} revision(s).",
            Data = new
            {
                changedCount = toChange.Count,
                revisions = RevisionEditPreparation.Describe(plans),
                now = toChange.Select(p => after.TryGetValue(p.Revision!.Id, out var r) ? RevisionToolSupport.Describe(r) : null).ToList()
            },
            DurationMs = sw.ElapsedMilliseconds
        });
    }
}
