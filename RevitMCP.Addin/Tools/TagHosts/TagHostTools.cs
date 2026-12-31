using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.Services;
using RevitMCP.Addin.Tagging;
using RevitMCP.Addin.Transactions;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools.TagHosts;

/// <summary>Registers the tag host tools. Called once from App.OnStartup.</summary>
public static class TagHostToolRegistration
{
    public static void Register(ExternalEventHandler handler)
    {
        handler.RegisterTool(new PreviewSetTagHostsTool());
        handler.RegisterTool(new SetTagHostsTool());
    }
}

/// <summary>revit_preview_set_tag_hosts: the hosts a tag has, and Revit's own answer to the change, rolled back.</summary>
public sealed class PreviewSetTagHostsTool : IRevitMcpTool
{
    public const string ToolName = "revit_preview_set_tag_hosts";
    public string Name => ToolName;

    public string Description =>
        "Previews revit_set_tag_hosts, with the same arguments. Has Revit make the change and rolls it back, so a host " +
        "Revit refuses is known beforehand. Per tag: its hosts now, the hosts added and removed, the tag text before and " +
        "after, and the problems. With only tags given it lists their hosts, leader settings and free leader ends (model mm).";

    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(TagHostExecutor.Execute(uiapp, request, TagHostRun.Preview, cancellationToken));
}

/// <summary>revit_set_tag_hosts: Revit's Add/Remove Host, one tag pointing at several elements, and the tag's leaders.</summary>
public sealed class SetTagHostsTool : IRevitMcpTool, IApprovalSummaryTool
{
    public const string ToolName = "revit_set_tag_hosts";
    public string Name => ToolName;

    public string Description =>
        "Adds hosts to existing tags or removes them (Revit's Add/Remove Host), so that one tag points at several " +
        "elements, each with its own leader, and sets the leaders of any tag. tagId with addElementIds / removeElementIds, and addLinkedElements / " +
        "removeLinkedElements (\"link:<instance>:<id>\") for elements of a linked model; useSelection=true adds the " +
        "selected elements to the selected tag; items=[{tagId, addElementIds?, removeElementIds?, addLinkedElements?, " +
        "removeLinkedElements?, leaders?, leaderEndCondition?, leaderEnds?, mergeElbows?}] edits several tags. leaders " +
        "all | one | none, leaderEndCondition Attached | Free and mergeElbows set the leaders (left out: kept), also of " +
        "several tags at once with tagIds or selected tags. leaderEnds=[{elementId? | linkedElement?, xMm?, yMm?, zMm?}] " +
        "puts free leader ends at model points. A tag by category takes hosts of its own category. Each tag is " +
        "all or nothing: when Revit refuses one host, that tag is left as it was and the host is named. A tag keeps at " +
        "least one host. Requires approval; one transaction, one undo. Run revit_preview_set_tag_hosts first.";

    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(TagHostExecutor.Execute(uiapp, request, TagHostRun.Apply, cancellationToken));

    public string? BuildApprovalSummary(UIApplication uiapp, McpToolRequest request)
    {
        var plan = TagHostExecutor.Execute(uiapp, request, TagHostRun.Summary, CancellationToken.None);
        return plan.Success ? plan.Message : null;
    }
}

internal enum TagHostRun
{
    /// <summary>The plan only, for the approval prompt: Revit is not asked.</summary>
    Summary,
    /// <summary>The change is made and rolled back.</summary>
    Preview,
    Apply
}

internal static class TagHostExecutor
{
    private const int MaxListedHosts = 100;
    private const double FeetToMm = 304.8;

    private sealed class TagWork
    {
        public long TagId;
        public IndependentTag? Tag;
        public View? View;
        public TagHostEdit Edit = null!;
        public TagHostPlan Plan = new();
        public List<string> Before = new();
        public string? TextBefore;
        /// <summary>Hosts and other things that stop this tag's edit; any entry leaves the tag as it was.</summary>
        public List<(string? Host, string Reason)> Problems = new();
        public List<string> Notes = new();
        public bool Done;
        // Read after the change, inside the transaction.
        public List<string>? After;
        public string? TextAfter;
        public object? LeadersAfter;

