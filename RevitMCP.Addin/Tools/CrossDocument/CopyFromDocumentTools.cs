using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMCP.Addin.CrossDocument;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Addin.Services;
using RevitMCP.Addin.Tools.ViewFilters;
using RevitMCP.Addin.ViewFilters;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools.CrossDocument;

/// <summary>Copy between open documents (docs/copy-between-documents.md). App.OnStartup calls <see cref="Register"/> once.</summary>
public static class CrossDocumentToolRegistration
{
    public static void Register(ExternalEventHandler handler)
    {
        handler.RegisterTool(new PreviewCopyFromDocumentTool());
        handler.RegisterTool(new CopyFromDocumentTool());
    }
}

/// <summary>revit_preview_copy_from_document: what a copy from another open document would do, with a rolled-back trial in the target.</summary>
public sealed class PreviewCopyFromDocumentTool : IRevitMcpTool
{
    public string Name => "revit_preview_copy_from_document";

    public string Description =>
        "Previews copying drafting views, legends, schedules, element types and elements from another open project or template into " +
        "the target, without changing either model. Same arguments as revit_copy_from_document. Reports per item the action (copy | " +
        "copyRenamed | useTarget | skip | fail), the name it would arrive under, and from a rolled-back trial (dryRun, default true) " +
        "typesWithSameName: the types the copy brings along whose names the target already has (Revit uses the target's for those).";

    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Elements;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(CopyFromDocumentExecutor.Execute(uiapp, request, apply: false, cancellationToken));
}

/// <summary>revit_copy_from_document: copies views, types and elements between open documents with Revit's own copy.</summary>
public sealed class CopyFromDocumentTool : IRevitMcpTool, IApprovalSummaryTool
{
    public string Name => "revit_copy_from_document";

    public string Description =>
        "Copies from another open project or template into the target document. Requires approval. sourceDocument: where they come " +
        "from (title or path; required). document: the target (empty = active). views: drafting views, legends or schedules (names or " +
        "ids) copied whole with their contents. types: element types (ids, \"Family: Type\" or names) such as text, dimension, filled " +
        "region, detail item or wall types. elementIds: elements in the source: model elements land at the same coordinates; " +
        "view-specific ones (detail items, detail lines, text, filled regions) go into targetView. ifViewExists (a view of that type and " +
        "name in the target): rename (default, arrives as 'Name 2') | skip | fail. ifTypeExists (a type of that name in the target): " +
        "useTarget (default, Revit's own rule: the target's type is kept and used) | rename (system types: the source's arrives as " +
        "'Name 2') | fail (also stops a copy that would bring along a same-name type). The source is never changed. One transaction, " +
        "one undo; atomic=true undoes everything on any failure. Run revit_preview_copy_from_document first.";

    public ToolPermission Permission => ToolPermission.RequiresApproval;
    public ToolCategory Category => ToolCategory.Elements;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
        => Task.FromResult(CopyFromDocumentExecutor.Execute(uiapp, request, apply: true, cancellationToken));

    public string? BuildApprovalSummary(UIApplication uiapp, McpToolRequest request)
    {
        var parsed = CrossDocumentCopyPlanning.Parse(request.Arguments, out _);
        if (parsed == null) return null;
        var target = ToolDocument.Resolve(uiapp, request, out _);
        return target == null ? null : CrossDocumentCopyPlanning.Summary(parsed, target.Document.Title);
    }
}

internal static class CopyFromDocumentExecutor
{
    private abstract class Item : ViewFilterWorkItem
    {
        public string Action = CrossDocumentActions.Copy;
        public List<long> NewIds = new();
        public List<string> TypesWithSameName = new();
        public bool TypesAborted;
    }

    /// <summary>A drafting view, legend or schedule copied whole.</summary>
    private sealed class ViewItem : Item
    {
        public string Reference = string.Empty;
        public View? Source;
        public CrossDocumentViewEntry? Entry;
        public View? Existing;
        public string? TargetName;
        public int SourceContents;
        public int? ArrivedContents;
        public bool ContentsCopiedByView;
    }

