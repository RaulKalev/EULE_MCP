using System.Globalization;
using Newtonsoft.Json.Linq;

namespace RevitMCP.Addin.Revisions;

/// <summary>A project revision as the revision tools see it, read from Revit (or built by a test).</summary>
public sealed class RevisionInfo
{
    public long Id { get; set; }
    public int SequenceNumber { get; set; }
    public string RevisionNumber { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string RevisionDate { get; set; } = string.Empty;
    public string IssuedTo { get; set; } = string.Empty;
    public string IssuedBy { get; set; } = string.Empty;
    public bool Issued { get; set; }
    /// <summary>Revit's RevisionVisibility name: Hidden, TagVisible or CloudAndTagVisible.</summary>
    public string Visibility { get; set; } = RevisionVisibilityNames.CloudAndTagVisible;
    /// <summary>The revision numbering sequence element, 0 when none.</summary>
    public long NumberingSequenceId { get; set; }

    /// <summary>"Seq 3 (B) 'For coordination'": how messages name a revision.</summary>
    public string Label =>
        $"Seq {SequenceNumber}" +
        (string.IsNullOrEmpty(RevisionNumber) ? string.Empty : $" ({RevisionNumber})") +
        (string.IsNullOrEmpty(Description) ? string.Empty : $" '{Description}'");
}

/// <summary>Revit's RevisionVisibility values and the spellings the tools accept for them.</summary>
public static class RevisionVisibilityNames
{
    public const string Hidden = "Hidden";
    public const string TagVisible = "TagVisible";
    public const string CloudAndTagVisible = "CloudAndTagVisible";