        public bool Changes => Plan.ToAdd.Count > 0 || Plan.ToRemove.Count > 0 || Edit.ChangesLeaders;
        public bool Ready => Tag != null && Problems.Count == 0 && Changes;
    }

    /// <summary>Ends a transaction in which no tag was changed, so that it leaves no undo step.</summary>
    private sealed class NothingChangedException : Exception
    {
        public NothingChangedException() : base("No tag was changed.") { }
    }

    public static McpToolResult Execute(UIApplication uiapp, McpToolRequest request, TagHostRun run, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var documentTarget = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (documentTarget == null) return documentFailure!;
        var doc = documentTarget.Document;
        var uidoc = ToolDocument.UiDocumentOf(uiapp, documentTarget);
        var args = request.Arguments;
        var useSelection = ToolArguments.GetBool(args, "useSelection");
        if (useSelection && uidoc == null)
            return ToolDocument.ActiveRequired(request, "useSelection", doc.Title);

        var warnings = new List<string>();
        var edits = ReadEdits(uidoc, doc, args, useSelection, warnings, out var error);
        if (edits == null) return Fail(request, error!, warnings);

        var links = new LinkHosts(doc);
        var work = edits.Select(edit => Prepare(doc, edit, links, cancellationToken)).ToList();
        var listOnly = edits.All(e => !e.HasAnything);
        if (listOnly && run != TagHostRun.Preview)
            return Fail(request, "Nothing to change: give addElementIds, removeElementIds, addLinkedElements, removeLinkedElements, leaders, leaderEndCondition, leaderEnds, mergeElbows, useSelection or items.", warnings);

        var ready = work.Where(w => w.Ready).ToList();
        if (run == TagHostRun.Summary)
            return new McpToolResult { RequestId = request.RequestId, Success = ready.Count > 0, Message = Summary(ready, work.Count) };

        if (listOnly)
        {
            sw.Stop();
            var found = work.Count(w => w.Tag != null);
            return Result(request, found > 0, $"Listed the hosts and leaders of {found} tag(s); give hosts or leader settings to plan a change.", doc, work, run, null, warnings, null, sw.ElapsedMilliseconds);
        }

        string? trialNote = null;
        object? diagnostics = null;
        if (run == TagHostRun.Preview)
        {
            trialNote = ready.Count == 0 ? "No trial run: no tag can be changed." : Trial(doc, ready, cancellationToken);
        }
        else if (ready.Count > 0)
        {
            var nothingChanged = false;
            var (success, transaction) = RevitTransactionRunner.Run(doc, "Revit MCP - Tag Hosts", () =>
            {
                ApplyAll(doc, ready, cancellationToken);
                nothingChanged = ready.All(w => !w.Done);
                if (nothingChanged) throw new NothingChangedException();
            });
            if (!nothingChanged) diagnostics = transaction;
            if (!success && !nothingChanged)
            {
                sw.Stop();
                return new McpToolResult
                {
                    RequestId = request.RequestId,
                    Success = false,
                    Message = transaction.OriginalError ?? "Transaction failed; no tag was changed.",
                    Warnings = warnings,
                    Data = new { transactionDiagnostics = transaction },
                    DurationMs = sw.ElapsedMilliseconds
                };
            }
        }
        sw.Stop();

        // A tag Revit refused has a problem by now.
        var good = ready.Where(w => w.Problems.Count == 0).ToList();
        var blocked = work.Count(w => w.Problems.Count > 0);
        var unchanged = work.Count - good.Count - blocked;
        var added = good.Sum(w => w.Plan.ToAdd.Count);
        var removed = good.Sum(w => w.Plan.ToRemove.Count);
        var first = work.FirstOrDefault(w => w.Problems.Count > 0);
        var why = first == null ? string.Empty : $"tag {first.TagId}: {first.Problems[0].Host} {first.Problems[0].Reason}".Replace(":  ", ": ").TrimEnd('.');
        var what = string.Join(", ", new[]
        {
            added + removed > 0 ? $"{added} host(s) added, {removed} removed" : null,
            good.Any(w => w.Edit.ChangesLeaders) ? "leaders set" : null
        }.Where(p => p != null));
        var message = $"{(run == TagHostRun.Preview ? "Preview: would change" : "Changed")} {good.Count} tag(s){(what.Length > 0 ? $": {what}" : string.Empty)}" +
                      $"{(unchanged > 0 ? $"; {unchanged} tag(s) already as asked" : string.Empty)}" +
                      $"{(blocked > 0 ? $"; {blocked} tag(s) left as they were, {why}" : string.Empty)}.";
        return Result(request, good.Count > 0 || blocked == 0, message, doc, work, run, trialNote, warnings, diagnostics, sw.ElapsedMilliseconds);
    }