    /// <summary>An element type copied by itself.</summary>
    private sealed class TypeItem : Item
    {
        public string Reference = string.Empty;
        public ElementType? Source;
        public CrossDocumentTypeEntry? Entry;
        public ElementType? Existing;
        public string? TargetName;
    }

    /// <summary>Model elements, copied together so relationships between them hold.</summary>
    private sealed class ModelElementsItem : Item
    {
        public List<ElementId> Ids = new();
    }

    /// <summary>View-specific elements of one source view, copied together into the target view.</summary>
    private sealed class ViewElementsItem : Item
    {
        public View? SourceView;
        public View? TargetView;
        public List<ElementId> Ids = new();
    }

    public static McpToolResult Execute(UIApplication uiapp, McpToolRequest request, bool apply, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var target = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (target == null) return documentFailure!;
        var doc = target.Document;

        var parsed = CrossDocumentCopyPlanning.Parse(request.Arguments, out var error);
        if (parsed == null) return ViewFilterBatch.Fail(request, error!, CrossDocumentCodes.InvalidSpec);

        var source = RevitDocumentResolver.Resolve(uiapp, parsed.SourceDocument, out var sourceError);
        if (source == null)
            return ViewFilterBatch.Fail(request, sourceError ?? $"No open project or template '{parsed.SourceDocument}'.", CrossDocumentCodes.SourceDocumentNotFound);
        var sourceDoc = source.Document;
        if (sourceDoc.Equals(doc))
            return ViewFilterBatch.Fail(request,
                $"The source is the target ('{doc.Title}'). Within one project use revit_copy_elements, revit_duplicate or revit_copy_view_filters.",
                CrossDocumentCodes.SameDocument);

        var items = new List<Item>();
        var sourceViews = ViewEntries(sourceDoc);
        var targetViews = ViewEntries(doc);

        foreach (var reference in parsed.Views)
        {
            cancellationToken.ThrowIfCancellationRequested();
            items.Add(PlanView(sourceDoc, doc, parsed, reference, sourceViews, targetViews));
        }

        if (parsed.Types.Count > 0)
        {
            var sourceTypes = TypeEntries(sourceDoc);
            var targetTypes = TypeEntries(doc);
            foreach (var reference in parsed.Types)
            {
                cancellationToken.ThrowIfCancellationRequested();
                items.Add(PlanType(sourceDoc, doc, parsed, reference, sourceTypes, targetTypes));
            }
        }

        if (parsed.ElementIds.Count > 0)
            items.AddRange(PlanElements(sourceDoc, doc, parsed, targetViews));

        var extra = new Dictionary<string, object?>
        {
            ["sourceDocument"] = sourceDoc.Title,
            ["targetDocument"] = doc.Title,
            ["ifViewExists"] = parsed.IfViewExists,
            ["ifTypeExists"] = parsed.IfTypeExists,
            ["typeNameRule"] = TypeNameRule(parsed.IfTypeExists)
        };

        return ViewFilterBatch.Run(request, doc, "Revit MCP - Copy From Document", "copy", apply, parsed.Atomic, "items", items,
            item => Perform(sourceDoc, doc, parsed, item),
            (item, applied) => Describe(item, applied), extra, sw, cancellationToken);
    }

    private static string TypeNameRule(string mode) => mode switch
    {
        CrossDocumentModes.Rename =>
            "Named system types whose name the target has arrive as 'Name 2'; types brought along with views or elements use the target's of the same name.",
        CrossDocumentModes.Fail =>
            "A named type the target has is refused, and a copy that would bring along a same-name type is stopped.",
        _ => "The target's type of the same name is kept and used, for named types and for types brought along (Revit's own paste rule)."
    };

    // ── Planning ─────────────────────────────────────────────────────────────

    private static List<CrossDocumentViewEntry> ViewEntries(Document doc) =>
        new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
            .Select(v => new CrossDocumentViewEntry(v.Id.Value, v.Name, v.ViewType.ToString(), v.IsTemplate))
            .ToList();

