using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.UI;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.Placement;
using RevitMCP.Addin.Services;
using RevitMCP.Addin.Tagging;
using RevitMCP.Addin.Transactions;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools.RoomTags;

/// <summary>Registers the room, space and area tag tools. Called once from App.OnStartup.</summary>
public static class RoomTagToolRegistration
{
    public static void Register(ExternalEventHandler handler)
    {
        handler.RegisterTool(new PreviewPlaceRoomTagsTool());
        handler.RegisterTool(new PlaceRoomTagsTool());
    }
}

/// <summary>revit_preview_place_room_tags: which rooms, spaces or areas would be tagged where, without changing the model.</summary>
public sealed class PreviewPlaceRoomTagsTool : IRevitMcpTool
{
    public const string ToolName = "revit_preview_place_room_tags";
    public string Name => ToolName;

    public string Description =>
        "Previews placing room, space or area tags in a plan view, without changing the model. Same arguments as " +
        "revit_place_room_tags. Lists each target with its name, number, tag point (mm) and status (tag | skipped with a " +
        "reason: already tagged, unplaced, another level, another area scheme), plus the tag type that would be used.";

    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(RoomTagExecutor.Execute(uiapp, request, apply: false, cancellationToken));
}

/// <summary>revit_place_room_tags: RoomTag / SpaceTag / AreaTag placement (IndependentTag cannot tag these).</summary>
public sealed class PlaceRoomTagsTool : IRevitMcpTool, IApprovalSummaryTool
{
    public const string ToolName = "revit_place_room_tags";
    public string Name => ToolName;

    public string Description =>
        "Places room tags, MEP space tags or area tags in a plan view (revit_place_tags places IndependentTags, which " +
        "cannot tag rooms, spaces or areas). Targets: elementIds (rooms, spaces or areas), useSelection (also rooms " +
        "Tab-selected inside a link), tagAllInView=true (kind rooms | spaces | areas; with linkInstanceId the link's rooms " +
        "the view shows), or linkInstanceId + linkedElementIds / linkedElements for rooms of a linked model. Tag type: " +
        "tagTypeId or tagTypeName ('Family: Type' or a unique type name); default: the document's default tag type of " +
        "that kind. position=location (default, the element's location point) or center (the centre of its extents when " +
        "that lies inside it), then offsetXMm/offsetYMm on paper; addLeader draws a leader back to that point; " +
        "orientation horizontal | vertical | model. skipAlreadyTagged (default true) skips elements this view already " +
        "tags. In a floor plan only elements on the view's level are tagged; areas need an area plan of their scheme. " +
        "Requires approval; one transaction, one undo. Run revit_preview_place_room_tags first.";

    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(RoomTagExecutor.Execute(uiapp, request, apply: true, cancellationToken));

    public string? BuildApprovalSummary(UIApplication uiapp, McpToolRequest request)
    {
        var preview = RoomTagExecutor.Execute(uiapp, request, apply: false, CancellationToken.None, summaryOnly: true);
        return preview.Success ? preview.Message : null;
    }
}

internal static class RoomTagExecutor
{
    private const int MaxListedSkipped = 200;

    /// <summary>One room, space or area to tag, with its point in host model coordinates.</summary>
    private sealed class Target
    {
        public SpatialElement Element = null!;
        public RevitLinkInstance? Link;
        public SpatialTagKind Kind;
        public string Key = string.Empty;
        public XYZ? Point;
        public XYZ? Head;
        public string? Skip;
        public string? Note;
        public long? TagId;
        public string? Error;
    }