    // ── Input ────────────────────────────────────────────────────────────────

    private static List<TagHostEdit>? ReadEdits(
        UIDocument? uidoc, Document doc, Dictionary<string, object?> args, bool useSelection, List<string> warnings, out string? error)
    {
        var tagIds = ToolArguments.GetLongArray(args, "tagIds").Where(id => id > 0).ToList();
        if (args.TryGetValue("items", out var items) && HasItems(items))
        {
            if (useSelection || tagIds.Count > 0 || ToolArguments.GetLong(args, "tagId") > 0)
            {
                error = "Give items, or tagId / tagIds / useSelection, not both.";
                return null;
            }
            return TagHostPlanner.ParseItems(items, out error);
        }

        var edit = TagHostPlanner.ParseEdit(args, string.Empty, out error);
        if (edit == null) return null;
        if (edit.TagId > 0) tagIds.Insert(0, edit.TagId);
        if (useSelection) AddSelection(uidoc!, doc, edit, tagIds, warnings);
        tagIds = tagIds.Distinct().ToList();
        if (tagIds.Count == 0)
        {
            error = "Give tagId, tagIds, items, or useSelection=true with a tag selected.";
            return null;
        }
        if (tagIds.Count > 1) return TagHostPlanner.ForTags(edit, tagIds, out error);
        edit.TagId = tagIds[0];
        return new List<TagHostEdit> { edit };
    }

    private static bool HasItems(object? items) => items switch
    {
        null => false,
        string s => s.Trim().Length > 0,
        Newtonsoft.Json.Linq.JArray array => array.Count > 0,
        Newtonsoft.Json.Linq.JValue value => value.Value != null && value.ToString().Trim().Length > 0,
        _ => true
    };

    /// <summary>The selected tags (unless the call names them) and the selected elements, also those Tab-selected in a link.</summary>
    private static void AddSelection(UIDocument uidoc, Document doc, TagHostEdit edit, List<long> tagIds, List<string> warnings)
    {
        var tags = new List<long>();
        var hosts = new List<string>();
        foreach (var id in uidoc.Selection.GetElementIds())
        {
            var element = doc.GetElement(id);
            if (element is IndependentTag) tags.Add(id.Value);
            else if (element != null) hosts.Add(TagHostPlanner.HostKey(id.Value));
        }
        try
        {
            foreach (var reference in uidoc.Selection.GetReferences())
                if (reference != null && reference.LinkedElementId != ElementId.InvalidElementId)
                {
                    hosts.Add(TagHostPlanner.LinkKey(reference.ElementId.Value, reference.LinkedElementId.Value));
                    // An element picked inside a link can also put the link instance itself into the selection.
                    hosts.Remove(TagHostPlanner.HostKey(reference.ElementId.Value));
                }
        }
        catch (Exception swallowed) { Swallowed.Note(swallowed); } // Revit gives no linked references for this selection.

        if (tagIds.Count == 0) tagIds.AddRange(tags);
        else if (tags.Any(t => !tagIds.Contains(t)))
            warnings.Add("Other selected tags were ignored: the call names the tags to change.");

        foreach (var key in hosts.Distinct().Where(k => !edit.Add.Contains(k) && !edit.Remove.Contains(k)))
            edit.Add.Add(key);
    }