    private static List<CrossDocumentTypeEntry> TypeEntries(Document doc) =>
        new FilteredElementCollector(doc).WhereElementIsElementType().Cast<ElementType>()
            .Select(t => new CrossDocumentTypeEntry(t.Id.Value, t.GetType().Name, SafeCategory(t), SafeFamilyName(t), t.Name, t is FamilySymbol))
            .ToList();

    private static string SafeCategory(Element element)
    {
        try { return element.Category?.Name ?? string.Empty; }
        catch { return string.Empty; }
    }

    private static string SafeFamilyName(ElementType type)
    {
        try { return type.FamilyName ?? string.Empty; }
        catch { return string.Empty; }
    }

    private static ViewItem PlanView(
        Document sourceDoc, Document doc, CrossDocumentCopyRequest parsed, string reference,
        List<CrossDocumentViewEntry> sourceViews, List<CrossDocumentViewEntry> targetViews)
    {
        var item = new ViewItem { Reference = reference };
        var match = CrossDocumentCopyPlanning.FindView(reference, sourceViews, sourceDoc.Title);
        if (match.Found == null)
        {
            item.Issues.Add(new ViewFilterIssue(match.Code!, match.Reason!, reference, "view", reference));
            return item;
        }

        item.Entry = match.Found;
        item.Source = sourceDoc.GetElement(new ElementId(match.Found.Id)) as View;
        var revisionSchedule = item.Source is ViewSchedule schedule && schedule.IsTitleblockRevisionSchedule;
        if (CrossDocumentCopyPlanning.WhyViewNotCopyable(match.Found, revisionSchedule) is { } why)
        {
            item.Issues.Add(new ViewFilterIssue(CrossDocumentCodes.ViewTypeNotCopyable, why, reference, "view", match.Found.Name));
            return item;
        }

        item.SourceContents = OwnContents(sourceDoc, item.Source!).Count;
        var clash = CrossDocumentCopyPlanning.ViewNameClash(match.Found, targetViews);
        item.Action = CrossDocumentCopyPlanning.ViewAction(clash != null, parsed.IfViewExists);
        item.Existing = clash == null ? null : doc.GetElement(new ElementId(clash.Id)) as View;
        var sameType = targetViews.Where(v => v.ViewType == match.Found.ViewType).Select(v => v.Name);
        switch (item.Action)
        {
            case CrossDocumentActions.Copy:
                item.TargetName = match.Found.Name;
                break;
            case CrossDocumentActions.CopyRenamed:
                item.TargetName = CrossDocumentCopyPlanning.UniqueName(match.Found.Name, sameType);
                item.Notes.Add($"'{doc.Title}' has a {match.Found.ViewType} '{clash!.Name}' (id {clash.Id}); it stays, and the copy arrives as '{item.TargetName}'.");
                ParkingCheck(doc, item, clash.Id, clash.Name, reference);
                break;
            case CrossDocumentActions.Skip:
                item.SkipCode = CrossDocumentCodes.ViewNameExists;
                item.SkipReason = $"'{doc.Title}' has a {match.Found.ViewType} '{clash!.Name}' (id {clash.Id}); left alone and not copied (ifViewExists=skip).";
                break;
            default:
                item.Issues.Add(new ViewFilterIssue(CrossDocumentCodes.ViewNameExists,
                    $"'{doc.Title}' has a {match.Found.ViewType} '{clash!.Name}' (id {clash.Id}) (ifViewExists=fail).", reference, "view", match.Found.Name));
                break;
        }
        return item;
    }