    /// <summary>Hidden | TagVisible | CloudAndTagVisible, or none / tag / cloud / cloudAndTag; null when not one of them.</summary>
    public static string? Normalize(string? value)
    {
        var key = (value ?? string.Empty).Trim().Replace(" ", string.Empty).Replace("_", string.Empty).ToLowerInvariant();
        return key switch
        {
            "hidden" or "none" => Hidden,
            "tagvisible" or "tag" or "tagonly" => TagVisible,
            "cloudandtagvisible" or "cloudandtag" or "cloud" or "visible" => CloudAndTagVisible,
            _ => null
        };
    }
}

/// <summary>
/// Finds the revisions an argument names. A number (or a numeric string) is an element id, else a sequence number; any
/// other string is a revision number (A, B, 3 in its own numbering), else a description. An object names one field:
/// {id}, {sequenceNumber}, {revisionNumber} or {description}. Pure.
/// </summary>
public static class RevisionMatcher
{
    public static (RevisionInfo? Revision, string? Problem) Resolve(JToken? reference, IReadOnlyList<RevisionInfo> revisions)
    {
        if (reference == null || reference.Type == JTokenType.Null)
            return (null, "A revision reference is empty.");

        if (reference is JObject obj)
        {
            if (obj["id"] is { } id && TryLong(id, out var idValue))
                return One(revisions.Where(r => r.Id == idValue).ToList(), $"id {idValue}");
            if (obj["revisionId"] is { } revisionId && TryLong(revisionId, out var revisionIdValue))
                return One(revisions.Where(r => r.Id == revisionIdValue).ToList(), $"id {revisionIdValue}");
            if (obj["sequenceNumber"] is { } seq && TryLong(seq, out var seqValue))
                return One(revisions.Where(r => r.SequenceNumber == seqValue).ToList(), $"sequence number {seqValue}");
            if (obj["revisionNumber"] is { } number && number.Type != JTokenType.Null)
            {
                var text = number.ToString().Trim();
                return One(revisions.Where(r => string.Equals(r.RevisionNumber, text, StringComparison.OrdinalIgnoreCase)).ToList(),
                    $"revision number '{text}'");
            }
            if (obj["description"] is { } description && description.Type != JTokenType.Null)
            {
                var text = description.ToString().Trim();
                return One(revisions.Where(r => string.Equals(r.Description.Trim(), text, StringComparison.OrdinalIgnoreCase)).ToList(),
                    $"description '{text}'");
            }
            return (null, $"Revision reference {obj.ToString(Newtonsoft.Json.Formatting.None)} names none of id, sequenceNumber, revisionNumber, description.");
        }

        var raw = reference.ToString().Trim();
        if (raw.Length == 0) return (null, "A revision reference is empty.");
        if (TryLong(reference, out var numeric))
        {
            var byId = revisions.Where(r => r.Id == numeric).ToList();
            if (byId.Count == 1) return (byId[0], null);
            var bySequence = revisions.Where(r => r.SequenceNumber == numeric).ToList();
            if (bySequence.Count == 1) return (bySequence[0], null);
            return (null, $"No revision has id or sequence number {numeric}. Use {{\"revisionNumber\": \"{raw}\"}} for a revision number.");
        }

        var byNumber = revisions.Where(r => string.Equals(r.RevisionNumber, raw, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byNumber.Count > 0) return One(byNumber, $"revision number '{raw}'");
        return One(revisions.Where(r => string.Equals(r.Description.Trim(), raw, StringComparison.OrdinalIgnoreCase)).ToList(),
            $"revision number or description '{raw}'");
    }

    /// <summary>Resolves each reference once; a revision named twice is kept once.</summary>
    public static (List<RevisionInfo> Revisions, List<string> Problems) ResolveAll(
        IEnumerable<JToken> references, IReadOnlyList<RevisionInfo> revisions)
    {
        var found = new List<RevisionInfo>();
        var problems = new List<string>();
        foreach (var reference in references)
        {
            var (revision, problem) = Resolve(reference, revisions);
            if (problem != null) problems.Add(problem);
            else if (found.All(r => r.Id != revision!.Id)) found.Add(revision!);
        }
        return (found, problems);
    }

    /// <summary>The revision a new cloud goes on when none is named: the last one in sequence that is not issued.</summary>
    public static RevisionInfo? LatestOpen(IEnumerable<RevisionInfo> revisions) =>
        revisions.Where(r => !r.Issued).OrderBy(r => r.SequenceNumber).LastOrDefault();

    private static (RevisionInfo?, string?) One(List<RevisionInfo> matches, string what)
    {
        if (matches.Count == 1) return (matches[0], null);
        if (matches.Count == 0) return (null, $"No revision has {what}.");
        return (null, $"{matches.Count} revisions have {what} ({string.Join(", ", matches.Select(m => $"id {m.Id} = {m.Label}"))}): name one by id.");
    }

    internal static bool TryLong(JToken token, out long value)
    {
        value = 0;
        if (token.Type == JTokenType.Integer) { value = token.Value<long>(); return true; }
        if (token.Type == JTokenType.Float)
        {
            var d = token.Value<double>();
            if (Math.Abs(d - Math.Round(d)) > 1e-9) return false;
            value = (long)Math.Round(d);
            return true;
        }
        return token.Type == JTokenType.String &&
               long.TryParse(token.Value<string>()!.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}

/// <summary>add (default), remove or set: how revit_set_sheet_revisions changes a sheet's additional revisions.</summary>
public static class SheetRevisionMode
{
    public const string Add = "add";
    public const string Remove = "remove";
    public const string Set = "set";

    public static string? Normalize(string? value)
    {
        var key = (value ?? string.Empty).Trim().ToLowerInvariant();
        return key switch
        {
            "" or "add" => Add,
            "remove" or "delete" => Remove,
            "set" or "replace" => Set,
            _ => null
        };
    }
}

/// <summary>A sheet's revisions: those added on the sheet (Revisions on Sheet) and those its views' clouds bring.</summary>
public sealed class SheetRevisionState
{
    public long SheetId { get; set; }
    public string SheetNumber { get; set; } = string.Empty;
    public List<long> Additional { get; set; } = new();
    public List<long> FromClouds { get; set; } = new();
}

/// <summary>What revit_set_sheet_revisions does to one sheet.</summary>
public sealed class SheetRevisionChange
{
    public long SheetId { get; set; }
    public string SheetNumber { get; set; } = string.Empty;
    public List<long> Before { get; set; } = new();
    public List<long> After { get; set; } = new();
    public List<long> Added { get; set; } = new();
    public List<long> Removed { get; set; } = new();
    public bool Changed => Added.Count > 0 || Removed.Count > 0;
    public List<string> Problems { get; set; } = new();
    public List<string> Notes { get; set; } = new();
}

/// <summary>
/// Plans the additional-revision list of a sheet. An issued revision is kept frozen, as the Revit UI does, so adding it
/// to or taking it off a sheet is refused with the way out (un-issue it with revit_edit_revisions first). A revision a cloud brings stays on the sheet
/// even when it is removed from the list; that is said, not refused. Pure.
/// </summary>
public static class SheetRevisionPlanner
{
    public static SheetRevisionChange Plan(
        SheetRevisionState sheet,
        string mode,
        IReadOnlyList<RevisionInfo> requested,
        IReadOnlyDictionary<long, RevisionInfo> all)
    {
        var change = new SheetRevisionChange
        {
            SheetId = sheet.SheetId,
            SheetNumber = sheet.SheetNumber,
            Before = sheet.Additional.Distinct().ToList()
        };
        var requestedIds = requested.Select(r => r.Id).Distinct().ToList();
        var after = mode switch
        {
            SheetRevisionMode.Remove => change.Before.Where(id => !requestedIds.Contains(id)).ToList(),
            SheetRevisionMode.Set => requestedIds.ToList(),
            _ => change.Before.Concat(requestedIds.Where(id => !change.Before.Contains(id))).ToList()
        };
        // Keep Revit's order: by sequence number.
        change.After = after.OrderBy(id => all.TryGetValue(id, out var r) ? r.SequenceNumber : int.MaxValue).ToList();
        change.Added = change.After.Where(id => !change.Before.Contains(id)).ToList();
        change.Removed = change.Before.Where(id => !change.After.Contains(id)).ToList();

        foreach (var id in change.Added.Concat(change.Removed))
            if (all.TryGetValue(id, out var revision) && revision.Issued)
                change.Problems.Add(
                    $"Sheet {sheet.SheetNumber}: revision {revision.Label} is issued, and issued revisions are kept frozen " +
                    $"(as in the Revit UI), so it is not {(change.Added.Contains(id) ? "added to" : "taken off")} a sheet. " +
                    "Un-issue it first with revit_edit_revisions issued=false.");

        foreach (var id in change.Removed.Where(sheet.FromClouds.Contains))
            change.Notes.Add($"Sheet {sheet.SheetNumber}: revision {Label(id, all)} stays on the sheet, because a revision cloud on the sheet or one of its views shows it.");
        foreach (var id in change.Added.Where(sheet.FromClouds.Contains))
            change.Notes.Add($"Sheet {sheet.SheetNumber}: revision {Label(id, all)} was already shown by a revision cloud; it is now also added on the sheet.");
        if (mode == SheetRevisionMode.Remove)
            foreach (var id in requestedIds.Where(id => !change.Before.Contains(id)))
                change.Notes.Add($"Sheet {sheet.SheetNumber}: revision {Label(id, all)} was not added on the sheet; nothing to remove." +
                                 (sheet.FromClouds.Contains(id) ? " A revision cloud shows it: delete or move the cloud to take it off." : string.Empty));
        return change;
    }

    private static string Label(long id, IReadOnlyDictionary<long, RevisionInfo> all) =>
        all.TryGetValue(id, out var r) ? r.Label : $"id {id}";
}

/// <summary>One entry of revit_edit_revisions: the revision and the fields to change (null = unchanged).</summary>
public sealed class RevisionEdit
{
    public JToken? Revision { get; set; }
    public string? Description { get; set; }
    public string? RevisionDate { get; set; }
    public string? IssuedTo { get; set; }
    public string? IssuedBy { get; set; }
    public string? Visibility { get; set; }
    public long? NumberingSequenceId { get; set; }
    public bool? Issued { get; set; }

    public static (List<RevisionEdit> Edits, List<string> Problems) Parse(JArray? entries)
    {
        var edits = new List<RevisionEdit>();
        var problems = new List<string>();
        if (entries == null || entries.Count == 0)
        {
            problems.Add("revisions is empty: give [{revision, description?, revisionDate?, issuedTo?, issuedBy?, visibility?, numberingSequenceId?, issued?}].");
            return (edits, problems);
        }
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i] is not JObject o)
            {
                problems.Add($"revisions[{i}] is not an object.");
                continue;
            }
            var edit = new RevisionEdit
            {
                Revision = o["revision"] ?? o["revisionId"] ?? o["id"],
                Description = Text(o, "description"),
                RevisionDate = Text(o, "revisionDate") ?? Text(o, "date"),
                IssuedTo = Text(o, "issuedTo"),
                IssuedBy = Text(o, "issuedBy"),
                Visibility = Text(o, "visibility"),
                Issued = o["issued"] is { Type: JTokenType.Boolean } b ? b.Value<bool>() : null
            };
            if (o["issued"] is { } issuedToken && issuedToken.Type is not (JTokenType.Boolean or JTokenType.Null))
                problems.Add($"revisions[{i}].issued must be true or false.");
            if (o["numberingSequenceId"] is { } seq && seq.Type != JTokenType.Null)
            {
                if (RevisionMatcher.TryLong(seq, out var seqId)) edit.NumberingSequenceId = seqId;
                else problems.Add($"revisions[{i}].numberingSequenceId must be an element id (revit_list_revision_numbering_sequences).");
            }
            if (edit.Revision == null || edit.Revision.Type == JTokenType.Null)
                problems.Add($"revisions[{i}] has no revision (an id, sequence number, revision number or description).");
            edits.Add(edit);
        }
        return (edits, problems);
    }