    // ── Plan ─────────────────────────────────────────────────────────────────

    private static TagWork Prepare(Document doc, TagHostEdit edit, LinkHosts links, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var work = new TagWork { TagId = edit.TagId, Edit = edit };
        var element = doc.GetElement(new ElementId(edit.TagId));
        if (element is not IndependentTag tag)
        {
            work.Problems.Add((null, element switch
            {
                null => "tag not found",
                SpatialElementTag => "a room, space or area tag has one host; Revit has no Add Host for it",
                _ => $"element {edit.TagId} is not a tag"
            }));
            return work;
        }

        work.Tag = tag;
        work.View = doc.GetElement(tag.OwnerViewId) as View;
        work.TextBefore = Text(tag);
        try { work.Before = Hosts(tag); }
        catch (Exception ex)
        {
            work.Problems.Add((null, $"Revit cannot read the tag's hosts: {ex.Message}"));
            return work;
        }
        if (!edit.HasAnything) return work;

        work.Plan = TagHostPlanner.Plan(work.Before, edit);
        if (work.Plan.Error != null) work.Problems.Add((null, work.Plan.Error));
        if (work.Plan.AlreadyHosts.Count > 0) work.Notes.Add($"already hosts: {string.Join(", ", work.Plan.AlreadyHosts)}");
        if (work.Plan.NotHosts.Count > 0) work.Notes.Add($"not hosts, so not removed: {string.Join(", ", work.Plan.NotHosts)}");
        if (!work.Changes) return work;

        if (doc.IsWorkshared && OwnershipReader.EditBlock(doc, tag.Id) is { } block) work.Problems.Add((null, block));
        if (tag.GroupId != ElementId.InvalidElementId)
            work.Problems.Add((null, "the tag is in a group: change it in Revit's group edit mode"));
        var showsLeaders = edit.Leaders != null ? edit.Leaders != TagHostPlanner.LeadersNone : tag.HasLeader;
        if (edit.LeaderEndCondition != null && !showsLeaders)
            work.Problems.Add((null, "the tag shows no leader, so it has no leader end: pass leaders=all as well"));
        if (work.Plan.ToAdd.Count == 0) return work;

        if (edit.Leaders == null && !showsLeaders)
            work.Notes.Add("the tag shows no leaders, so nothing points at the added hosts: leaders=all draws one to each");
        if (tag.MultiReferenceAnnotationId != ElementId.InvalidElementId)
            work.Problems.Add((null, "the tag belongs to a multi-reference annotation, which sets its hosts"));
        if (tag.IsMaterialTag)
            work.Problems.Add((null, "a material tag points at faces, not elements: use Add/Remove Host in Revit"));
        foreach (var key in work.Plan.ToAdd)
            if (links.Resolve(key, work.View, out var problem) == null)
                work.Problems.Add((key, problem!));
        return work;
    }

    /// <summary>Turns host keys into elements, and checks that the tag's view shows them.</summary>
    private sealed class LinkHosts
    {
        private readonly Document _doc;
        private readonly Dictionary<(long View, long Link), HashSet<long>?> _visible = new();

        public LinkHosts(Document doc) => _doc = doc;