    private static TypeItem PlanType(
        Document sourceDoc, Document doc, CrossDocumentCopyRequest parsed, string reference,
        List<CrossDocumentTypeEntry> sourceTypes, List<CrossDocumentTypeEntry> targetTypes)
    {
        var item = new TypeItem { Reference = reference };
        var match = CrossDocumentCopyPlanning.FindType(reference, sourceTypes, sourceDoc.Title);
        if (match.Found == null)
        {
            item.Issues.Add(new ViewFilterIssue(match.Code!, match.Reason!, reference, "type", reference));
            return item;
        }

        item.Entry = match.Found;
        item.Source = sourceDoc.GetElement(new ElementId(match.Found.Id)) as ElementType;
        if (item.Source is ViewFamilyType)
        {
            item.Issues.Add(new ViewFilterIssue(CrossDocumentCodes.ElementNotCopyable,
                $"'{match.Found.Label}' is a view type; copy a view that uses it, or create the view type in the target.", reference, "type", match.Found.Label));
            return item;
        }

        var clash = CrossDocumentCopyPlanning.TypeNameClash(match.Found, targetTypes);
        var (action, code, reason) = CrossDocumentCopyPlanning.TypeAction(match.Found, clash != null, parsed.IfTypeExists, doc.Title);
        item.Action = action;
        item.Existing = clash == null ? null : doc.GetElement(new ElementId(clash.Id)) as ElementType;
        switch (action)
        {
            case CrossDocumentActions.Copy:
                item.TargetName = match.Found.Name;
                break;
            case CrossDocumentActions.CopyRenamed:
                item.TargetName = CrossDocumentCopyPlanning.UniqueName(match.Found.Name, CrossDocumentCopyPlanning.NamesOfKind(match.Found, targetTypes));
                item.Notes.Add($"'{doc.Title}' has '{clash!.Label}' (id {clash.Id}); it stays as it is, and the source's arrives as '{item.TargetName}'.");
                ParkingCheck(doc, item, clash.Id, clash.Label, reference);
                break;
            case CrossDocumentActions.UseTarget:
                item.TargetName = clash!.Name;
                item.SkipCode = code;
                item.SkipReason = reason;
                break;
            default:
                item.Issues.Add(new ViewFilterIssue(code!, reason!, reference, "type", match.Found.Label));
                break;
        }
        return item;
    }

    /// <summary>
    /// rename parks the target's own element of that name for a moment, so it must be editable by this user: in a
    /// workshared target, refuse up front when another user owns it rather than let Revit refuse mid-copy.
    /// </summary>
    private static void ParkingCheck(Document doc, Item item, long existingId, string existingName, string reference)
    {
        if (OwnershipReader.EditProblem(doc, new ElementId(existingId), out _) is not { } problem) return;
        item.Issues.Add(new ViewFilterIssue(CrossDocumentCodes.TargetNotEditable,
            $"rename briefly renames the target's own '{existingName}' (id {existingId}), and it is {problem}. Check it out, or use skip or useTarget.",
            reference, "ownership", existingName));
    }

    private static IEnumerable<Item> PlanElements(Document sourceDoc, Document doc, CrossDocumentCopyRequest parsed, List<CrossDocumentViewEntry> targetViews)
    {
        var model = new ModelElementsItem();
        var byView = new Dictionary<long, ViewElementsItem>();
        var invalid = new List<Item>();

        View? targetView = null;
        ViewFilterIssue? targetIssue = null;
        if (parsed.TargetView.Length > 0)
        {
            var match = CrossDocumentCopyPlanning.FindTargetView(parsed.TargetView, targetViews, doc.Title);
            if (match.Found != null) targetView = doc.GetElement(new ElementId(match.Found.Id)) as View;
            else targetIssue = new ViewFilterIssue(match.Code!, match.Reason!, "targetView", "view", parsed.TargetView);
        }

        foreach (var raw in parsed.ElementIds)
        {
            var element = sourceDoc.GetElement(new ElementId(raw));
            string? problem = element switch
            {
                null => $"No element {raw} in '{sourceDoc.Title}'.",
                View => $"Element {raw} is a view: pass it in views (drafting views, legends, schedules).",
                ElementType => $"Element {raw} is a type: pass it in types.",
                _ => null
            };
            if (problem != null)
            {
                var bad = new ModelElementsItem();
                bad.Issues.Add(new ViewFilterIssue(element == null ? CrossDocumentCodes.ElementNotFound : CrossDocumentCodes.ElementNotCopyable,
                    problem, $"elementIds[{raw}]", "element", raw.ToString()));
                bad.Ids.Add(new ElementId(raw));
                invalid.Add(bad);
                continue;
            }

            if (element!.OwnerViewId == ElementId.InvalidElementId)
            {
                model.Ids.Add(element.Id);
                continue;
            }

            if (!byView.TryGetValue(element.OwnerViewId.Value, out var group))
            {
                group = new ViewElementsItem { SourceView = sourceDoc.GetElement(element.OwnerViewId) as View, TargetView = targetView };
                byView[element.OwnerViewId.Value] = group;
                if (targetIssue != null) group.Issues.Add(targetIssue);
                else if (targetView == null)
                    group.Issues.Add(new ViewFilterIssue(CrossDocumentCodes.TargetViewRequired,
                        $"Elements of view '{group.SourceView?.Name}' are view-specific: pass targetView, the view in '{doc.Title}' to copy them into.",
                        "targetView", "view"));
                else if (group.SourceView != null && !CrossDocumentCopyPlanning.ViewsCompatible(group.SourceView.ViewType.ToString(), targetView.ViewType.ToString()))
                    group.Issues.Add(new ViewFilterIssue(CrossDocumentCodes.ViewsIncompatible,
                        $"Revit copies view elements between views of a kind: '{group.SourceView.Name}' is {group.SourceView.ViewType}, '{targetView.Name}' is {targetView.ViewType}.",
                        "targetView", "view", targetView.Name));
            }
            group.Ids.Add(element.Id);
        }

        var result = new List<Item>();
        if (model.Ids.Count > 0)
        {
            if (targetView != null)
                model.Notes.Add("Model elements are copied at their coordinates in the project, not into targetView.");
            result.Add(model);
        }
        result.AddRange(byView.Values);
        result.AddRange(invalid);
        return result;
    }