    private static string? Text(JObject o, string key) =>
        o[key] is { } token && token.Type != JTokenType.Null ? token.ToString() : null;
}

/// <summary>One field revit_edit_revisions changes.</summary>
public sealed class RevisionFieldChange
{
    public string Field { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
}

/// <summary>What revit_edit_revisions does to one revision, in the order Revit needs.</summary>
public sealed class RevisionEditPlan
{
    public RevisionInfo? Revision { get; set; }
    public List<RevisionFieldChange> Changes { get; set; } = new();
    /// <summary>The revision is issued and fields change: it is un-issued first, edited, then issued again (or left open).</summary>
    public bool UnlockFirst { get; set; }
    /// <summary>The issued state at the end, when it changes or the revision is unlocked for the edit; null leaves it.</summary>
    public bool? IssuedAfter { get; set; }
    public bool Changed => Changes.Count > 0 || (Revision != null && IssuedAfter.HasValue && IssuedAfter.Value != Revision.Issued);
    public List<string> Problems { get; set; } = new();

    public string? To(string field) => Changes.FirstOrDefault(c => c.Field == field)?.To;
}

/// <summary>
/// Plans revit_edit_revisions. Revit locks every field of an issued revision. Editing one therefore needs issued in the
/// same entry: true un-issues it, edits and issues it again; false leaves it open. Without it the entry is refused, so
/// an issued revision is never reopened by accident. Pure.
/// </summary>
public static class RevisionEditPlanner
{
    public const string FieldDescription = "description";
    public const string FieldRevisionDate = "revisionDate";
    public const string FieldIssuedTo = "issuedTo";
    public const string FieldIssuedBy = "issuedBy";
    public const string FieldVisibility = "visibility";
    public const string FieldNumberingSequence = "numberingSequenceId";