        public TagTarget? Resolve(string key, View? view, out string? problem)
        {
            problem = null;
            if (!TagHostPlanner.TryParseKey(key, out var linkInstanceId, out var elementId))
            {
                problem = "not an element id";
                return null;
            }

            if (linkInstanceId == null)
            {
                var element = _doc.GetElement(new ElementId(elementId));
                if (element == null) problem = "element not found";
                else if (element is ElementType) problem = "an element type, not an element";
                else if (view != null && element.get_BoundingBox(view) == null) problem = $"not visible in the tag's view '{view.Name}'";
                return problem == null ? TagTarget.Host(element) : null;
            }

            if (_doc.GetElement(new ElementId(linkInstanceId.Value)) is not RevitLinkInstance link)
            {
                problem = $"{linkInstanceId} is not a Revit link instance";
                return null;
            }
            var linkDoc = link.GetLinkDocument();
            if (linkDoc == null)
            {
                problem = $"the link '{link.Name}' is not loaded";
                return null;
            }
            var linked = linkDoc.GetElement(new ElementId(elementId));
            if (linked == null) problem = $"element not found in the link '{link.Name}'";
            else if (view != null && VisibleIn(view, link) is { } visible && !visible.Contains(elementId)) problem = $"not visible in the tag's view '{view.Name}'";
            return problem == null ? TagTarget.Linked(link, linked) : null;
        }

        /// <summary>The link's elements the view shows; null when Revit cannot say.</summary>
        private HashSet<long>? VisibleIn(View view, RevitLinkInstance link)
        {
            var cacheKey = (view.Id.Value, link.Id.Value);
            if (_visible.TryGetValue(cacheKey, out var known)) return known;
            HashSet<long>? ids = null;
            try
            {
                ids = new HashSet<long>(new FilteredElementCollector(_doc, view.Id, link.Id).ToElementIds().Select(id => id.Value));
            }
            catch (Exception swallowed) { Swallowed.Note(swallowed); }
            _visible[cacheKey] = ids;
            return ids;
        }
    }

    // ── Change ───────────────────────────────────────────────────────────────

    /// <summary>Has Revit make the change in a transaction that is always rolled back. Returns a note on the run.</summary>
    private static string Trial(Document doc, List<TagWork> ready, CancellationToken cancellationToken)
    {
        if (doc.IsReadOnly || doc.IsModifiable)
            return "No trial run: the document is read-only or has an open transaction. Revit was not asked whether it takes the hosts.";

        using var transaction = new Transaction(doc, "Revit MCP - Tag Hosts (preview, rolled back)");
        RollBackOnErrorPreprocessor.Attach(transaction, new List<string>());
        if (transaction.Start() != TransactionStatus.Started)
            return "No trial run: Revit did not start a transaction. Revit was not asked whether it takes the hosts.";
        try
        {
            ApplyAll(doc, ready, cancellationToken);
        }
        finally
        {
            if (transaction.GetStatus() == TransactionStatus.Started) transaction.RollBack();
        }
        return "Trial run rolled back: the model is unchanged.";
    }

    private static void ApplyAll(Document doc, List<TagWork> ready, CancellationToken cancellationToken)
    {
        var links = new LinkHosts(doc);
        foreach (var work in ready)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var sub = new SubTransaction(doc);
            sub.Start();
            try { ApplyOne(work, links); }
            catch (Exception ex) when (ex is not OperationCanceledException) { work.Problems.Add((null, ex.Message)); }

            if (work.Problems.Count > 0) sub.RollBack();
            else work.Done = sub.Commit() == TransactionStatus.Committed;
            if (!work.Done && work.Problems.Count == 0) work.Problems.Add((null, "Revit did not keep the change"));
        }