    /// <summary>The elements a view owns: what copying it should bring along.</summary>
    private static List<ElementId> OwnContents(Document doc, View view)
    {
        if (view is ViewSchedule) return new List<ElementId>();
        try
        {
            return new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
                .Where(e => e.OwnerViewId == view.Id && e.Category != null && e.Id != view.Id)
                .Select(e => e.Id).ToList();
        }
        catch
        {
            return new List<ElementId>();
        }
    }

    // ── Writing ──────────────────────────────────────────────────────────────

    private static void Perform(Document sourceDoc, Document doc, CrossDocumentCopyRequest parsed, Item item)
    {
        item.NewIds.Clear();
        item.TypesWithSameName.Clear();
        item.TypesAborted = false;
        switch (item)
        {
            case ViewItem view:
                PerformView(sourceDoc, doc, parsed, view);
                break;
            case TypeItem type:
                PerformType(sourceDoc, doc, parsed, type);
                break;
            case ModelElementsItem model:
                Record(item, Copy(sourceDoc, doc, parsed, item, options => ElementTransformUtils.CopyElements(sourceDoc, model.Ids, doc, Transform.Identity, options)));
                break;
            case ViewElementsItem viewElements:
                Record(item, Copy(sourceDoc, doc, parsed, item, options =>
                    ElementTransformUtils.CopyElements(viewElements.SourceView!, viewElements.Ids, viewElements.TargetView!, Transform.Identity, options)));
                break;
        }
    }