    public static List<RevisionEditPlan> Plan(
        IReadOnlyList<RevisionEdit> edits,
        IReadOnlyList<RevisionInfo> revisions,
        IReadOnlyCollection<long> numberingSequenceIds)
    {
        var plans = new List<RevisionEditPlan>();
        var seen = new HashSet<long>();
        foreach (var edit in edits)
        {
            var plan = new RevisionEditPlan();
            plans.Add(plan);
            if (edit.Revision == null || edit.Revision.Type == JTokenType.Null)
            {
                plan.Problems.Add("An entry has no revision.");
                continue;
            }
            var (revision, problem) = RevisionMatcher.Resolve(edit.Revision, revisions);
            if (revision == null)
            {
                plan.Problems.Add(problem!);
                continue;
            }
            plan.Revision = revision;
            if (!seen.Add(revision.Id))
                plan.Problems.Add($"Revision {revision.Label} is named in more than one entry: merge them.");

            Field(plan, FieldDescription, revision.Description, edit.Description);
            Field(plan, FieldRevisionDate, revision.RevisionDate, edit.RevisionDate);
            Field(plan, FieldIssuedTo, revision.IssuedTo, edit.IssuedTo);
            Field(plan, FieldIssuedBy, revision.IssuedBy, edit.IssuedBy);

            if (edit.Visibility != null)
            {
                var visibility = RevisionVisibilityNames.Normalize(edit.Visibility);
                if (visibility == null)
                    plan.Problems.Add($"Revision {revision.Label}: visibility '{edit.Visibility}' is not one of Hidden, TagVisible, CloudAndTagVisible.");
                else if (visibility != revision.Visibility)
                    plan.Changes.Add(new RevisionFieldChange { Field = FieldVisibility, From = revision.Visibility, To = visibility });
            }

            if (edit.NumberingSequenceId is { } sequenceId && sequenceId != revision.NumberingSequenceId)
            {
                if (!numberingSequenceIds.Contains(sequenceId))
                    plan.Problems.Add($"Revision {revision.Label}: numbering sequence {sequenceId} does not exist (revit_list_revision_numbering_sequences).");
                else
                    plan.Changes.Add(new RevisionFieldChange
                    {
                        Field = FieldNumberingSequence,
                        From = revision.NumberingSequenceId.ToString(CultureInfo.InvariantCulture),
                        To = sequenceId.ToString(CultureInfo.InvariantCulture)
                    });
            }

            if (revision.Issued && plan.Changes.Count > 0)
            {
                if (edit.Issued == null)
                    plan.Problems.Add(
                        $"Revision {revision.Label} is issued, so Revit locks its fields. Pass issued=true to un-issue it, edit it and issue it again, " +
                        "or issued=false to leave it open after the edit.");
                else
                {
                    plan.UnlockFirst = true;
                    plan.IssuedAfter = edit.Issued;
                }
            }
            else if (edit.Issued.HasValue && edit.Issued.Value != revision.Issued)
                plan.IssuedAfter = edit.Issued;
        }
        return plans;
    }