        // Tag texts and leaders follow the new hosts only after a regeneration.
        if (ready.All(w => !w.Done)) return;
        try { doc.Regenerate(); }
        catch (Exception swallowed) { Swallowed.Note(swallowed); }
        foreach (var work in ready.Where(w => w.Done))
        {
            try { work.After = Hosts(work.Tag!); }
            catch (Exception swallowed) { Swallowed.Note(swallowed); }
            work.TextAfter = Text(work.Tag!);
            work.LeadersAfter = Leaders(work.Tag!);
        }
    }

    private static void ApplyOne(TagWork work, LinkHosts links)
    {
        var tag = work.Tag!;
        // One host per call: Revit's exception does not say which reference of a list it refused.
        foreach (var key in work.Plan.ToAdd)
        {
            var target = links.Resolve(key, null, out var problem);
            if (target == null)
            {
                work.Problems.Add((key, problem!));
                continue;
            }
            try { tag.AddReferences(new List<Reference> { target.CreateReference() }); }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                work.Problems.Add((key, Refusal(tag, target, ex)));
            }
        }
        if (work.Problems.Count > 0) return;

        // Hosts first, then removals: the tag never runs out of hosts in between.
        if (work.Plan.ToRemove.Count > 0)
        {
            var remove = new HashSet<string>(work.Plan.ToRemove);
            tag.RemoveReferences(tag.GetTaggedReferences().Where(r => remove.Contains(KeyOf(r))).ToList());
        }

        var hosts = Hosts(tag);
        foreach (var key in work.Plan.ToAdd.Where(k => !hosts.Contains(k))) work.Problems.Add((key, "Revit took the host but the tag does not list it"));
        foreach (var key in work.Plan.ToRemove.Where(hosts.Contains)) work.Problems.Add((key, "Revit kept the host"));
        if (work.Problems.Count > 0) return;

        if (work.Edit.Leaders is { } leaders)
            tag.LeadersPresentationMode = leaders switch
            {
                TagHostPlanner.LeadersOne => LeadersPresentationMode.ShowOnlyOne,
                TagHostPlanner.LeadersNone => LeadersPresentationMode.HideAll,
                _ => LeadersPresentationMode.ShowAll
            };
        ApplyLeaderEnds(work);
        if (work.Problems.Count > 0) return;
        if (work.Edit.MergeElbows is { } merge && tag.MergeElbows != merge) tag.MergeElbows = merge;
        if (work.Plan.ToRemove.Count > 0) SmartTagMarkerStorage.KeepReferencedElement(tag, FirstHostElement(hosts));
    }

    /// <summary>Attached or free leader ends, then the points of the free ones.</summary>
    private static void ApplyLeaderEnds(TagWork work)
    {
        if (work.Edit.LeaderEndCondition == null) return;
        var tag = work.Tag!;
        var condition = work.Edit.LeaderEndCondition == TagHostPlanner.EndFree ? LeaderEndCondition.Free : LeaderEndCondition.Attached;
        if (tag.LeaderEndCondition != condition)
        {
            if (!tag.CanLeaderEndConditionBeAssigned(condition))
            {
                work.Problems.Add((null, $"Revit does not let this tag have {condition} leader ends"));
                return;
            }
            tag.LeaderEndCondition = condition;
        }
        if (work.Plan.LeaderEnds.Count == 0) return;

        // Revit gives the new ends, whose left-out coordinates are kept, only after a regeneration.
        tag.Document.Regenerate();
        var references = tag.GetTaggedReferences();
        foreach (var pair in work.Plan.LeaderEnds)
        {
            var reference = references.First(r => KeyOf(r) == pair.Key);
            var now = LeaderEnd(tag, reference) ?? tag.TagHeadPosition;
            var to = new XYZ(
                pair.Value.XMm / FeetToMm ?? now.X,
                pair.Value.YMm / FeetToMm ?? now.Y,
                pair.Value.ZMm / FeetToMm ?? now.Z);
            try { tag.SetLeaderEnd(reference, to); }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                work.Problems.Add((pair.Key, $"its leader end cannot be set: {ex.Message}"));
            }
        }
    }

    /// <summary>Revit's message does not name the cause; a category that differs from the tag's other hosts is the usual one.</summary>
    private static string Refusal(IndependentTag tag, TagTarget target, Exception ex)
    {
        var category = target.Element.Category?.Name ?? "no category";
        return $"Revit refused it as a host of a '{tag.Category?.Name}' tag (the element is '{category}'): {ex.Message}";
    }

    // ── Reads ────────────────────────────────────────────────────────────────

    /// <summary>The tag's hosts as keys, each once (a tag can point at several parts of one element).</summary>
    private static List<string> Hosts(IndependentTag tag) =>
        tag.GetTaggedReferences().Where(r => r != null).Select(KeyOf).Distinct().ToList();

    private static string KeyOf(Reference reference) =>
        reference.LinkedElementId != ElementId.InvalidElementId
            ? TagHostPlanner.LinkKey(reference.ElementId.Value, reference.LinkedElementId.Value)
            : TagHostPlanner.HostKey(reference.ElementId.Value);

    private static ElementId FirstHostElement(IEnumerable<string> keys)
    {
        foreach (var key in keys)
            if (TagHostPlanner.TryParseKey(key, out var link, out var id) && link == null)
                return new ElementId(id);
        return ElementId.InvalidElementId;
    }

    /// <summary>The text the tag shows; null for tags whose text Revit does not give (hosts in a link).</summary>
    private static string? Text(IndependentTag tag)
    {
        try { return tag.TagText; }
        catch (Exception) { return null; }
    }

    /// <summary>The free end of the leader to one host; null when it has none (attached, or not shown).</summary>
    private static XYZ? LeaderEnd(IndependentTag tag, Reference reference)
    {
        try { return tag.GetLeaderEnd(reference); }
        catch (Autodesk.Revit.Exceptions.ApplicationException) { return null; }
    }

    private static object? Leaders(IndependentTag tag)
    {
        try
        {
            var ends = !tag.HasLeader || tag.LeaderEndCondition != LeaderEndCondition.Free
                ? null
                : tag.GetTaggedReferences().Take(MaxListedHosts)
                    .Select(r => (Key: KeyOf(r), End: LeaderEnd(tag, r)))
                    .Where(e => e.End != null)
                    .Select(e => new
                    {
                        host = e.Key,
                        xMm = Math.Round(e.End!.X * FeetToMm, 1),
                        yMm = Math.Round(e.End.Y * FeetToMm, 1),
                        zMm = Math.Round(e.End.Z * FeetToMm, 1)
                    }).ToList();
            return new
            {
                hasLeader = tag.HasLeader,
                presentation = tag.LeadersPresentationMode.ToString(),
                leaderEndCondition = tag.LeaderEndCondition.ToString(),
                leaderEnds = ends,
                mergeElbows = tag.MergeElbows
            };
        }
        catch (Exception) { return null; }
    }

    // ── Output ───────────────────────────────────────────────────────────────

    private static string Summary(List<TagWork> ready, int total)
    {
        if (ready.Count == 0) return "No tag can be changed.";
        var parts = new List<string>();
        var added = ready.Sum(w => w.Plan.ToAdd.Count);
        var removed = ready.Sum(w => w.Plan.ToRemove.Count);
        if (added > 0) parts.Add($"add {added} host(s)");
        if (removed > 0) parts.Add($"remove {removed} host(s)");
        if (ready.Any(w => w.Edit.ChangesLeaders)) parts.Add(LeaderSummary(ready.Select(w => w.Edit).ToList()));
        var first = ready[0];
        var where = ready.Count == 1
            ? $"tag {first.TagId}{(string.IsNullOrEmpty(first.TextBefore) ? string.Empty : $" '{first.TextBefore}'")} in view '{first.View?.Name}'"
            : $"{ready.Count} tags";
        var text = $"{string.Join(", ", parts)}: {where}{(ready.Count < total ? $" ({total - ready.Count} other tag(s) stay as they are)" : string.Empty)}.";
        return char.ToUpperInvariant(text[0]) + text.Substring(1);
    }

    /// <summary>"set leaders (all shown, free ends)", with the settings every edited tag gets.</summary>
    private static string LeaderSummary(List<TagHostEdit> edits)
    {
        string? Same(Func<TagHostEdit, string?> read) => edits.Select(read).Distinct().Count() == 1 ? read(edits[0]) : null;
        var details = new[]
        {
            Same(e => e.Leaders) is { } shown ? $"{shown} shown" : null,
            Same(e => e.LeaderEndCondition) is { } end ? $"{end} ends" : null,
            Same(e => e.MergeElbows?.ToString()) is { } merged ? merged == bool.TrueString ? "elbows merged" : "elbows not merged" : null
        }.Where(d => d != null).ToList();
        return details.Count > 0 ? $"set leaders ({string.Join(", ", details)})" : "set leaders";
    }

    private static McpToolResult Result(
        McpToolRequest request, bool success, string message, Document doc, List<TagWork> work, TagHostRun run, string? trialNote,
        List<string> warnings, object? diagnostics, long durationMs) => new()
    {
        RequestId = request.RequestId,
        Success = success,
        Message = message,
        Warnings = warnings,
        Data = new
        {
            trialNote,
            changedCount = run == TagHostRun.Apply ? work.Count(w => w.Done) : (int?)null,
            tags = work.Select(w => Describe(doc, w, run)).ToList(),
            transactionDiagnostics = diagnostics
        },
        DurationMs = durationMs
    };

    private static object Describe(Document doc, TagWork work, TagHostRun run)
    {
        // After a change, the tag's hosts are the new ones; a preview and a refused tag still have the old ones.
        var hosts = run == TagHostRun.Apply && work.Done && work.After != null ? work.After : work.Before;
        return new
        {
            tagId = work.TagId,
            tagType = work.Tag == null ? null : doc.GetElement(work.Tag.GetTypeId()) is ElementType type ? $"{type.FamilyName}: {type.Name}" : null,
            category = work.Tag?.Category?.Name,
            viewId = work.View?.Id.Value,
            viewName = work.View?.Name,
            status = work.Tag == null || work.Problems.Count > 0 ? "blocked"
                : !work.Edit.HasAnything ? "listed"
                : !work.Changes ? "unchanged"
                : run == TagHostRun.Apply ? "changed" : "wouldChange",
            hostCount = hosts.Count,
            hosts = hosts.Take(MaxListedHosts).Select(key => DescribeHost(doc, key)).ToList(),
            added = work.Plan.ToAdd.Select(key => DescribeHost(doc, key)).ToList(),
            removed = work.Plan.ToRemove.Select(key => DescribeHost(doc, key)).ToList(),
            hostCountAfter = work.Plan.HostCountAfter > 0 ? work.Plan.HostCountAfter : (int?)null,
            text = work.TextBefore,
            textAfter = work.TextAfter,
            leaders = work.Tag == null ? null : Leaders(work.Tag),
            leadersAfter = run == TagHostRun.Preview ? work.LeadersAfter : null,
            notes = work.Notes.Count > 0 ? work.Notes : null,
            problems = work.Problems.Count > 0 ? work.Problems.Select(p => new { host = p.Host, reason = p.Reason }).ToList() : null
        };
    }

    private static object DescribeHost(Document doc, string key)
    {
        TagHostPlanner.TryParseKey(key, out var linkInstanceId, out var elementId);
        Element? element = null;
        try
        {
            var owner = linkInstanceId == null ? doc : (doc.GetElement(new ElementId(linkInstanceId.Value)) as RevitLinkInstance)?.GetLinkDocument();
            element = owner?.GetElement(new ElementId(elementId));
        }
        catch (Exception swallowed) { Swallowed.Note(swallowed); }
        return new { key, elementId, linkInstanceId, name = element?.Name, category = element?.Category?.Name };
    }

    private static McpToolResult Fail(McpToolRequest request, string message, List<string> warnings) =>
        new() { RequestId = request.RequestId, Success = false, Message = message, Warnings = warnings };
}