    private static void PerformView(Document sourceDoc, Document doc, CrossDocumentCopyRequest parsed, ViewItem item)
    {
        var source = item.Source!;
        // The target's own view of that name is parked under a free name while the copy arrives, so Revit never has to choose.
        string? parkedFrom = null;
        if (item.Action == CrossDocumentActions.CopyRenamed && item.Existing != null)
        {
            parkedFrom = item.Existing.Name;
            var taken = ViewEntries(doc).Where(v => v.ViewType == item.Entry!.ViewType).Select(v => v.Name);
            item.Existing.Name = CrossDocumentCopyPlanning.ParkingName(parkedFrom, taken);
        }

        var copied = Copy(sourceDoc, doc, parsed, item, options => ElementTransformUtils.CopyElements(sourceDoc, new List<ElementId> { source.Id }, doc, Transform.Identity, options));
        var view = copied.Select(id => doc.GetElement(id)).OfType<View>().FirstOrDefault(v => v.ViewType == source.ViewType)
                   ?? throw new InvalidOperationException($"Revit copied {copied.Count} element(s) but no {source.ViewType} view.");

        if (parkedFrom != null)
        {
            view.Name = item.TargetName!;
            item.Existing!.Name = parkedFrom;
        }
        else if (!string.Equals(view.Name, item.TargetName, StringComparison.Ordinal))
        {
            try { view.Name = item.TargetName!; }
            catch { item.Notes.Add($"Revit named the copy '{view.Name}' and would not rename it to '{item.TargetName}'."); }
        }

        var newIds = copied.Select(id => id.Value).ToList();
        if (source is not ViewSchedule && item.SourceContents > 0)
        {
            var arrived = OwnContents(doc, view).Count;
            if (arrived == 0)
            {
                // Revit copied the view but not what it shows: bring the contents across view to view.
                var contents = OwnContents(sourceDoc, source);
                var extra = Copy(sourceDoc, doc, parsed, item, options => ElementTransformUtils.CopyElements(source, contents, view, Transform.Identity, options));
                newIds.AddRange(extra.Select(id => id.Value));
                item.ContentsCopiedByView = true;
                arrived = OwnContents(doc, view).Count;
            }
            item.ArrivedContents = arrived;
            if (arrived < item.SourceContents)
                item.Notes.Add($"The source view holds {item.SourceContents} element(s) of its own; {arrived} arrived in the copy.");
        }
        item.NewIds.AddRange(newIds.Distinct());
        item.TargetName = view.Name;
    }

    private static void PerformType(Document sourceDoc, Document doc, CrossDocumentCopyRequest parsed, TypeItem item)
    {
        var source = item.Source!;
        string? parkedFrom = null;
        if (item.Action == CrossDocumentActions.CopyRenamed && item.Existing != null)
        {
            parkedFrom = item.Existing.Name;
            var taken = CrossDocumentCopyPlanning.NamesOfKind(item.Entry!, TypeEntries(doc));
            item.Existing.Name = CrossDocumentCopyPlanning.ParkingName(parkedFrom, taken);
        }

        var copied = Copy(sourceDoc, doc, parsed, item, options => ElementTransformUtils.CopyElements(sourceDoc, new List<ElementId> { source.Id }, doc, Transform.Identity, options));
        var type = copied.Select(id => doc.GetElement(id)).OfType<ElementType>().FirstOrDefault(t => t.GetType() == source.GetType());
        if (type == null)
        {
            if (parkedFrom != null) item.Existing!.Name = parkedFrom;
            throw new InvalidOperationException(
                $"Revit created no {source.GetType().Name} for '{item.Entry!.Label}'; the target may already hold it under its family. Check with revit_list_family_types.");
        }

        if (parkedFrom != null)
        {
            type.Name = item.TargetName!;
            item.Existing!.Name = parkedFrom;
        }
        Record(item, copied);
        item.TargetName = type.Name;
    }

    private static void Record(Item item, ICollection<ElementId> copied) => item.NewIds.AddRange(copied.Select(id => id.Value));

    /// <summary>One Revit copy with the type-name rule: same-name types use the target's, or (ifTypeExists=fail) stop the copy.</summary>
    private static ICollection<ElementId> Copy(Document sourceDoc, Document doc, CrossDocumentCopyRequest parsed, Item item, Func<CopyPasteOptions, ICollection<ElementId>> copy)
    {
        var handler = new RecordingTypeNamesHandler(parsed.IfTypeExists == CrossDocumentModes.Fail);
        var options = new CopyPasteOptions();
        options.SetDuplicateTypeNamesHandler(handler);
        try
        {
            return copy(options);
        }
        catch (Exception ex) when (handler.Ids.Count > 0 && handler.Abort)
        {
            item.TypesAborted = true;
            item.TypesWithSameName.AddRange(TypeNames(sourceDoc, doc, handler.Ids));
            throw new InvalidOperationException(
                $"Stopped (ifTypeExists=fail): the copy brings along types whose names '{doc.Title}' already has: " +
                $"{string.Join(", ", item.TypesWithSameName.Take(10))}{(item.TypesWithSameName.Count > 10 ? ", …" : string.Empty)}. ({ex.Message.TrimEnd('.')}.)");
        }
        finally
        {
            if (!item.TypesAborted && handler.Ids.Count > 0)
                item.TypesWithSameName.AddRange(TypeNames(sourceDoc, doc, handler.Ids).Where(n => !item.TypesWithSameName.Contains(n)));
        }
    }