    private static void Field(RevisionEditPlan plan, string field, string current, string? wanted)
    {
        if (wanted == null) return;
        var to = wanted.Trim();
        if (!string.Equals(to, current ?? string.Empty, StringComparison.Ordinal))
            plan.Changes.Add(new RevisionFieldChange { Field = field, From = current ?? string.Empty, To = to });
    }
}

/// <summary>A point in a view's plane, in mm (the coordinates of revit_create_rectangle).</summary>
public readonly struct PlanePoint
{
    public PlanePoint(double x, double y)
    {
        X = x;
        Y = y;
    }

    public double X { get; }
    public double Y { get; }
}

/// <summary>One cloud of revit_create_revision_clouds before its element boxes are known.</summary>
public sealed class RevisionCloudSpec
{
    public int Index { get; set; }
    /// <summary>A rectangle or polygon given directly; null when the cloud goes around elements.</summary>
    public List<PlanePoint>? Points { get; set; }
    public List<long> AroundElementIds { get; set; } = new();
    /// <summary>Clearance around the elements, in mm on paper (scaled by the view scale in a model view).</summary>
    public double OffsetMm { get; set; } = RevisionCloudPlanner.DefaultOffsetMm;
    public string? Comments { get; set; }
    public string? Mark { get; set; }
}

/// <summary>
/// Parses and checks the outlines of revit_create_revision_clouds. A cloud is a rectangle {minX, minY, maxX, maxY}, a
/// polygon points=[{x, y}, ...] (closed automatically), or aroundElementIds=[...] with offsetMm of paper clearance.
/// Outlines are made clockwise in the view frame: Revit draws a cloud's arcs on the left of each curve, so a clockwise
/// loop gets the usual outward scallops (RevisionCloud.Create remarks). Pure.
/// </summary>
public static class RevisionCloudPlanner
{
    public const double DefaultOffsetMm = 5.0;
    /// <summary>Revit's short-curve tolerance is about 0.8 mm; an edge must be longer than this to be drawn.</summary>
    public const double MinimumEdgeMm = 1.0;