    public static McpToolResult Execute(UIApplication uiapp, McpToolRequest request, bool apply, CancellationToken cancellationToken, bool summaryOnly = false)
    {
        var sw = Stopwatch.StartNew();
        var documentTarget = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (documentTarget == null) return documentFailure!;
        var doc = documentTarget.Document;
        var uidoc = ToolDocument.UiDocumentOf(uiapp, documentTarget);
        var args = request.Arguments;
        if (ToolArguments.GetBool(args, "useSelection") && uidoc == null)
            return ToolDocument.ActiveRequired(request, "useSelection", doc.Title);

        var options = SpatialTagPlanner.ParseOptions(
            ToolArguments.GetString(args, "kind"),
            ToolArguments.GetString(args, "position"),
            ToolArguments.GetDouble(args, "offsetXMm"),
            ToolArguments.GetDouble(args, "offsetYMm"),
            ToolArguments.GetBool(args, "addLeader"),
            ToolArguments.GetString(args, "orientation"),
            ToolArguments.GetBool(args, "skipAlreadyTagged", true),
            out var optionsError);
        if (options == null) return Fail(request, optionsError!);

        var (view, viewError) = PlacementHelpers.ResolveGraphicalView(uidoc, doc, ToolArguments.GetLong(args, "viewId"));
        if (view == null) return Fail(request, viewError ?? "No view.");
        if (view is not ViewPlan plan)
            return Fail(request, $"View '{view.Name}' is a {view.ViewType} view; room, space and area tags are placed in plan views (floor, ceiling or area plans) here.");

        var warnings = new List<string>();
        var targets = ResolveTargets(uidoc, doc, plan, args, options, warnings, out var targetError);
        if (targets == null) return Fail(request, targetError!, warnings);
        if (targets.Count == 0) return Fail(request, targetError ?? "No rooms, spaces or areas to tag.", warnings);

        var kinds = targets.Select(t => t.Kind).Distinct().ToList();
        if (kinds.Count > 1)
            return Fail(request, "The targets mix rooms, spaces and areas; tag one kind per call (pass kind or filter the ids).", warnings);
        var kind = options.Kind ?? kinds[0];
        if (kind != kinds[0])
            return Fail(request, $"kind={SpatialTagPlanner.KindName(kind)} but the targets are {SpatialTagPlanner.KindName(kinds[0])}.", warnings);
        if (kind == SpatialTagKind.Areas && plan.ViewType != ViewType.AreaPlan)
            return Fail(request, $"Areas are tagged in an area plan; '{plan.Name}' is a {plan.ViewType} view.", warnings);

        var tagType = ResolveTagType(doc, kind, args, out var typeError);
        if (tagType == null) return Fail(request, typeError!, warnings);

        var tagged = options.SkipAlreadyTagged ? TaggedInView(doc, plan) : new HashSet<string>();
        var offset = SpatialTagPlanner.ModelOffsetFeet(options.OffsetXMm, options.OffsetYMm, plan.Scale);
        var seen = new HashSet<string>();
        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!seen.Add(target.Key)) { target.Skip = "listed twice"; continue; }
            if (target.Skip != null) continue;
            if (tagged.Contains(target.Key)) { target.Skip = "already tagged in this view"; continue; }
            CheckViewMatch(doc, plan, target);
            if (target.Skip != null) continue;
            target.Point = TagPoint(target, options, out var note);
            target.Note = note;
            if (target.Point == null) { target.Skip = "unplaced (no location)"; continue; }
            target.Head = target.Point + plan.RightDirection * offset.X + plan.UpDirection * offset.Y;
        }

        var toTag = targets.Where(t => t.Skip == null).ToList();
        var skipped = targets.Where(t => t.Skip != null).ToList();
        var kindName = SpatialTagPlanner.KindName(kind);
        var typeLabel = $"{tagType.FamilyName}: {tagType.Name}";

        if (!apply)
        {
            sw.Stop();
            var message = $"{(summaryOnly ? "Place" : "Preview: would place")} {toTag.Count} {kindName} tag(s) of type '{typeLabel}' in view '{plan.Name}'" +
                          $"{(skipped.Count > 0 ? $"; {skipped.Count} skipped" : string.Empty)}.";
            if (summaryOnly)
                return new McpToolResult { RequestId = request.RequestId, Success = true, Message = message };
            return Result(request, true, message, plan, kind, tagType, toTag, skipped, warnings, null, sw.ElapsedMilliseconds);
        }

        if (toTag.Count == 0)
        {
            sw.Stop();
            // A repeat call where everything is already tagged is not a failure.
            var allTagged = skipped.Count > 0 && skipped.All(t => t.Skip == "already tagged in this view" || t.Skip == "listed twice");
            return Result(request, allTagged, $"Nothing to tag: {skipped.Count} {kindName} skipped{(allTagged ? " (already tagged in this view)" : string.Empty)}.", plan, kind, tagType, toTag, skipped, warnings, null, sw.ElapsedMilliseconds);
        }

        var (success, diagnostics) = RevitTransactionRunner.Run(doc, "Revit MCP - Place Room Tags", () =>
        {
            foreach (var target in toTag)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var tag = Create(doc, plan, target);
                    if (tag == null) { target.Error = "Revit did not create the tag."; continue; }
                    // The tag exists from here on: report it, and turn a later refusal into a warning.
                    target.TagId = tag.Id.Value;
                    if (tag.GetTypeId() != tagType.Id)
                    {
                        try { tag.ChangeTypeId(tagType.Id); }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            warnings.Add($"Tag {tag.Id.Value}: Revit kept its default type instead of '{typeLabel}' ({ex.Message}).");
                        }
                    }
                    Finish(tag, target, options, warnings);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    target.Error = $"Revit refused the tag: {ex.Message}";
                }
            }
        });
        sw.Stop();

        if (!success)
            return new McpToolResult
            {
                RequestId = request.RequestId,
                Success = false,
                Message = diagnostics.OriginalError ?? "Transaction failed; no tags were placed.",
                Warnings = warnings,
                Data = new { transactionDiagnostics = diagnostics },
                DurationMs = sw.ElapsedMilliseconds
            };

        var placed = toTag.Count(t => t.TagId != null);
        var failed = toTag.Count - placed;
        return Result(request, placed > 0,
            $"Placed {placed} {kindName} tag(s) in view '{plan.Name}'; {skipped.Count} skipped{(failed > 0 ? $", {failed} failed" : string.Empty)}.",
            plan, kind, tagType, toTag, skipped, warnings, diagnostics, sw.ElapsedMilliseconds);
    }

    private static SpatialElementTag? Create(Document doc, ViewPlan plan, Target target)
    {
        var uv = new UV(target.Head!.X, target.Head.Y);
        switch (target.Element)
        {
            case Room room:
                var id = target.Link != null ? new LinkElementId(target.Link.Id, room.Id) : new LinkElementId(room.Id);
                return doc.Create.NewRoomTag(id, uv, plan.Id);
            case Space space:
                return doc.Create.NewSpaceTag(space, uv, plan);
            case Area area:
                return doc.Create.NewAreaTag(plan, area, uv);
            default:
                return null;
        }
    }

    /// <summary>Orientation and leader. A failure here keeps the tag and says what Revit refused.</summary>
    private static void Finish(SpatialElementTag tag, Target target, SpatialTagOptions options, List<string> warnings)
    {
        if (options.Orientation != null)
        {
            try
            {
                tag.TagOrientation = options.Orientation switch
                {
                    "vertical" => SpatialElementTagOrientation.Vertical,
                    "model" => SpatialElementTagOrientation.Model,
                    _ => SpatialElementTagOrientation.Horizontal
                };
            }
            catch (Exception ex)
            {
                warnings.Add($"Tag {tag.Id.Value}: orientation {options.Orientation} was refused ({ex.Message}).");
            }
        }

        if (!options.AddLeader) return;
        try
        {
            tag.HasLeader = true;
            if (options.HasOffset && target.Point != null)
                tag.LeaderEnd = target.Point;
        }
        catch (Exception ex)
        {
            warnings.Add($"Tag {tag.Id.Value}: the leader could not be set ({ex.Message}).");
        }
    }

    private static List<Target>? ResolveTargets(
        UIDocument? uidoc, Document doc, ViewPlan plan, Dictionary<string, object?> args, SpatialTagOptions options,
        List<string> warnings, out string? error)
    {
        error = null;
        var problems = new List<string>();
        var linkedIds = LinkedTagTargetParser.Parse(args, problems);
        if (problems.Count > 0)
        {
            error = string.Join(" ", problems);
            return null;
        }

        var targets = new List<Target>();
        var useSelection = ToolArguments.GetBool(args, "useSelection");
        var tagAllInView = ToolArguments.GetBool(args, "tagAllInView");
        var linkInstanceId = ToolArguments.GetLong(args, "linkInstanceId");
        var elementIds = ToolArguments.GetLongArray(args, "elementIds");
        var notSpatial = 0;

        void AddHost(Element? element, long id)
        {
            if (element is SpatialElement spatial && KindOf(spatial) is { } kind)
                targets.Add(new Target { Element = spatial, Kind = kind, Key = SpatialTagPlanner.TaggedKey(0, spatial.Id.Value) });
            else if (element == null)
                problems.Add($"Element {id} was not found.");
            else
                notSpatial++;
        }

        foreach (var id in elementIds.Distinct())
            AddHost(doc.GetElement(new ElementId(id)), id);

        if (useSelection && uidoc != null)
        {
            foreach (var id in uidoc.Selection.GetElementIds())
                AddHost(doc.GetElement(id), id.Value);
            try
            {
                foreach (var reference in uidoc.Selection.GetReferences())
                    if (reference != null && reference.LinkedElementId != ElementId.InvalidElementId)
                        linkedIds.Add(new LinkedTagTargetId(reference.ElementId.Value, reference.LinkedElementId.Value));
            }
            catch (Exception swallowed)
            {
                Swallowed.Note(swallowed); // Revit gives no linked references for this selection.
            }
        }

        if (tagAllInView)
        {
            var kind = options.Kind ?? SpatialTagKind.Rooms;
            if (linkInstanceId > 0)
            {
                if (kind != SpatialTagKind.Rooms)
                {
                    error = "Only rooms can be tagged through a link (Revit has no linked space or area tags).";
                    return null;
                }
                var link = ResolveLink(doc, linkInstanceId, problems);
                if (link != null)
                    foreach (var element in new FilteredElementCollector(doc, plan.Id, link.Id)
                                 .OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType())
                        if (element is Room room)
                            targets.Add(new Target { Element = room, Link = link, Kind = SpatialTagKind.Rooms, Key = SpatialTagPlanner.TaggedKey(link.Id.Value, room.Id.Value) });
            }
            else
            {
                var category = kind switch
                {
                    SpatialTagKind.Spaces => BuiltInCategory.OST_MEPSpaces,
                    SpatialTagKind.Areas => BuiltInCategory.OST_Areas,
                    _ => BuiltInCategory.OST_Rooms
                };
                foreach (var element in new FilteredElementCollector(doc, plan.Id).OfCategory(category).WhereElementIsNotElementType())
                    if (element is SpatialElement spatial && KindOf(spatial) == kind)
                        targets.Add(new Target { Element = spatial, Kind = kind, Key = SpatialTagPlanner.TaggedKey(0, spatial.Id.Value) });
            }
        }

        foreach (var group in linkedIds.Distinct().GroupBy(id => id.LinkInstanceId))
        {
            var link = ResolveLink(doc, group.Key, problems);
            var linkDoc = link?.GetLinkDocument();
            if (link == null || linkDoc == null) continue;
            foreach (var id in group)
            {
                var element = linkDoc.GetElement(new ElementId(id.ElementId));
                if (element is Room room)
                    targets.Add(new Target { Element = room, Link = link, Kind = SpatialTagKind.Rooms, Key = id.Key });
                else if (element == null)
                    problems.Add($"Element {id.ElementId} was not found in the link '{link.Name}'.");
                else
                    notSpatial++;
            }
        }

        if (notSpatial > 0)
            warnings.Add($"{notSpatial} element(s) are not rooms, spaces or areas and were ignored (other elements take revit_place_tags).");
        warnings.AddRange(problems);

        if (elementIds.Length == 0 && !useSelection && !tagAllInView && linkedIds.Count == 0)
        {
            error = "Give elementIds, useSelection=true, tagAllInView=true (kind rooms | spaces | areas), or linkInstanceId with linkedElementIds.";
            return null;
        }
        if (targets.Count == 0)
            error = "No rooms, spaces or areas matched" + (tagAllInView ? $" in view '{plan.Name}'." : ".");
        return targets;
    }

    private static SpatialTagKind? KindOf(SpatialElement element) => element switch
    {
        Room => SpatialTagKind.Rooms,
        Space => SpatialTagKind.Spaces,
        Area => SpatialTagKind.Areas,
        _ => null
    };

    private static RevitLinkInstance? ResolveLink(Document doc, long linkInstanceId, List<string> problems)
    {
        if (doc.GetElement(new ElementId(linkInstanceId)) is not RevitLinkInstance link)
        {
            problems.Add($"{linkInstanceId} is not a Revit link instance in '{doc.Title}'.");
            return null;
        }
        if (link.GetLinkDocument() == null)
        {
            problems.Add($"The link '{link.Name}' is not loaded.");
            return null;
        }
        return link;
    }

    /// <summary>Skips an element that is on another level than the floor plan, or an area of another scheme.</summary>
    private static void CheckViewMatch(Document doc, ViewPlan plan, Target target)
    {
        if (target.Element is Area area)
        {
            var scheme = plan.AreaScheme;
            if (scheme != null && area.AreaScheme != null && area.AreaScheme.Id != scheme.Id)
                target.Skip = $"area scheme '{area.AreaScheme.Name}', the view shows '{scheme.Name}'";
            return;
        }

        var viewLevel = plan.GenLevel;
        if (viewLevel == null) return;
        var level = target.Element.Document.GetElement(target.Element.LevelId) as Level;
        if (level == null) return;
        if (target.Link == null)
        {
            if (level.Id != viewLevel.Id)
                target.Skip = $"on level '{level.Name}', the view shows '{viewLevel.Name}'";
            return;
        }

        var linkedElevation = target.Link.GetTotalTransform().OfPoint(new XYZ(0, 0, level.ProjectElevation)).Z;
        if (!SpatialTagPlanner.SameLevel(linkedElevation, viewLevel.ProjectElevation))
            target.Skip = $"on the link's level '{level.Name}', which is not the view's level '{viewLevel.Name}'";
    }

    /// <summary>The point the tag refers to, in host coordinates: the location point, or the centre of the extents when inside.</summary>
    private static XYZ? TagPoint(Target target, SpatialTagOptions options, out string? note)
    {
        note = null;
        if (target.Element.Location is not LocationPoint location) return null;
        var point = location.Point;
        if (options.Position == SpatialTagPosition.Center)
        {
            var box = target.Element.get_BoundingBox(null);
            if (box != null)
            {
                var center = new XYZ((box.Min.X + box.Max.X) / 2, (box.Min.Y + box.Max.Y) / 2, point.Z);
                if (IsInside(target.Element, center)) point = center;
                else note = "the centre of its extents is outside it, so the location point is used";
            }
        }
        return target.Link != null ? target.Link.GetTotalTransform().OfPoint(point) : point;
    }

    private static bool IsInside(SpatialElement element, XYZ point)
    {
        try
        {
            var lifted = point + XYZ.BasisZ * 0.5; // half a foot above the level, inside any room height
            return element switch
            {
                Room room => room.IsPointInRoom(lifted),
                Space space => space.IsPointInSpace(lifted),
                _ => false
            };
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Keys of the rooms, spaces and areas the view already tags.</summary>
    private static HashSet<string> TaggedInView(Document doc, ViewPlan plan)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in new FilteredElementCollector(doc).OfClass(typeof(SpatialElementTag)).OwnedByView(plan.Id))
        {
            try
            {
                switch (element)
                {
                    case RoomTag roomTag:
                        var tagged = roomTag.TaggedRoomId;
                        if (tagged == null) break;
                        if (tagged.LinkInstanceId != ElementId.InvalidElementId)
                            keys.Add(SpatialTagPlanner.TaggedKey(tagged.LinkInstanceId.Value, tagged.LinkedElementId.Value));
                        else if (tagged.HostElementId != ElementId.InvalidElementId)
                            keys.Add(SpatialTagPlanner.TaggedKey(0, tagged.HostElementId.Value));
                        break;
                    case SpaceTag spaceTag when spaceTag.Space != null:
                        keys.Add(SpatialTagPlanner.TaggedKey(0, spaceTag.Space.Id.Value));
                        break;
                    case AreaTag areaTag when areaTag.Area != null:
                        keys.Add(SpatialTagPlanner.TaggedKey(0, areaTag.Area.Id.Value));
                        break;
                }
            }
            catch (Exception swallowed)
            {
                Swallowed.Note(swallowed); // an orphaned tag tags nothing
            }
        }
        return keys;
    }

    private static FamilySymbol? ResolveTagType(Document doc, SpatialTagKind kind, Dictionary<string, object?> args, out string? error)
    {
        error = null;
        var category = kind switch
        {
            SpatialTagKind.Spaces => BuiltInCategory.OST_MEPSpaceTags,
            SpatialTagKind.Areas => BuiltInCategory.OST_AreaTags,
            _ => BuiltInCategory.OST_RoomTags
        };
        var types = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).OfCategory(category)
            .Cast<FamilySymbol>().OrderBy(t => t.FamilyName).ThenBy(t => t.Name).ToList();
        var label = SpatialTagPlanner.KindName(kind).TrimEnd('s');

        var typeId = ToolArguments.GetLong(args, "tagTypeId");
        if (typeId > 0)
        {
            var given = doc.GetElement(new ElementId(typeId)) as FamilySymbol;
            if (given == null || given.Category == null || given.Category.Id.Value != (long)category)
            {
                error = $"tagTypeId {typeId} is not a {label} tag type. {label} tag types: {string.Join(", ", types.Select(t => $"{t.Id.Value} '{t.FamilyName}: {t.Name}'").Take(20))}.";
                return null;
            }
            return given;
        }

        var name = ToolArguments.GetString(args, "tagTypeName");
        if (!string.IsNullOrWhiteSpace(name))
        {
            var index = SpatialTagPlanner.MatchTagType(types.Select(t => (t.FamilyName, t.Name)).ToList(), name, out var matchError);
            if (index < 0)
            {
                error = matchError;
                return null;
            }
            return types[index];
        }

        if (doc.GetElement(doc.GetDefaultFamilyTypeId(new ElementId(category))) is FamilySymbol fallback)
            return fallback;
        if (types.Count > 0) return types[0];
        error = $"The document has no {label} tag types: load a {label} tag family first.";
        return null;
    }

    private static McpToolResult Result(
        McpToolRequest request, bool success, string message, ViewPlan plan, SpatialTagKind kind, FamilySymbol tagType,
        List<Target> toTag, List<Target> skipped, List<string> warnings, object? diagnostics, long durationMs)
    {
        if (skipped.Count > MaxListedSkipped)
            warnings.Add($"Listed {MaxListedSkipped} of {skipped.Count} skipped elements.");
        return new McpToolResult
        {
            RequestId = request.RequestId,
            Success = success,
            Message = message,
            Warnings = warnings,
            Data = new
            {
                viewId = plan.Id.Value,
                viewName = plan.Name,
                kind = SpatialTagPlanner.KindName(kind),
                tagType = new { id = tagType.Id.Value, family = tagType.FamilyName, name = tagType.Name },
                count = toTag.Count,
                placedCount = toTag.Count(t => t.TagId != null),
                skippedCount = skipped.Count,
                items = toTag.Select(Describe).ToList(),
                skipped = skipped.Take(MaxListedSkipped).Select(Describe).ToList(),
                transactionDiagnostics = diagnostics
            },
            DurationMs = durationMs
        };
    }

    private static object Describe(Target target) => new
    {
        elementId = target.Element.Id.Value,
        linkInstanceId = target.Link?.Id.Value,
        key = target.Key,
        number = Safe(() => target.Element.Number),
        name = Safe(() => target.Element.Name),
        pointMm = target.Head == null ? null : new
        {
            x = Math.Round(target.Head.X * SpatialTagPlanner.FeetToMm, 1),
            y = Math.Round(target.Head.Y * SpatialTagPlanner.FeetToMm, 1)
        },
        tagId = target.TagId,
        status = target.Skip != null ? "skipped" : target.Error != null ? "failed" : target.TagId != null ? "placed" : "tag",
        reason = target.Skip ?? target.Error,
        note = target.Note
    };

    private static string Safe(Func<string> read)
    {
        try { return read() ?? string.Empty; }
        catch (Exception) { return string.Empty; }
    }

    private static McpToolResult Fail(McpToolRequest request, string message, List<string>? warnings = null) =>
        new() { RequestId = request.RequestId, Success = false, Message = message, Warnings = warnings ?? new List<string>() };
}