    /// <summary>Names of the types Revit reported as duplicates: looked up in the source first, then the target.</summary>
    private static List<string> TypeNames(Document sourceDoc, Document doc, IEnumerable<ElementId> ids)
    {
        var names = new List<string>();
        foreach (var id in ids)
        {
            var type = sourceDoc.GetElement(id) as ElementType ?? doc.GetElement(id) as ElementType;
            var label = type == null ? $"id {id.Value}" : (SafeFamilyName(type) is { Length: > 0 } family ? $"{family}: {type.Name}" : type.Name);
            if (!names.Contains(label)) names.Add(label);
        }
        return names;
    }

    private sealed class RecordingTypeNamesHandler : IDuplicateTypeNamesHandler
    {
        public RecordingTypeNamesHandler(bool abort) => Abort = abort;

        public bool Abort { get; }
        public List<ElementId> Ids { get; } = new();

        public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args)
        {
            foreach (var id in args.GetTypeIds())
                if (!Ids.Contains(id)) Ids.Add(id);
            return Abort ? DuplicateTypeAction.Abort : DuplicateTypeAction.UseDestinationTypes;
        }
    }

    // ── Report ───────────────────────────────────────────────────────────────

    private static object Describe(Item item, bool applied)
    {
        var common = new Dictionary<string, object?>
        {
            ["action"] = item.Action,
            ["status"] = item.Status("copy", applied),
            ["code"] = item.TypesAborted ? CrossDocumentCodes.DuplicateTypesAborted : item.Code,
            ["reason"] = item.Reason,
            ["issues"] = item.Issues.Count > 0 ? item.Issues.Select(i => i.Describe()).ToList() : null,
            ["notes"] = item.Notes.Count > 0 ? item.Notes : null,
            ["typesWithSameName"] = item.TypesWithSameName.Count > 0 ? item.TypesWithSameName : null,
            ["newIds"] = applied && item.Done ? item.NewIds : null
        };

        switch (item)
        {
            case ViewItem v:
                common["operation"] = "view";
                common["source"] = v.Entry == null ? v.Reference : v.Entry.Name;
                common["sourceId"] = v.Entry?.Id;
                common["viewType"] = v.Entry?.ViewType;
                common["targetName"] = v.TargetName;
                common["existingId"] = v.Existing?.Id.Value;
                common["sourceContents"] = v.Entry == null ? null : v.SourceContents;
                common["arrivedContents"] = v.ArrivedContents;
                common["contentsCopiedViewToView"] = v.ContentsCopiedByView ? true : null;
                break;
            case TypeItem t:
                common["operation"] = "type";
                common["source"] = t.Entry == null ? t.Reference : t.Entry.Label;
                common["sourceId"] = t.Entry?.Id;
                common["class"] = t.Entry?.ClassName;
                common["category"] = t.Entry?.Category;
                common["targetName"] = t.TargetName;
                common["existingId"] = t.Existing?.Id.Value;
                break;
            case ModelElementsItem m:
                common["operation"] = "modelElements";
                common["sourceIds"] = m.Ids.Select(id => id.Value).ToList();
                break;
            case ViewElementsItem e:
                common["operation"] = "viewElements";
                common["sourceView"] = e.SourceView == null ? null : new { id = e.SourceView.Id.Value, name = e.SourceView.Name, viewType = e.SourceView.ViewType.ToString() };
                common["targetView"] = e.TargetView == null ? null : new { id = e.TargetView.Id.Value, name = e.TargetView.Name, viewType = e.TargetView.ViewType.ToString() };
                common["sourceIds"] = e.Ids.Select(id => id.Value).ToList();
                break;
        }
        return common;
    }
}