    public static (List<RevisionCloudSpec> Clouds, List<string> Problems) Parse(JArray? clouds)
    {
        var specs = new List<RevisionCloudSpec>();
        var problems = new List<string>();
        if (clouds == null || clouds.Count == 0)
        {
            problems.Add("clouds is empty: give [{minX, minY, maxX, maxY}] or [{points: [{x, y}, ...]}] or [{aroundElementIds: [...]}].");
            return (specs, problems);
        }

        for (var i = 0; i < clouds.Count; i++)
        {
            if (clouds[i] is not JObject o)
            {
                problems.Add($"clouds[{i}] is not an object.");
                continue;
            }
            var spec = new RevisionCloudSpec
            {
                Index = i,
                Comments = o["comments"] is { Type: not JTokenType.Null } c ? c.ToString() : null,
                Mark = o["mark"] is { Type: not JTokenType.Null } m ? m.ToString() : null
            };
            if (o["offsetMm"] is { Type: not JTokenType.Null } offset)
            {
                var value = offset.Value<double>();
                if (value < 0) problems.Add($"clouds[{i}].offsetMm must not be negative.");
                spec.OffsetMm = value;
            }

            var shapes = 0;
            if (o["points"] is JArray points)
            {
                shapes++;
                var list = new List<PlanePoint>();
                foreach (var p in points)
                {
                    if (p is JObject po && po["x"] != null && po["y"] != null)
                        list.Add(new PlanePoint(po["x"]!.Value<double>(), po["y"]!.Value<double>()));
                    else if (p is JArray pa && pa.Count >= 2)
                        list.Add(new PlanePoint(pa[0].Value<double>(), pa[1].Value<double>()));
                    else
                        problems.Add($"clouds[{i}].points has an entry that is not {{x, y}}.");
                }
                spec.Points = list;
            }
            var hasBox = o["minX"] != null || o["minY"] != null || o["maxX"] != null || o["maxY"] != null;
            if (hasBox)
            {
                shapes++;
                if (o["minX"] == null || o["minY"] == null || o["maxX"] == null || o["maxY"] == null)
                    problems.Add($"clouds[{i}] needs all of minX, minY, maxX, maxY for a rectangle.");
                else
                    spec.Points = Rectangle(o["minX"]!.Value<double>(), o["minY"]!.Value<double>(),
                        o["maxX"]!.Value<double>(), o["maxY"]!.Value<double>());
            }
            if (o["aroundElementIds"] is JArray around)
            {
                shapes++;
                foreach (var id in around)
                    if (RevisionMatcher.TryLong(id, out var value) && value > 0) spec.AroundElementIds.Add(value);
                    else problems.Add($"clouds[{i}].aroundElementIds has an entry that is not an element id.");
                spec.AroundElementIds = spec.AroundElementIds.Distinct().ToList();
                if (spec.AroundElementIds.Count == 0) problems.Add($"clouds[{i}].aroundElementIds is empty.");
            }

            if (shapes == 0)
                problems.Add($"clouds[{i}] has no outline: give minX/minY/maxX/maxY, points or aroundElementIds.");
            else if (shapes > 1)
                problems.Add($"clouds[{i}] gives more than one outline: use one of minX/minY/maxX/maxY, points, aroundElementIds.");
            else if (spec.Points != null && Check(spec.Points) is { } shapeProblem)
                problems.Add($"clouds[{i}]: {shapeProblem}");
            else if (spec.Points != null)
                spec.Points = Clockwise(Clean(spec.Points));
            specs.Add(spec);
        }
        return (specs, problems);
    }

    /// <summary>A rectangle, clockwise from its lower-left corner.</summary>
    public static List<PlanePoint> Rectangle(double minX, double minY, double maxX, double maxY) =>
        new()
        {
            new PlanePoint(Math.Min(minX, maxX), Math.Min(minY, maxY)),
            new PlanePoint(Math.Min(minX, maxX), Math.Max(minY, maxY)),
            new PlanePoint(Math.Max(minX, maxX), Math.Max(minY, maxY)),
            new PlanePoint(Math.Max(minX, maxX), Math.Min(minY, maxY))
        };

    /// <summary>The paper clearance in view mm: times the view scale in a model view, as is on a sheet or a drafting view at 1:1.</summary>
    public static double ViewOffset(double paperMm, int viewScale, bool isSheet) =>
        isSheet || viewScale <= 0 ? paperMm : paperMm * viewScale;

    /// <summary>The rectangle around boxes (minX, minY, maxX, maxY in view mm), grown by the offset on every side.</summary>
    public static List<PlanePoint>? AroundBoxes(IEnumerable<(double MinX, double MinY, double MaxX, double MaxY)> boxes, double offset)
    {
        var list = boxes.ToList();
        if (list.Count == 0) return null;
        return Rectangle(list.Min(b => b.MinX) - offset, list.Min(b => b.MinY) - offset,
            list.Max(b => b.MaxX) + offset, list.Max(b => b.MaxY) + offset);
    }

    /// <summary>Why the outline cannot become a cloud, or null.</summary>
    public static string? Check(IReadOnlyList<PlanePoint> points)
    {
        var clean = Clean(points);
        if (clean.Count < 3) return "an outline needs at least 3 distinct points.";
        for (var i = 0; i < clean.Count; i++)
        {
            var a = clean[i];
            var b = clean[(i + 1) % clean.Count];
            if (Distance(a, b) < MinimumEdgeMm)
                return $"the edge from ({a.X:0.#}, {a.Y:0.#}) to ({b.X:0.#}, {b.Y:0.#}) is shorter than {MinimumEdgeMm} mm.";
        }
        if (Math.Abs(SignedArea(clean)) < MinimumEdgeMm * MinimumEdgeMm) return "the outline has no area (its points are in a line).";
        if (SelfIntersects(clean)) return "the outline crosses itself.";
        return null;
    }

    /// <summary>Drops a repeated closing point and consecutive duplicates.</summary>
    public static List<PlanePoint> Clean(IReadOnlyList<PlanePoint> points)
    {
        var result = new List<PlanePoint>();
        foreach (var p in points)
            if (result.Count == 0 || Distance(result[result.Count - 1], p) > 1e-6) result.Add(p);
        while (result.Count > 1 && Distance(result[0], result[result.Count - 1]) <= 1e-6) result.RemoveAt(result.Count - 1);
        return result;
    }

    public static List<PlanePoint> Clockwise(List<PlanePoint> points)
    {
        if (SignedArea(points) <= 0) return points;
        var reversed = new List<PlanePoint>(points);
        reversed.Reverse();
        return reversed;
    }

    /// <summary>Shoelace area: positive when counter-clockwise.</summary>
    public static double SignedArea(IReadOnlyList<PlanePoint> points)
    {
        var sum = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return sum / 2;
    }

    private static bool SelfIntersects(IReadOnlyList<PlanePoint> points)
    {
        var n = points.Count;
        for (var i = 0; i < n; i++)
            for (var j = i + 1; j < n; j++)
            {
                if (j == i + 1 || (i == 0 && j == n - 1)) continue;   // neighbours share a point
                if (SegmentsCross(points[i], points[(i + 1) % n], points[j], points[(j + 1) % n])) return true;
            }
        return false;
    }

    private static bool SegmentsCross(PlanePoint a, PlanePoint b, PlanePoint c, PlanePoint d)
    {
        double Cross(PlanePoint o, PlanePoint p, PlanePoint q) => (p.X - o.X) * (q.Y - o.Y) - (p.Y - o.Y) * (q.X - o.X);
        var d1 = Cross(c, d, a);
        var d2 = Cross(c, d, b);
        var d3 = Cross(a, b, c);
        var d4 = Cross(a, b, d);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }

    private static double Distance(PlanePoint a, PlanePoint b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
