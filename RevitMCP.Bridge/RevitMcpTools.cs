using System.ComponentModel;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using RevitMCP.Core.Instances;
using RevitMCP.Core.Models;

namespace RevitMCP.Bridge;

[McpServerToolType]
internal sealed partial class RevitMcpTools(RevitPipeClient pipeClient)
{
    /// <summary>Shared description of the JSON filter array accepted by the query-style tools.</summary>
    private const string FiltersDescription =
        "JSON array of parameter filters, ANDed: [{parameterName, operator, value, matchMode, scope}]. " +
        "operator: equals (default), notEquals, contains, notContains, startsWith, endsWith, isEmpty, isNotEmpty, greaterThan, lessThan. " +
        "matchMode (how parameterName is matched): ContainsNormalized (default), Contains, Exact, ExactNormalized. scope: InstanceAndType (default), Instance, Type. " +
        "To filter by type or family name use the pseudo-parameters 'Type' / 'Type Name' (the type name), 'Family' / 'Family Name' and 'Family and Type' ('Family: Type'), " +
        "e.g. {\"parameterName\":\"Type\",\"operator\":\"contains\",\"value\":\"WiFi\"}. Use 'Type Id' to match a numeric type id.";

    [McpServerTool(Name = "revit_get_connection_status", ReadOnly = true),
     Description("Returns current Revit connection and document status including model title, worksharing info, active view, and selected element count. Also the connector's version: 'addin' (loaded by Revit) and 'bridge' (started by the AI client), each with its commit, build time, the published package's version.txt and matchesPackage (false = a different package is published; restart as the note says). Answers within a few seconds even while Revit is busy: then status is 'revit_busy' with the reason (modal dialog and its title, running tool, active command, unresponsive window) and the last known document context.")]
    public async Task<string> GetConnectionStatus(CancellationToken cancellationToken)
    {
        var result = await pipeClient.SendAsync("revit_get_connection_status", [], cancellationToken);
        // The bridge's own build is reported here, so it is known even when Revit is not reachable.
        var data = result.Data as Newtonsoft.Json.Linq.JObject ?? new Newtonsoft.Json.Linq.JObject();
        data["bridge"] = Newtonsoft.Json.Linq.JObject.FromObject(RevitMCP.Core.Configuration.BuildInfo.Describe(
            typeof(RevitMcpTools).Assembly, levelsUpToPackage: 1, restartHint: "Restart the AI client (Claude, Codex) to start it."));
        if (result.Success && data["addin"] == null)
            data["addin"] = new Newtonsoft.Json.Linq.JObject
            {
                ["note"] = "The add-in Revit loaded does not report its version, so it is older than this bridge. Restart Revit to load the published one."
            };
        result.Data = data;
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_approval_status", ReadOnly = true),
     Description("Reports what happened to an approval-gated request after approval_required was returned: pending, running, succeeded (with the tool's full result), failed (with the reason, e.g. the model changed after the request, the approval expired, or Revit was busy) or rejected. Pass the requestId from the approval_required response; omit it to list recent approvals.")]
    public async Task<string> GetApprovalStatus(
        [Description("requestId (or approvalId) from an approval_required response. Omit to list recent approvals.")] string? requestId = null,
        [Description("Max recent approvals to list when requestId is omitted (default 20, max 100).")] int limit = 20,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["requestId"] = requestId ?? string.Empty,
            ["limit"] = limit
        };
        var result = await pipeClient.SendAsync("revit_get_approval_status", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_list_instances", ReadOnly = true),
     Description("Lists all running Revit instances that host a RevitMCP connector (useful when several Revit windows are open, e.g. one for AI work and one for the user's own work). Shows process id, Revit version, document title, this session's own pin (sessionProcessId, isSessionPin), the shared default from the plugin's 'Make This Project Active' (sharedProcessId, isSharedDefault), and where this session's requests go (isCurrentTarget). Requests never fall back to an unpinned window.")]
    public Task<string> ListInstances(CancellationToken cancellationToken)
    {
        var sessionPid = pipeClient.SessionProcessId;
        var sharedPid = pipeClient.SharedProcessId;
        var instances = pipeClient.DiscoverLiveInstances();
        var route = RevitInstanceRegistry.ResolveRoute(instances, sessionPid, sharedPid);
        var response = new
        {
            success = true,
            activeProcessId = sessionPid ?? sharedPid,
            sessionProcessId = sessionPid,
            sharedProcessId = sharedPid,
            routing = "this session's pin (revit_select_instance) wins and is seen by no other session; without one, the shared default; without that, the single running instance; with several unpinned instances, nothing until one is pinned",
            instances = instances.Select(i => new
            {
                processId = i.ProcessId,
                revitVersion = i.RevitVersion,
                documentTitle = i.DocumentTitle ?? "(unknown)",
                pipeName = i.PipeName,
                isActive = (sessionPid ?? sharedPid) == i.ProcessId,
                isSessionPin = sessionPid == i.ProcessId,
                isSharedDefault = sharedPid == i.ProcessId,
                isCurrentTarget = route.Target?.ProcessId == i.ProcessId
            }).ToList(),
            routeError = route.Error,
            message = instances.Count == 0
                ? "No running Revit instances with an active MCP connector were found."
                : route.Target != null
                    ? $"{instances.Count} Revit instance(s) found. This session's requests go to pid {route.Target.ProcessId} ({(sessionPid.HasValue ? "its own pin" : sharedPid.HasValue ? "the shared default" : "the only one running")})."
                    : $"{instances.Count} Revit instance(s) found. This session's requests are blocked until an instance is pinned with revit_select_instance."
        };
        return Task.FromResult(JsonConvert.SerializeObject(response, ResultSerializerSettings));
    }

    [McpServerTool(Name = "revit_select_instance"),
     Description("Pins THIS session to a running Revit instance, by process id (see revit_list_instances). This session's requests then go only to that instance and fail instead of reaching another Revit window; other sessions and the plugin's 'Make This Project Active' button neither see nor change this pin, which lasts until the session ends. processId=0 clears it, and the session follows the shared default again. When several instances are running, ask the user which one is meant for AI work before pinning.")]
    public Task<string> SelectInstance(
        [Description("Process id of the Revit instance to route this session's requests to; 0 clears the session's pin.")] int processId,
        CancellationToken cancellationToken)
    {
        if (processId == 0)
        {
            pipeClient.PinSession(null);
            var shared = pipeClient.SharedProcessId;
            return Task.FromResult(JsonConvert.SerializeObject(new
            {
                success = true,
                message = shared.HasValue
                    ? $"This session's pin is cleared: requests follow the shared default (pid {shared.Value})."
                    : "This session's pin is cleared. No shared default is set: requests go to the only running instance, and are blocked when several run."
            }, ResultSerializerSettings));
        }

        var instances = pipeClient.DiscoverLiveInstances();
        var match = instances.FirstOrDefault(i => i.ProcessId == processId);
        if (match == null)
        {
            return Task.FromResult(JsonConvert.SerializeObject(new
            {
                success = false,
                message = $"No running Revit instance with process id {processId} was found. Use revit_list_instances to see available instances."
            }, ResultSerializerSettings));
        }

        pipeClient.PinSession(processId);
        return Task.FromResult(JsonConvert.SerializeObject(new
        {
            success = true,
            message = $"Pinned for this session: requests now go only to Revit {match.RevitVersion} (pid {processId}, document: {match.DocumentTitle ?? "unknown"}). Other sessions are not affected."
        }, ResultSerializerSettings));
    }

    [McpServerTool(Name = "revit_get_selected_elements", ReadOnly = true),
     Description("Returns the currently selected elements from the active Revit document with category, family, type, level, location, and bounding box. " +
                 "Elements the user picked inside linked models are reported separately in linkedElements with their linkInstanceId and linked-document element id.")]
    public async Task<string> GetSelectedElements(CancellationToken cancellationToken)
    {
        var result = await pipeClient.SendAsync("revit_get_selected_elements", [], cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_inspect_selected_elements", ReadOnly = true),
     Description("Returns detailed inspection data for the selected Revit elements: structured bounding box (mm), location (mm), geometry summary (solid/mesh/curve counts, volume), and parameter values.")]
    public async Task<string> InspectSelectedElements(
        [Description("If true, include a preview of all element parameters. Default true.")] bool includeParameters = true,
        [Description("Subset of parameter names to return. Leave empty to include all. Case-insensitive.")] string[]? parameterNames = null,
        [Description("If true, include a geometry summary (solid/mesh/curve counts, estimated volume). Default true.")] bool includeGeometrySummary = true,
        [Description("Maximum number of elements to process. Default 50.")] int limit = 50,
        [Description("Keep the pre-#107 fields (boundingBoxMm) next to the new bbox. Default true, for one release.")] bool legacy = true,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["includeParameters"]    = includeParameters,
            ["parameterNames"]       = parameterNames ?? [],
            ["includeGeometrySummary"] = includeGeometrySummary,
            ["limit"]                = limit,
            ["legacy"]               = legacy
        };
        var result = await pipeClient.SendAsync("revit_inspect_selected_elements", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_list_views", ReadOnly = true),
     Description("Lists views in the active Revit document. Supports viewTypes, includeTemplates, nameFilter, includePlacedStatus, returnParameters, and limit.")]
    public async Task<string> ListViews(
        [Description("Filter by Revit view type names, e.g. FloorPlan, CeilingPlan, Section, Elevation, ThreeD, DraftingView")]
        string[]? viewTypes = null,
        [Description("Include view templates. Default false.")]
        bool includeTemplates = false,
        [Description("Optional substring filter for view name.")]
        string? nameFilter = null,
        [Description("Include sheet placement status and sheet info. Default true.")]
        bool includePlacedStatus = true,
        [Description("Additional view parameter names to return. Partial matching is supported by the add-in.")]
        string[]? returnParameters = null,
        [Description("Maximum views to return. 0 means all.")]
        int limit = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["viewTypes"] = viewTypes ?? [],
            ["includeTemplates"] = includeTemplates,
            ["nameFilter"] = nameFilter ?? string.Empty,
            ["includePlacedStatus"] = includePlacedStatus,
            ["returnParameters"] = returnParameters ?? [],
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_list_views", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_list_cad_imports", ReadOnly = true),
     Description("Lists CAD import instances and layers in a view, including visibility, halftone, projection line color, line weight, and line pattern. Returns presetChanges that can be reused with the CAD override tools.")]
    public async Task<string> ListCadImports(
        [Description("View element ID. 0 uses the active view.")] long viewId = 0,
        [Description("Include individual CAD layers. Default true.")] bool includeLayers = true,
        [Description("Read settings from the assigned view template when present. Default true.")] bool useViewTemplate = true,
        [Description("Optional substring filter for CAD import/type name.")] string? importNameFilter = null,
        [Description("Maximum category settings to return. 0 means all.")] int limit = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["viewId"] = viewId,
            ["includeLayers"] = includeLayers,
            ["useViewTemplate"] = useViewTemplate,
            ["importNameFilter"] = importNameFilter ?? string.Empty,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_list_cad_imports", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_set_cad_overrides", ReadOnly = true),
     Description("Previews CAD visibility/graphics changes. Each changes item selects an import by importInstanceId, importName, or allImports=true. Omit layerName for the import category; use layerName='*' for all layers. Settings: visible, halftone, lineColor (#RRGGBB), lineWeight (1-16), linePatternId/linePatternName, clearGraphics.")]
    public async Task<string> PreviewSetCadOverrides(
        [Description("Change objects, for example [{\"importName\":\"site.dwg\",\"layerName\":\"A-WALL\",\"visible\":false}]")] object[] changes,
        [Description("Single target view ID. 0 uses the active view when viewIds is empty.")] long viewId = 0,
        [Description("Multiple target view IDs.")] long[]? viewIds = null,
        [Description("Modify an assigned view template rather than the project view. Default true; this can affect other views using the template.")] bool useViewTemplate = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["changes"] = ToJToken(changes),
            ["viewId"] = viewId,
            ["viewIds"] = viewIds ?? [],
            ["useViewTemplate"] = useViewTemplate
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_set_cad_overrides", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_set_cad_overrides"),
     Description("Applies CAD import/layer visibility, halftone, projection line color, weight, and pattern changes in a safe Revit transaction. Requires approval. Run revit_preview_set_cad_overrides with identical arguments first.")]
    public async Task<string> SetCadOverrides(
        [Description("Change objects, for example [{\"importName\":\"site.dwg\",\"layerName\":\"A-WALL\",\"visible\":false,\"halftone\":true,\"lineColor\":\"#808080\"}]")] object[] changes,
        [Description("Single target view ID. 0 uses the active view when viewIds is empty.")] long viewId = 0,
        [Description("Multiple target view IDs.")] long[]? viewIds = null,
        [Description("Modify an assigned view template rather than the project view. Default true; this can affect other views using the template.")] bool useViewTemplate = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["changes"] = ToJToken(changes),
            ["viewId"] = viewId,
            ["viewIds"] = viewIds ?? [],
            ["useViewTemplate"] = useViewTemplate
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_set_cad_overrides", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_copy_cad_overrides", ReadOnly = true),
     Description("Previews copying all CAD import/layer visibility and graphic settings from one view to target views. Imports and layers are matched by normalized name, and actual view/template owners are reported.")]
    public async Task<string> PreviewCopyCadOverrides(
        [Description("Source view ID. 0 uses the active view.")] long sourceViewId,
        [Description("Target view element IDs.")] long[] targetViewIds,
        [Description("Include individual CAD layers. Default true.")] bool includeLayers = true,
        [Description("Read source settings from its assigned view template. Default true.")] bool useSourceViewTemplate = true,
        [Description("Write target settings to assigned view templates. Default true; this can affect other views using those templates.")] bool useTargetViewTemplates = true,
        [Description("Optional substring filter for CAD import/type name.")] string? importNameFilter = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["sourceViewId"] = sourceViewId,
            ["targetViewIds"] = targetViewIds,
            ["includeLayers"] = includeLayers,
            ["useSourceViewTemplate"] = useSourceViewTemplate,
            ["useTargetViewTemplates"] = useTargetViewTemplates,
            ["importNameFilter"] = importNameFilter ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_copy_cad_overrides", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_copy_cad_overrides"),
     Description("Copies all CAD import/layer visibility and graphic settings from one view to target views in a safe Revit transaction. Requires approval. Run revit_preview_copy_cad_overrides with identical arguments first.")]
    public async Task<string> CopyCadOverrides(
        [Description("Source view ID. 0 uses the active view.")] long sourceViewId,
        [Description("Target view element IDs.")] long[] targetViewIds,
        [Description("Include individual CAD layers. Default true.")] bool includeLayers = true,
        [Description("Read source settings from its assigned view template. Default true.")] bool useSourceViewTemplate = true,
        [Description("Write target settings to assigned view templates. Default true; this can affect other views using those templates.")] bool useTargetViewTemplates = true,
        [Description("Optional substring filter for CAD import/type name.")] string? importNameFilter = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["sourceViewId"] = sourceViewId,
            ["targetViewIds"] = targetViewIds,
            ["includeLayers"] = includeLayers,
            ["useSourceViewTemplate"] = useSourceViewTemplate,
            ["useTargetViewTemplates"] = useTargetViewTemplates,
            ["importNameFilter"] = importNameFilter ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_copy_cad_overrides", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_list_sheets", ReadOnly = true),
     Description("Lists sheets in the active Revit document. Supports nameFilter, numberFilter, returnParameters, includeViewports, and limit.")]
    public async Task<string> ListSheets(
        [Description("Optional substring filter for sheet name.")]
        string? nameFilter = null,
        [Description("Optional substring filter for sheet number.")]
        string? numberFilter = null,
        [Description("Sheet parameter names to return. Use [\"default\"] for the standard EULE/Revit sheet parameters.")]
        string[]? returnParameters = null,
        [Description("Include viewport details per sheet. Default false.")]
        bool includeViewports = false,
        [Description("Maximum sheets to return. 0 means all.")]
        int limit = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["nameFilter"] = nameFilter ?? string.Empty,
            ["numberFilter"] = numberFilter ?? string.Empty,
            ["returnParameters"] = returnParameters ?? [],
            ["includeViewports"] = includeViewports,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_list_sheets", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_list_schedules", ReadOnly = true),
     Description("Lists all schedules in the active Revit document with name, category, and field names.")]
    public async Task<string> ListSchedules(
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("revit_list_schedules", new Dictionary<string, object?> { ["document"] = document ?? string.Empty }, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_element_parameters", ReadOnly = true),
     Description("Returns all parameters for specified elements or the current selection. Provide elementIds (list of integers) or set useSelection to true. parameterNames or includeTypeParameters=false keep the answer short.")]
    public async Task<string> GetElementParameters(
        [Description("List of element IDs to get parameters for (integers)")] long[]? elementIds = null,
        [Description("If true, read parameters from the current Revit selection instead of elementIds")] bool useSelection = false,
        [Description("Only these parameters (partial name match). Empty = all.")] string[]? parameterNames = null,
        [Description("Include type parameters (repeated for every element of a type). Default true.")] bool includeTypeParameters = true,
        [Description("Include instance parameters. Default true.")] bool includeInstanceParameters = true,
        [Description(IncludeModelStateDescription)] bool includeModelState = false,
        [Description(IncludeOwnershipDescription)] bool includeOwnership = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["elementIds"] = elementIds ?? [],
            ["useSelection"] = useSelection,
            ["parameterNames"] = parameterNames ?? [],
            ["includeTypeParameters"] = includeTypeParameters,
            ["includeInstanceParameters"] = includeInstanceParameters,
            ["includeModelState"] = includeModelState,
            ["includeOwnership"] = includeOwnership
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_element_parameters", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_list_extensible_storage_schemas", ReadOnly = true),
     Description("Lists Revit Extensible Storage schemas visible to this session — the custom data containers other add-ins write into. Returns vendor ID, read/write access levels, whether read access is granted, and each field's name, value type, container type (Simple/Array/Map), sub-schema, and unit spec. Also counts how many elements in the active model carry each schema. Call this before revit_read_extensible_storage to find the schema you want.")]
    public async Task<string> ListExtensibleStorageSchemas(
        [Description("Optional case-insensitive substring filter on schema name.")] string? schemaNameFilter = null,
        [Description("Optional case-insensitive substring filter on vendor ID.")] string? vendorIdFilter = null,
        [Description("Include field definitions for each schema. Default true.")] bool includeFields = true,
        [Description("Count elements in the active document carrying each schema. Default true.")] bool includeElementCounts = true,
        [Description("Return only schemas actually used by elements in this document. Default false.")] bool onlyUsedInDocument = false,
        [Description("Maximum schemas to return. 0 means all.")] int limit = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["schemaNameFilter"] = schemaNameFilter ?? string.Empty,
            ["vendorIdFilter"] = vendorIdFilter ?? string.Empty,
            ["includeFields"] = includeFields,
            ["includeElementCounts"] = includeElementCounts,
            ["onlyUsedInDocument"] = onlyUsedInDocument,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_list_extensible_storage_schemas", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_read_extensible_storage", ReadOnly = true),
     Description("Reads custom Extensible Storage data that other Revit add-ins stored on elements. Choose targets with elementIds, useSelection=true, or scanDocument=true (finds every element carrying the schema, including DataStorage elements that hold project-wide data). Narrow with schemaGuid or schemaName; omit both to read every schema present on the target elements. Decodes simple, array, and map fields plus nested sub-entities, and reports the unit used for measurable fields. Read-only: it never adds, changes, or deletes stored data.")]
    public async Task<string> ReadExtensibleStorage(
        [Description("Schema GUID to read, e.g. 'A7B3C4D5-E6F7-8901-2345-6789ABCDEF01'. Most precise filter.")] string? schemaGuid = null,
        [Description("Case-insensitive substring of the schema name, used when schemaGuid is not given.")] string? schemaName = null,
        [Description("Element IDs to read storage from.")] long[]? elementIds = null,
        [Description("Read from the current Revit selection instead of elementIds.")] bool useSelection = false,
        [Description("Find every element in the document carrying the requested schema. Requires schemaGuid or schemaName.")] bool scanDocument = false,
        [Description("Include decoded field values. Set false to list only which schemas each element carries. Default true.")] bool includeValues = true,
        [Description("Maximum elements to read. Default 25, hard cap 500.")] int maxElements = 25,
        [Description("How deep to follow nested sub-entities. Default 3.")] int maxDepth = 3,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["schemaGuid"] = schemaGuid ?? string.Empty,
            ["schemaName"] = schemaName ?? string.Empty,
            ["elementIds"] = elementIds ?? [],
            ["useSelection"] = useSelection,
            ["scanDocument"] = scanDocument,
            ["includeValues"] = includeValues,
            ["maxElements"] = maxElements,
            ["maxDepth"] = maxDepth
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_read_extensible_storage", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_count_elements", ReadOnly = true),
     Description("Counts model elements grouped by Category or FamilyAndType. Optionally filter to a specific category name. Cheap even for the whole model (no parameter reads) — good first call to discover what categories exist before running a narrower, detailed query like revit_find_elements_by_parameter. view counts what a view or sheet shows.")]
    public async Task<string> CountElements(
        [Description("Optional category name to filter by (e.g. 'Fire Alarm Devices'). Leave empty for all categories.")] string? category = null,
        [Description("Group results by: 'Category' (default) or 'FamilyAndType'")] string groupBy = "Category",
        [Description(ViewArgDescription)] string? view = null,
        [Description(ViewScopeArgDescription)] string? scope = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["category"] = category ?? string.Empty,
            ["groupBy"] = string.IsNullOrEmpty(groupBy) ? "Category" : groupBy
        };
        AddViewArgs(args, view, scope);
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_count_elements", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_group_by_parameter", ReadOnly = true),
     Description("Groups model elements by a parameter value and returns counts computed over ALL matching elements (no page limit; only the hard scan safety cap applies). parameterName supports partial matching (e.g. 'ELENEA_Nimetus' matches 'ELENEA_ÜLD 001_Nimetus'); 'Type', 'Type Name', 'Family', 'Family Name' and 'Family and Type' group by the type/family names. Optionally filter by category name. Returns totalMatched, elementsGrouped, matchedElements, notFoundElements and groups; includeElementIds adds paged id lists per group.")]
    public async Task<string> GroupByParameter(
        [Description("Parameter name or partial name to match (case-insensitive)")] string parameterName,
        [Description("Optional category name to restrict search (e.g. 'Fire Alarm Devices')")] string? category = null,
        [Description("If true, each group also lists its element ids (capped by maxElementIdsPerGroup; counts are always complete). Default false.")] bool includeElementIds = false,
        [Description("Max element ids listed per group when includeElementIds=true (default 100).")] int maxElementIdsPerGroup = 100,
        [Description("Attach a graph-first routing hint when this broad query matches many elements (default true). False silences it.")] bool graphHint = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["parameterName"] = parameterName,
            ["category"] = category ?? string.Empty,
            ["includeElementIds"] = includeElementIds,
            ["maxElementIdsPerGroup"] = maxElementIdsPerGroup
        };
        args["graphHint"] = graphHint;
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_group_by_parameter", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_available_parameters", ReadOnly = true),
     Description("Discovers available parameters for a category, selection, or element IDs. Returns parameter metadata, fill statistics, and example values.")]
    public async Task<string> GetAvailableParameters(
        [Description("Category name to scan")] string? category = null,
        [Description("If true, scan current selection")] bool useSelection = false,
        [Description("Explicit element IDs to scan")] long[]? elementIds = null,
        [Description("Include instance parameters")] bool includeInstanceParameters = true,
        [Description("Include type parameters")] bool includeTypeParameters = true,
        [Description("Max elements to sample (default 500)")] int sampleLimit = 500,
        [Description("Max example values per parameter (default 5)")] int exampleValueLimit = 5,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["category"] = category ?? string.Empty,
            ["useSelection"] = useSelection,
            ["elementIds"] = elementIds ?? [],
            ["includeInstanceParameters"] = includeInstanceParameters,
            ["includeTypeParameters"] = includeTypeParameters,
            ["sampleLimit"] = sampleLimit,
            ["exampleValueLimit"] = exampleValueLimit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_available_parameters", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_list_query_presets", ReadOnly = true),
     Description("Lists available reusable query presets.")]
    public async Task<string> ListQueryPresets(CancellationToken cancellationToken)
    {
        var result = await pipeClient.SendAsync("revit_list_query_presets", [], cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_run_query_preset", ReadOnly = true),
     Description("Runs a saved query preset by name. Can return JSON results or export to Excel. Groups and the Excel export cover every matching element up to limit; the JSON element list is paged (page / pageSize).")]
    public async Task<string> RunQueryPreset(
        [Description("Name of the preset to run")] string presetName,
        [Description("If true, export results to Excel")] bool exportToExcel = false,
        [Description("Output file name for Excel export, or a full path to choose the folder")] string? fileName = null,
        [Description("Max elements (default 5000)")] int limit = 5000,
        [Description("Page size of the JSON element list. Defaults to 100, max 500.")] int pageSize = -1,
        [Description("Zero-based page of the JSON element list.")] int page = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["presetName"] = presetName,
            ["exportToExcel"] = exportToExcel,
            ["fileName"] = fileName ?? string.Empty,
            ["limit"] = limit,
            ["pageSize"] = pageSize,
            ["page"] = page
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_run_query_preset", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_check_parameter_completeness", ReadOnly = true),
     Description("Checks whether required parameters exist and are filled for elements. Useful for model QA.")]
    public async Task<string> CheckParameterCompleteness(
        [Description("Category name")] string? category = null,
        [Description("If true, check current selection")] bool useSelection = false,
        [Description("Explicit element IDs")] long[]? elementIds = null,
        [Description("List of parameter names to check")] string[] requiredParameters = default!,
        [Description("Include instance parameters")] bool includeInstanceParameters = true,
        [Description("Include type parameters")] bool includeTypeParameters = true,
        [Description("Treat whitespace-only values as empty")] bool treatWhitespaceAsEmpty = true,
        [Description("Include problem element details")] bool includeElementIds = true,
        [Description("Max elements to check (default 5000)")] int limit = 5000,
        [Description(ReturnIssueReportDescription)] bool returnIssueReport = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["category"] = category ?? string.Empty,
            ["useSelection"] = useSelection,
            ["elementIds"] = elementIds ?? [],
            ["requiredParameters"] = requiredParameters ?? [],
            ["includeInstanceParameters"] = includeInstanceParameters,
            ["includeTypeParameters"] = includeTypeParameters,
            ["treatWhitespaceAsEmpty"] = treatWhitespaceAsEmpty,
            ["includeElementIds"] = includeElementIds,
            ["limit"] = limit,
            ["returnIssueReport"] = returnIssueReport
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_check_parameter_completeness", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_export_list_to_excel", ReadOnly = true),
     Description("Exports a views/sheets/schedules list to .xlsx. Per-kind options: views=includeTemplates,includeUnplacedViews; sheets=includePlacedViews; schedules=includeFields.")]
    public async Task<string> ExportListToExcel(
        [Description("What to export: views | sheets | schedules")] string kind,
        [Description("views only: include template views. Default false.")] bool includeTemplates = false,
        [Description("views only: include views not placed on sheets. Default true.")] bool includeUnplacedViews = true,
        [Description("sheets only: include placed views per sheet. Default true.")] bool includePlacedViews = true,
        [Description("schedules only: include field names. Default true.")] bool includeFields = true,
        [Description("Output file name, or a full path to choose the folder. Empty = default per kind.")] string? fileName = null,
        CancellationToken cancellationToken = default)
    {
        var (toolName, defaultFile, args) = (kind?.Trim().ToLowerInvariant()) switch
        {
            "views" => ("revit_export_view_list_to_excel", "Revit_View_List.xlsx",
                new Dictionary<string, object?>
                {
                    ["includeTemplates"] = includeTemplates,
                    ["includeUnplacedViews"] = includeUnplacedViews
                }),
            "sheets" => ("revit_export_sheet_list_to_excel", "Revit_Sheet_List.xlsx",
                new Dictionary<string, object?> { ["includePlacedViews"] = includePlacedViews }),
            "schedules" => ("revit_export_schedule_list_to_excel", "Revit_Schedule_List.xlsx",
                new Dictionary<string, object?> { ["includeFields"] = includeFields }),
            _ => (null, null, null)
        };

        if (toolName == null)
            return FormatBridgeError($"Invalid kind '{kind}'. Expected: views, sheets, or schedules.");

        args!["fileName"] = string.IsNullOrWhiteSpace(fileName) ? defaultFile : fileName;
        var result = await pipeClient.SendAsync(toolName, args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_select_elements"),
     Description("Selects elements in the active Revit UI by explicit element IDs. An empty list clears the selection. Does not modify model data.")]
    public async Task<string> SelectElements(
        [Description("List of element IDs to select; [] clears the selection")] long[] elementIds,
        [Description("Replace current selection (true) or add to it (false)")] bool replaceSelection = true,
        [Description("Zoom to selected elements")] bool zoomToSelection = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["elementIds"] = elementIds ?? [],
            ["replaceSelection"] = replaceSelection,
            ["zoomToSelection"] = zoomToSelection
        };
        var result = await pipeClient.SendAsync("revit_select_elements", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_query_linked_elements", ReadOnly = true),
     Description("Queries elements INSIDE a linked model (Revit link or IFC converted to a Revit link). " +
                 "Required: linkInstanceId (from revit_list_clashable_links or ifc_list_links) plus category and/or nameFilter. " +
                 "The returned element ids belong to the LINKED document — select them with revit_select_linked_elements.")]
    public async Task<string> QueryLinkedElements(
        [Description("Revit link instance element ID in the host model")] long linkInstanceId,
        [Description("Category name inside the link, e.g. 'Walls'")] string? category = null,
        [Description("Substring matched against element and type names")] string? nameFilter = null,
        [Description("Max elements to return (default 500)")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["linkInstanceId"] = linkInstanceId,
            ["category"] = category ?? string.Empty,
            ["nameFilter"] = nameFilter ?? string.Empty,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_query_linked_elements", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_select_linked_elements"),
     Description("Selects elements INSIDE a linked model in the host Revit UI — like a user picking linked elements interactively. " +
                 "Required: linkInstanceId, elementIds (ids in the LINKED document, e.g. from revit_query_linked_elements). " +
                 "Does not modify model data.")]
    public async Task<string> SelectLinkedElements(
        [Description("Revit link instance element ID in the host model")] long linkInstanceId,
        [Description("Element IDs inside the linked document")] long[] elementIds,
        [Description("Replace current selection (true) or add to it (false)")] bool replaceSelection = true,
        [Description("Zoom the active view to the selected linked elements")] bool zoomToSelection = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["linkInstanceId"] = linkInstanceId,
            ["elementIds"] = elementIds ?? [],
            ["replaceSelection"] = replaceSelection,
            ["zoomToSelection"] = zoomToSelection
        };
        var result = await pipeClient.SendAsync("revit_select_linked_elements", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_select_elements_by_query"),
     Description("Selects elements in the active Revit UI based on category and parameter filters.")]
    public async Task<string> SelectElementsByQuery(
        [Description("Category name")] string? category = null,
        [Description(FiltersDescription)] string? filters = null,
        [Description("Replace current selection")] bool replaceSelection = true,
        [Description("Zoom to selected elements")] bool zoomToSelection = false,
        [Description("Max elements to select (default 500)")] int limit = 500,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(filters, "filters", out var parsedFilters, out var filtersError))
            return FormatBridgeError(filtersError!);

        var args = new Dictionary<string, object?>
        {
            ["category"] = category ?? string.Empty,
            ["filters"] = parsedFilters,
            ["replaceSelection"] = replaceSelection,
            ["zoomToSelection"] = zoomToSelection,
            ["limit"] = limit
        };
        var result = await pipeClient.SendAsync("revit_select_elements_by_query", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_set_parameter"),
     Description("Sets a parameter value on elements. Requires approval. Supports String, Integer, Double, and ElementId storage types. ElementId values can be provided as a numeric element ID or exact element/type name. Runs inside a Revit Transaction. The parameter is resolved by exact name first (a user/shared/family parameter before a built-in one with the same name); a partial name is used only when exactly one parameter matches, and ambiguous names are reported per element with candidates instead of written. The result lists each change with the parameter actually written and its old and new value.")]
    public async Task<string> SetParameter(
        [Description("Parameter name to set. Exact name preferred; a partial name is accepted only when it matches a single parameter.")] string parameterName,
        [Description("Value to set")] string value,
        [Description("If true, only an exact (case-insensitive) name match is written, never a partial one. Recommended for short names such as 'Offset'.")] bool exactMatch = false,
        [Description("Optional BuiltInParameter enum name (e.g. INSTANCE_ELEVATION_PARAM). When set it selects the parameter instead of parameterName.")] string? builtInParameter = null,
        [Description("Optional shared parameter GUID. When set it selects the parameter instead of parameterName.")] string? parameterGuid = null,
        [Description("Parameter scope: Instance or Type")] string scope = "Instance",
        [Description("If true, modify current selection")] bool useSelection = false,
        [Description("Explicit element IDs")] long[]? elementIds = null,
        [Description("Category name")] string? category = null,
        [Description("JSON array of parameter filters")] string? filters = null,
        [Description("Max elements to modify (default 500)")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(filters, "filters", out var parsedFilters, out var filtersError))
            return FormatBridgeError(filtersError!);

        var args = new Dictionary<string, object?>
        {
            ["parameterName"] = parameterName,
            ["value"] = value,
            ["exactMatch"] = exactMatch,
            ["builtInParameter"] = builtInParameter ?? string.Empty,
            ["parameterGuid"] = parameterGuid ?? string.Empty,
            ["scope"] = scope,
            ["useSelection"] = useSelection,
            ["elementIds"] = elementIds ?? [],
            ["category"] = category ?? string.Empty,
            ["filters"] = parsedFilters,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_set_parameter", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_find_elements_by_parameter", ReadOnly = true),
     Description("Finds model elements matching parameter filters. Supports category/selection/IDs, paging, safety caps, summaryOnly, tags, and compact responses. Requires category, filters, elementIds, useSelection, view, or summaryOnly=true; call revit_count_elements first when model categories are unknown. view searches what a view or sheet shows and adds location, bounding box, host, owner view and tags.")]
    public async Task<string> FindElementsByParameter(
        [Description(FiltersDescription)] string? filters = null,
        [Description("Optional category name to restrict search (e.g. 'Fire Alarm Devices')")] string? category = null,
        [Description("If true, scan current Revit selection instead of category/elementIds.")] bool useSelection = false,
        [Description("Explicit element IDs to query.")] long[]? elementIds = null,
        [Description("Optional list of parameter names to include in returned elements")] string[]? returnParameters = null,
        [Description("Include instance parameters. Default true; with view, only when set or when parameter names are given.")] bool? includeInstanceParameters = null,
        [Description("Include type parameters. Heavy/repetitive per element; opt-in. Default false.")] bool includeTypeParameters = false,
        [Description("Max elements to scan/return (default 500).")] int limit = 500,
        [Description("Optional page size for paged results. Clamped by QueryLimits.MaxPageSize (500). Defaults to QueryLimits.DefaultPageSize (100) when omitted.")] int pageSize = -1,
        [Description("Zero-based page index for paged results.")] int page = 0,
        [Description("Maximum parameters returned per element. 0 uses the safety default (40).")] int maxParametersPerElement = 0,
        [Description("Maximum string length for parameter values. 0 uses the safety default (500 chars).")] int truncateStringLength = 0,
        [Description("If true, return category/family summary counts only without building element DTOs. Allows broad model scans.")] bool summaryOnly = false,
        [Description("If true, list the annotation tags attached to each returned element (tag text, tag family/type, owner view). An element can carry multiple tags; an empty list means it has none.")] bool includeTags = false,
        [Description("Default true: identity fields and parameter name/value pairs only. False adds per-parameter metadata (storage type, scope, read-only, GUID, parameter id, raw value) — needed only for a write or an audit.")] bool compact = true,
        [Description("Attach a graph-first routing hint when this broad query matches many elements (default true). False silences it.")] bool graphHint = true,
        [Description("Default true: a whole-category read (no elementIds, selection or filters) of 200+ elements is not run when the model graph is fresh; the result has status graph_first with the calls to make instead. False reads the whole category live.")] bool graphFirst = true,
        [Description(IncludeModelStateDescription)] bool includeModelState = false,
        [Description(IncludeOwnershipDescription)] bool includeOwnership = false,
        [Description(ViewArgDescription)] string? view = null,
        [Description(ViewScopeArgDescription)] string? scope = null,
        [Description(ViewIncludeRoomArgDescription)] bool includeRoom = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(filters, "filters", out var parsedFilters, out var filtersError))
            return FormatBridgeError(filtersError!);

        var args = new Dictionary<string, object?>
        {
            ["category"] = category ?? string.Empty,
            ["filters"] = parsedFilters,
            ["useSelection"] = useSelection,
            ["elementIds"] = elementIds ?? [],
            ["returnParameters"] = returnParameters ?? [],
            ["includeInstanceParameters"] = includeInstanceParameters ?? ViewReadDefaultsToInstanceParameters(view, returnParameters),
            ["includeTypeParameters"] = includeTypeParameters,
            ["limit"] = limit,
            ["pageSize"] = pageSize,
            ["page"] = page,
            ["maxParametersPerElement"] = maxParametersPerElement,
            ["truncateStringLength"] = truncateStringLength,
            ["summaryOnly"] = summaryOnly,
            ["includeTags"] = includeTags,
            ["compact"] = compact,
            ["includeModelState"] = includeModelState,
            ["includeOwnership"] = includeOwnership
        };
        AddViewArgs(args, view, scope, includeRoom);
        args["graphHint"] = graphHint;
        args["graphFirst"] = graphFirst;
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_find_elements_by_parameter", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_elements_info", ReadOnly = true),
     Description("Returns structured element info and selected parameter values. Requires selection, elementIds, category, view, or summaryOnly=true. Supports filters, paging, safety caps, tags, and compact responses. view reads what a view or sheet shows (per viewport for a sheet) and adds location, bounding box, host, owner view and tags.")]
    public async Task<string> GetElementsInfo(
        [Description("If true, use current selection.")] bool useSelection = false,
        [Description("List of element IDs to retrieve.")] long[]? elementIds = null,
        [Description("Category name filter (e.g. 'Fire Alarm Devices').")] string? category = null,
        [Description(FiltersDescription)] string? filters = null,
        [Description("Parameter names to return (partial match). Leave empty for all.")] string[]? parameterNames = null,
        [Description("Include instance parameters. Default true; with view, only when set or when parameter names are given.")] bool? includeInstanceParameters = null,
        [Description("Include type parameters. Heavy/repetitive per element; opt-in. Default false.")] bool includeTypeParameters = false,
        [Description("Max elements to scan/return (default 500).")] int limit = 500,
        [Description("Optional page size for paged results. Clamped by QueryLimits.MaxPageSize (500). Defaults to QueryLimits.DefaultPageSize (100) when omitted.")] int pageSize = -1,
        [Description("Zero-based page index for paged results.")] int page = 0,
        [Description("Maximum parameters returned per element. 0 uses the safety default (40).")] int maxParametersPerElement = 0,
        [Description("Maximum string length for parameter values. 0 uses the safety default (500 chars).")] int truncateStringLength = 0,
        [Description("If true, return category/family summary counts only without element DTOs. Allows broad model scans without category/selection scope.")] bool summaryOnly = false,
        [Description("If true, list the annotation tags attached to each returned element (tag text, tag family/type, owner view). An element can carry multiple tags; an empty list means it has none.")] bool includeTags = false,
        [Description("Default true: identity fields and parameter name/value pairs only. False adds per-parameter metadata (storage type, scope, read-only, GUID, parameter id, raw value) — needed only for a write or an audit.")] bool compact = true,
        [Description("Attach a graph-first routing hint when this broad query matches many elements (default true). False silences it.")] bool graphHint = true,
        [Description("Default true: a whole-category read (no elementIds, selection or filters) of 200+ elements is not run when the model graph is fresh; the result has status graph_first with the calls to make instead. False reads the whole category live.")] bool graphFirst = true,
        [Description(IncludeModelStateDescription)] bool includeModelState = false,
        [Description(IncludeOwnershipDescription)] bool includeOwnership = false,
        [Description(ViewArgDescription)] string? view = null,
        [Description(ViewScopeArgDescription)] string? scope = null,
        [Description(ViewIncludeRoomArgDescription)] bool includeRoom = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(filters, "filters", out var parsedFilters, out var filtersError))
            return FormatBridgeError(filtersError!);

        var args = new Dictionary<string, object?>
        {
            ["useSelection"] = useSelection,
            ["elementIds"] = elementIds ?? [],
            ["category"] = category ?? string.Empty,
            ["filters"] = parsedFilters,
            ["parameterNames"] = parameterNames ?? [],
            ["includeInstanceParameters"] = includeInstanceParameters ?? ViewReadDefaultsToInstanceParameters(view, parameterNames),
            ["includeTypeParameters"] = includeTypeParameters,
            ["limit"] = limit,
            ["pageSize"] = pageSize,
            ["page"] = page,
            ["maxParametersPerElement"] = maxParametersPerElement,
            ["truncateStringLength"] = truncateStringLength,
            ["summaryOnly"] = summaryOnly,
            ["includeTags"] = includeTags,
            ["compact"] = compact,
            ["includeModelState"] = includeModelState,
            ["includeOwnership"] = includeOwnership
        };
        AddViewArgs(args, view, scope, includeRoom);
        args["graphHint"] = graphHint;
        args["graphFirst"] = graphFirst;
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_elements_info", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_group_elements", ReadOnly = true),
     Description("Groups model elements by one or more keys: Category, Family, Type, Level, or Parameter. groupBy is a JSON array of {type, parameterName, scope}. Returns flat rows (for Excel) and nested dict (for AI). Also accepts: category, filters, useSelection, elementIds, includeElements (bool), limit.")]
    public async Task<string> GroupElements(
        [Description("JSON array of groupBy keys: [{type, parameterName, scope}]")] string groupBy,
        [Description("Optional category name to restrict search")] string? category = null,
        [Description(FiltersDescription)] string? filters = null,
        [Description("If true, include element IDs in each group")] bool includeElements = false,
        [Description("Group only the selected elements")] bool useSelection = false,
        [Description("Group only these element ids")] long[]? elementIds = null,
        [Description("Max elements to scan (default 5000)")] int limit = 5000,
        [Description("Attach a graph-first routing hint when this broad query matches many elements (default true). False silences it.")] bool graphHint = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(groupBy, "groupBy", out var parsedGroupBy, out var groupByError))
            return FormatBridgeError(groupByError!);

        if (!TryParseJsonArray(filters, "filters", out var parsedFilters, out var filtersError))
            return FormatBridgeError(filtersError!);

        var args = new Dictionary<string, object?>
        {
            ["groupBy"] = parsedGroupBy,
            ["category"] = category ?? string.Empty,
            ["filters"] = parsedFilters,
            ["includeElements"] = includeElements,
            ["useSelection"] = useSelection,
            ["elementIds"] = elementIds ?? [],
            ["limit"] = limit
        };
        args["graphHint"] = graphHint;
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_group_elements", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_export_query_to_excel", ReadOnly = true),
     Description("Queries model elements and exports results to an .xlsx file. Returns the file path. Accepts: category, filters (JSON array), groupBy (JSON array), parameters (string[] of param names to include), outputMode (Elements/Groups/Both), fileName, useSelection, elementIds, limit.")]
    public async Task<string> ExportQueryToExcel(
        [Description("Optional category name")] string? category = null,
        [Description(FiltersDescription)] string? filters = null,
        [Description("JSON array of groupBy keys")] string? groupBy = null,
        [Description("Parameter names to include as columns")] string[]? parameters = null,
        [Description("What to export: Elements, Groups, or Both")] string outputMode = "Both",
        [Description("Output file name (default RevitMCP_Export.xlsx), or a full path to choose the folder")] string fileName = "RevitMCP_Export.xlsx",
        [Description("Export only the selected elements")] bool useSelection = false,
        [Description("Export only these element ids")] long[]? elementIds = null,
        [Description("Max elements (default 5000)")] int limit = 5000,
        [Description("Attach a graph-first routing hint when this broad query matches many elements (default true). False silences it.")] bool graphHint = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(filters, "filters", out var parsedFilters, out var filtersError))
            return FormatBridgeError(filtersError!);

        if (!TryParseJsonArray(groupBy, "groupBy", out var parsedGroupBy, out var groupByError))
            return FormatBridgeError(groupByError!);

        var args = new Dictionary<string, object?>
        {
            ["category"] = category ?? string.Empty,
            ["filters"] = parsedFilters,
            ["groupBy"] = parsedGroupBy,
            ["parameters"] = parameters ?? [],
            ["outputMode"] = outputMode,
            ["fileName"] = fileName,
            ["useSelection"] = useSelection,
            ["elementIds"] = elementIds ?? [],
            ["limit"] = limit
        };
        args["graphHint"] = graphHint;
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_export_query_to_excel", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private static bool TryParseJsonArray(
        string? json,
        string argumentName,
        out object parsed,
        out string? error)
    {
        parsed = new object[] { };
        error = null;

        if (string.IsNullOrWhiteSpace(json))
            return true;

        try
        {
            var token = Newtonsoft.Json.Linq.JToken.Parse(json);

            if (token is not Newtonsoft.Json.Linq.JArray)
            {
                error = $"{argumentName} must be a JSON array.";
                return false;
            }

            parsed = token;
            return true;
        }
        catch (Exception ex)
        {
            error = $"{argumentName} could not be parsed as JSON array: {ex.Message}";
            return false;
        }
    }

    private static bool TryParseJsonObject(
        string? json,
        string argumentName,
        out object? parsed,
        out string? error)
    {
        parsed = null;
        error = null;
        if (string.IsNullOrWhiteSpace(json))
            return true;

        try
        {
            var token = Newtonsoft.Json.Linq.JToken.Parse(json);
            if (token is not Newtonsoft.Json.Linq.JObject)
            {
                error = $"{argumentName} must be a JSON object.";
                return false;
            }
            parsed = token;
            return true;
        }
        catch (Exception ex)
        {
            error =
                $"{argumentName} could not be parsed as JSON object: {ex.Message}";
            return false;
        }
    }

    private static string FormatBridgeError(string message)
    {
        var response = new
        {
            success = false,
            message,
            durationMs = 0,
            data = (object?)null,
            warnings = Array.Empty<string>(),
            errors = new[] { message }
        };
        return JsonConvert.SerializeObject(response, Formatting.Indented);
    }

    /// <summary>
    /// Converts a value that may be a <see cref="System.Text.Json.JsonElement"/> (as received
    /// from the MCP SDK which uses System.Text.Json) into a Newtonsoft.Json JToken so the
    /// request serialises correctly when sent through the named-pipe.
    /// Without this, JsonElement structs are serialised with their .NET properties (ValueKind,
    /// etc.) instead of the actual JSON content they wrap.
    /// </summary>
    private static object? ToJToken(object? value)
    {
        if (value is null) return null;
        if (value is System.Text.Json.JsonElement je)
            return Newtonsoft.Json.Linq.JToken.Parse(je.GetRawText());
        if (value is Newtonsoft.Json.Linq.JToken jt)
            return jt;
        if (value is object[] arr)
        {
            var ja = new Newtonsoft.Json.Linq.JArray();
            foreach (var item in arr)
            {
                if (item is null) { ja.Add(Newtonsoft.Json.Linq.JValue.CreateNull()); continue; }
                var converted = ToJToken(item);
                ja.Add(converted is Newtonsoft.Json.Linq.JToken token ? token : Newtonsoft.Json.Linq.JToken.FromObject(item));
            }
            return ja;
        }
        return Newtonsoft.Json.Linq.JToken.FromObject(value);
    }

    // ── Issue Reports ─────────────────────────────────────────────────────────

    [McpServerTool(Name = "revit_export_issues"),
     Description("Exports an issue report (IssueReportDto JSON in reportJson) to a file. format: json | excel | markdown | html_dashboard. Writes to disk; requires approval. Returns filePath (+ totalIssues, runId for json/excel/markdown). html_dashboard supports fileName and includeEmbeddedJson.")]
    public async Task<string> ExportIssues(
        [Description("Output format: json | excel | markdown | html_dashboard")] string format,
        [Description("The full IssueReportDto serialised as a JSON string.")] string reportJson,
        [Description("html_dashboard only: output file name (no path). Empty = auto.")] string? fileName = null,
        [Description("html_dashboard only: embed raw JSON for re-import. Default true.")] bool includeEmbeddedJson = true,
        CancellationToken cancellationToken = default)
    {
        var (toolName, args) = (format?.Trim().ToLowerInvariant()) switch
        {
            "json" => ("revit_export_issues_json", new Dictionary<string, object?> { ["reportJson"] = reportJson }),
            "excel" => ("revit_export_issues_excel", new Dictionary<string, object?> { ["reportJson"] = reportJson }),
            "markdown" => ("revit_export_issues_markdown", new Dictionary<string, object?> { ["reportJson"] = reportJson }),
            "html_dashboard" => ("revit_export_issues_html_dashboard", new Dictionary<string, object?>
            {
                ["reportJson"] = reportJson,
                ["fileName"] = fileName,
                ["includeEmbeddedJson"] = includeEmbeddedJson
            }),
            _ => (null, null)
        };

        if (toolName == null)
            return FormatBridgeError($"Invalid format '{format}'. Expected: json, excel, markdown, or html_dashboard.");

        var result = await pipeClient.SendAsync(toolName, args!, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_merge_issue_reports", ReadOnly = true),
     Description("Merges multiple issue reports into one consolidated report. Pass reportJsonArray (array of IssueReportDto JSON strings) and optional title. Returns mergedReport JSON, runId, and summary counts.")]
    public async Task<string> MergeIssueReports(
        [Description("Array of IssueReportDto JSON strings to merge.")] string[] reportJsonArray,
        [Description("Title for the merged report. Default: 'Merged Issue Report'.")] string title = "Merged Issue Report",
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["reportJsonArray"] = reportJsonArray,
            ["title"] = title
        };
        var result = await pipeClient.SendAsync("revit_merge_issue_reports", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Standards ─────────────────────────────────────────────────────────────

    [McpServerTool(Name = "standards_list_sources", ReadOnly = true),
     Description("Lists all company standards sources configured in StandardsSources.json, with enabled/disabled status and file counts.")]
    public async Task<string> StandardsListSources(CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("standards_list_sources", new Dictionary<string, object?>(), cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "standards_index_sources"),
     Description("Indexes company standards documents for search. Can target a specific source or all enabled sources. Use force=true to rebuild stale indexes. Writes the local search index (not read-only; no approval).")]
    public async Task<string> StandardsIndexSources(
        [Description("Source ID to index. Leave null to index all enabled sources.")] string? sourceId = null,
        [Description("Force full re-index even if files are unchanged.")] bool force = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["sourceId"] = sourceId, ["force"] = force };
        var result = await pipeClient.SendAsync("standards_index_sources", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "standards_search", ReadOnly = true),
     Description("Searches indexed company standards documents. Returns relevant chunks with source info, heading and score. Best effort — run standards_index_sources first if results are stale.")]
    public async Task<string> StandardsSearch(
        [Description("The search query (natural language or keywords).")] string query,
        [Description("Maximum number of results to return (1-50). Default 10.")] int maxResults = 10,
        [Description("Limit search to a specific source ID.")] string? sourceId = null,
        [Description("Discipline hint to boost relevance (e.g. 'electrical', 'hvac').")] string? discipline = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["query"] = query, ["maxResults"] = maxResults, ["sourceId"] = sourceId, ["discipline"] = discipline };
        var result = await pipeClient.SendAsync("standards_search", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "standards_get_document_chunk", ReadOnly = true),
     Description("Returns a specific indexed standards document chunk by its chunk ID, with optional surrounding context chunks (contextBefore/contextAfter, 0-5). Use chunk IDs from standards_search results.")]
    public async Task<string> StandardsGetDocumentChunk(
        [Description("Chunk ID to retrieve (from standards_search results).")] string chunkId,
        [Description("Source ID to search within. Leave null to search all indexed sources.")] string? sourceId = null,
        [Description("Number of context chunks before the target (0-5). Default 1.")] int contextBefore = 1,
        [Description("Number of context chunks after the target (0-5). Default 1.")] int contextAfter = 1,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["chunkId"] = chunkId, ["sourceId"] = sourceId, ["contextBefore"] = contextBefore, ["contextAfter"] = contextAfter };
        var result = await pipeClient.SendAsync("standards_get_document_chunk", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "standards_validate_source_config", ReadOnly = true),
     Description("Validates the StandardsSources.json configuration. Reports missing paths and misconfigured sources. Read-only: when no config exists it returns an example to save (exampleConfig) and creates nothing.")]
    public async Task<string> StandardsValidateSourceConfig(CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("standards_validate_source_config", new Dictionary<string, object?>(), cancellationToken);
        return FormatResult(result);
    }

    // ── Skill Admin ───────────────────────────────────────────────────────────

    [McpServerTool(Name = "revit_compare_skill_override_to_master", ReadOnly = true),
     Description("Compares a project skill override against the current company master. Returns a diff of changed task settings, enabled/disabled tasks, new tasks in master, and version mismatches.")]
    public async Task<string> CompareSkillOverrideToMaster(
        [Description("The skill ID to compare (e.g. 'company.delivery.check').")] string skillId,
        [Description("The project ID whose override to load.")] string projectId,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["skillId"] = skillId, ["projectId"] = projectId };
        var result = await pipeClient.SendAsync("revit_compare_skill_override_to_master", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_propose_master_skill_update"),
     Description("Proposes a company master skill update based on a project override. Writes a proposal JSON to the local proposals folder only — NEVER modifies company master files.")]
    public async Task<string> ProposeSkillMasterUpdate(
        [Description("The skill ID to propose an update for.")] string skillId,
        [Description("The project ID whose override contains the proposed changes.")] string projectId,
        [Description("Optional notes describing the reason for the proposal.")] string? notes = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["skillId"] = skillId, ["projectId"] = projectId, ["notes"] = notes };
        var result = await pipeClient.SendAsync("revit_propose_master_skill_update", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_export_skill_override_diff_markdown", ReadOnly = true),
     Description("Exports a Markdown diff report comparing a project skill override to the current company master. Saves to the exports folder. Does not modify any skill files.")]
    public async Task<string> ExportSkillOverrideDiffMarkdown(
        [Description("The skill ID to diff (e.g. 'company.delivery.check').")] string skillId,
        [Description("The project ID whose override to compare.")] string projectId,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["skillId"] = skillId, ["projectId"] = projectId };
        var result = await pipeClient.SendAsync("revit_export_skill_override_diff_markdown", args, cancellationToken);
        return FormatResult(result);
    }

    // ── File System Tools ─────────────────────────────────────────────────────

    [McpServerTool(Name = "file_read_text", ReadOnly = true),
     Description("Reads a UTF-8 text file from a local path. Returns file content and metadata. Default max size 1 MB. Returns an error for missing files, oversized files, or paths outside allowed roots.")]
    public async Task<string> FileReadText(
        [Description("Absolute local path to the file to read.")] string filePath,
        [Description("Maximum file size in bytes to read. 0 uses the default (1 MB).")] int maxBytes = 0,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["filePath"] = filePath,
            ["maxBytes"] = maxBytes
        };
        var result = await pipeClient.SendAsync("file_read_text", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "file_write_text"),
     Description("Writes a UTF-8 text file to disk. Requires user approval. Will not overwrite an existing file unless overwrite=true. Creates parent directories when createDirectories=true. When overwrite=true, creates a timestamped backup by default (backupBeforeOverwrite=true).")]
    public async Task<string> FileWriteText(
        [Description("Absolute local path to write the file to.")] string filePath,
        [Description("Text content to write to the file.")] string content,
        [Description("If true, overwrite the file if it already exists. Default false.")] bool overwrite = false,
        [Description("If true, create missing parent directories automatically. Default true.")] bool createDirectories = true,
        [Description("If true and overwrite=true, create a timestamped backup before overwriting. Default true when overwrite=true.")] bool backupBeforeOverwrite = true,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["filePath"] = filePath,
            ["content"] = content,
            ["overwrite"] = overwrite,
            ["createDirectories"] = createDirectories,
            ["backupBeforeOverwrite"] = backupBeforeOverwrite
        };
        var result = await pipeClient.SendAsync("file_write_text", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "file_inspect", ReadOnly = true),
     Description("Inspects a file or folder: returns existence, type, size, timestamps, attributes and optional SHA-256 hash. Read-only — does not modify any files.")]
    public async Task<string> FileInspect(
        [Description("Absolute local path to the file or folder to inspect.")] string filePath,
        [Description("If true, compute and return the SHA-256 hash of the file. Skipped for files over 100 MB. Default false.")] bool includeHash = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["filePath"] = filePath,
            ["includeHash"] = includeHash
        };
        var result = await pipeClient.SendAsync("file_inspect", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "file_copy"),
     Description("Copies a file to a destination path. Requires user approval. Will not overwrite an existing destination unless overwrite=true.")]
    public async Task<string> FileCopy(
        [Description("Absolute local path of the source file.")] string sourcePath,
        [Description("Absolute local path for the copy destination.")] string destinationPath,
        [Description("If true, overwrite the destination if it already exists. Default false.")] bool overwrite = false,
        [Description("If true, create missing destination directories automatically. Default true.")] bool createDirectories = true,
        [Description("If true, preserve source file creation/modification timestamps on the copy. Default true.")] bool preserveTimestamps = true,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["sourcePath"] = sourcePath,
            ["destinationPath"] = destinationPath,
            ["overwrite"] = overwrite,
            ["createDirectories"] = createDirectories,
            ["preserveTimestamps"] = preserveTimestamps
        };
        var result = await pipeClient.SendAsync("file_copy", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "file_backup"),
     Description("Creates a timestamped backup copy of a file. Requires user approval. Backup name format: <stem>_<suffix>_<yyyy-MM-dd_HHmmss><ext>. Default suffix is 'backup'.")]
    public async Task<string> FileBackup(
        [Description("Absolute local path of the file to back up.")] string filePath,
        [Description("Directory to write the backup into. Defaults to the same directory as the source file.")] string backupDirectory = "",
        [Description("Suffix to include in the backup file name, e.g. 'pre-import'. Default 'backup'.")] string suffix = "backup",
        [Description("If true, preserve source file creation/modification timestamps on the backup. Default true.")] bool preserveTimestamps = true,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["filePath"] = filePath,
            ["backupDirectory"] = backupDirectory,
            ["suffix"] = suffix,
            ["preserveTimestamps"] = preserveTimestamps
        };
        var result = await pipeClient.SendAsync("file_backup", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "file_list_directory", ReadOnly = true),
     Description("Lists files and folders in a local directory. Supports glob-style searchPattern (e.g. *.xlsx), optional recursive traversal, and a maxResults cap.")]
    public async Task<string> FileListDirectory(
        [Description("Absolute local path to the directory to list.")] string folderPath,
        [Description("File search pattern, e.g. *.xlsx or *. Default '*'.")] string searchPattern = "*",
        [Description("If true, include all subdirectory contents recursively. Default false.")] bool recursive = false,
        [Description("Maximum number of entries to return. Default 500.")] int maxResults = 500,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["folderPath"] = folderPath,
            ["searchPattern"] = searchPattern,
            ["recursive"] = recursive,
            ["maxResults"] = maxResults
        };
        var result = await pipeClient.SendAsync("file_list_directory", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Excel Tools ───────────────────────────────────────────────────────────

    [McpServerTool(Name = "excel_inspect_workbook", ReadOnly = true),
     Description("Reads Excel workbook metadata — sheet names, used ranges, detected headers — without modifying the file. Optionally returns preview rows.")]
    public async Task<string> ExcelInspectWorkbook(
        [Description("Absolute path to the .xlsx or .xlsm file.")] string filePath,
        [Description("If true, include preview data rows from each sheet. Default false.")] bool includePreviewRows = false,
        [Description("Number of preview data rows to return per sheet. Default 10.")] int previewRowCount = 10,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["filePath"] = filePath,
            ["includePreviewRows"] = includePreviewRows,
            ["previewRowCount"] = previewRowCount
        };
        var result = await pipeClient.SendAsync("excel_inspect_workbook", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "excel_read_range", ReadOnly = true),
     Description("Reads a specific cell range from an Excel worksheet. Returns cell values, optional formulas, and data types. Read-only.")]
    public async Task<string> ExcelReadRange(
        [Description("Absolute path to the .xlsx or .xlsm file.")] string filePath,
        [Description("Exact worksheet name.")] string worksheetName,
        [Description("Cell range address, e.g. A1:H20.")] string rangeAddress,
        [Description("If true, include formula strings in addition to computed values. Default false.")] bool includeFormulas = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["filePath"] = filePath,
            ["worksheetName"] = worksheetName,
            ["rangeAddress"] = rangeAddress,
            ["includeFormulas"] = includeFormulas
        };
        var result = await pipeClient.SendAsync("excel_read_range", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "excel_update_cells"),
     Description("Updates specific cells in an existing Excel file without changing workbook formatting. Requires user approval. Creates a timestamped backup by default. Set dryRun=true to preview changes without saving.")]
    public async Task<string> ExcelUpdateCells(
        [Description("Absolute path to the .xlsx file.")] string filePath,
        [Description("Exact worksheet name.")] string worksheetName,
        [Description("Array of cell updates: [{\"cell\": \"B12\", \"value\": \"New text\"}, ...]")] object[] updates,
        [Description("If true, create a timestamped backup copy before saving. Default true.")] bool backupBeforeSave = true,
        [Description("If true, preview changes without saving or creating a backup. Default false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["filePath"] = filePath,
            ["worksheetName"] = worksheetName,
            ["updates"] = ToJToken(updates),
            ["backupBeforeSave"] = backupBeforeSave,
            ["dryRun"] = dryRun
        };
        var result = await pipeClient.SendAsync("excel_update_cells", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "excel_insert_rows"),
     Description("Inserts rows at a given row number in an Excel worksheet, copying styles from a template row. Row values are keyed by column letter (A, B, C…). Requires user approval. Set dryRun=true to preview without modifying.")]
    public async Task<string> ExcelInsertRows(
        [Description("Absolute path to the .xlsx file.")] string filePath,
        [Description("Exact worksheet name.")] string worksheetName,
        [Description("1-based row number to insert before.")] int insertAtRow,
        [Description("1-based row number to copy styles from. Defaults to the row above insertAtRow.")] int copyStyleFromRow = 0,
        [Description("Rows to insert as objects keyed by column letter: [{\"A\": \"val1\", \"B\": \"val2\"}, ...]")] object[]? rows = null,
        [Description("If true, create a timestamped backup before saving. Default true.")] bool backupBeforeSave = true,
        [Description("If true, preview the insert without saving or creating a backup. Default false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["filePath"] = filePath,
            ["worksheetName"] = worksheetName,
            ["insertAtRow"] = insertAtRow,
            ["copyStyleFromRow"] = copyStyleFromRow > 0 ? copyStyleFromRow : (insertAtRow > 1 ? insertAtRow - 1 : 1),
            ["rows"] = ToJToken(rows ?? []),
            ["backupBeforeSave"] = backupBeforeSave,
            ["dryRun"] = dryRun
        };
        var result = await pipeClient.SendAsync("excel_insert_rows", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "excel_append_table_rows"),
     Description("Appends rows after the last data row in an Excel worksheet, matching values to columns by header name. Optionally targets a named Excel table. Requires user approval. Set dryRun=true to preview without modifying.")]
    public async Task<string> ExcelAppendTableRows(
        [Description("Absolute path to the .xlsx file.")] string filePath,
        [Description("Exact worksheet name.")] string worksheetName,
        [Description("Named Excel table to extend. Leave empty to auto-detect the header region.")] string tableName = "",
        [Description("If true, match row keys to column headers by name (case-insensitive). Default true.")] bool matchHeaders = true,
        [Description("Rows to append as objects keyed by header name: [{\"Dokumendi nr\": \"1626_EL\", \"Nimetus\": \"Plaan\"}, ...]")] object[]? rows = null,
        [Description("If true, create a timestamped backup before saving. Default true.")] bool backupBeforeSave = true,
        [Description("If true, preview the append without saving or creating a backup. Default false.")] bool dryRun = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["filePath"] = filePath,
            ["worksheetName"] = worksheetName,
            ["tableName"] = tableName,
            ["matchHeaders"] = matchHeaders,
            ["rows"] = ToJToken(rows ?? []),
            ["backupBeforeSave"] = backupBeforeSave,
            ["dryRun"] = dryRun
        };
        var result = await pipeClient.SendAsync("excel_append_table_rows", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_text_notes", ReadOnly = true),
     Description("Returns text note elements (text boxes placed via the Revit Text command) from the active document. Default scope is the active view. Pass viewId=0 for all views, or a specific view element ID. Supports text content filtering and selection-based reading. Each note has its boundingBox (minX, minY, maxX, maxY in view or sheet mm), lineCount (estimated rows including wrapping) and paragraphCount, to plan space before writing.")]
    public async Task<string> GetTextNotes(
        [Description("Scope: -1 or omit = active view, 0 = all views, >0 = specific view element ID.")] long viewId = -1,
        [Description("Case-insensitive substring filter on text content. Leave empty to return all.")] string? textFilter = null,
        [Description("If true, read text notes from the current Revit selection only.")] bool useSelection = false,
        [Description("Maximum number of text notes to return. Default 200.")] int limit = 200,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["viewId"]      = viewId,
            ["textFilter"]  = textFilter ?? string.Empty,
            ["useSelection"] = useSelection,
            ["limit"]       = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_text_notes", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_place_family_instances"),
     Description("Places instances of a loaded family type at given points (millimetres). Handles model components (level-based) and detail items (view-based) automatically from the family's placement type. For a level-based family z is the height above the level (Elevation from Level), not a model coordinate, so pass levelName; pointMm in the result is where each instance ended up in model coordinates. Pick the type via typeId, or familyName and/or typeName (partial match; ambiguity returns candidates). Optional per-point rotationDegrees, levelName, viewId (detail items), hostElementId (hosted families). Face-based families that should sit on a wall, ceiling or floor face — including faces in linked models — are placed with revit_place_on_face instead. Requires approval; reversible via Revit Undo.")]
    public async Task<string> PlaceFamilyInstances(
        [Description("JSON array of placement points in mm: [{x, y, z, rotationDegrees}]. x and y are model coordinates; z is the height above the level for level-based families.")] string placements,
        [Description("Family name to place (partial match).")] string? familyName = null,
        [Description("Type name within the family (partial match).")] string? typeName = null,
        [Description("Exact family type element ID — skips name matching.")] long typeId = 0,
        [Description("Level name for level-based placement. Defaults to the active plan view's level, else the level nearest each point's z.")] string? levelName = null,
        [Description("View element ID for view-based (detail item) placement. Defaults to the active view.")] long viewId = 0,
        [Description("Host element ID for hosted or work-plane-based families (e.g. a wall).")] long hostElementId = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(placements, "placements", out var parsedPlacements, out var placementsError))
            return FormatBridgeError(placementsError!);

        var args = new Dictionary<string, object?>
        {
            ["placements"] = parsedPlacements,
            ["familyName"] = familyName ?? string.Empty,
            ["typeName"] = typeName ?? string.Empty,
            ["typeId"] = typeId,
            ["levelName"] = levelName ?? string.Empty,
            ["viewId"] = viewId,
            ["hostElementId"] = hostElementId
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_place_family_instances", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Placing Items From a DWG ──────────────────────────────────────────────

    [McpServerTool(Name = "revit_get_cad_placement_points", ReadOnly = true),
     Description("Reads candidate placement locations out of an imported or linked DWG. Call WITHOUT layers first: it returns every CAD layer with counts of block inserts, points, circles, curves and text, plus the height range each sits at — show that to the user and ask which layers hold the locations, and whether a mounting height is needed. Call again WITH layers to get the points in millimetres, including the rotation carried over from block references. includeExtents=true also gives each block's size: bounding box (minX, minY, maxX, maxY), widthMm, depthMm, rotation, the outline of equipment drawn as blocks. All coordinates are in host model mm with the link transform applied, so there is no need to open the DWG to compare. Read-only.")]
    public async Task<string> GetCadPlacementPoints(
        [Description("CAD layer names to read points from; omit for the layer inventory")] string[]? layers = null,
        [Description("CAD import element ID (required when the model has several CAD files)")] long importInstanceId = 0,
        [Description("Which geometry counts as a location: block | point | circle (default: all three)")] string[]? pointSources = null,
        [Description("Merge marks closer than this into one location, in mm (default 1)")] double mergeToleranceMm = 1,
        [Description("Maximum points to return (default 200, max 2000)")] int limit = 200,
        [Description("Also return each block's size: bounding box in host mm, width, depth, rotation")] bool includeExtents = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["layers"] = layers ?? [],
            ["importInstanceId"] = importInstanceId,
            ["pointSources"] = pointSources ?? [],
            ["mergeToleranceMm"] = mergeToleranceMm,
            ["limit"] = limit,
            ["includeExtents"] = includeExtents
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_cad_placement_points", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_preview_place_from_cad", ReadOnly = true),
     Description("Previews placing a family at every location a DWG marks, WITHOUT changing the model. Same arguments as revit_place_from_cad. Returns how many instances would be created, how many locations already have one, the elevation they would land at, and a sample of the points.")]
    public Task<string> PreviewPlaceFromCad(
        [Description("CAD layer names holding the locations — ask the user, names differ per project")] string[] layers,
        [Description("Elevation source: dwg (keep the drawing height) | level (levelName + offsetMm) | explicit (elevationMm)")] string elevationMode,
        [Description("Family type element ID to place")] long typeId = 0,
        [Description("Family name (partial match) when typeId is omitted")] string? familyName = null,
        [Description("Type name (partial match) when typeId is omitted")] string? typeName = null,
        [Description("Level name — required for elevationMode=level, also used as the placement level")] string? levelName = null,
        [Description("Height above the level, in mm (elevationMode=level)")] double offsetMm = 0,
        [Description("Absolute elevation in mm (elevationMode=explicit)")] double elevationMm = 0,
        [Description("CAD import element ID (required when the model has several CAD files)")] long importInstanceId = 0,
        [Description("Which geometry counts as a location: block | point | circle (default: all three)")] string[]? pointSources = null,
        [Description("Merge marks closer than this into one location, in mm (default 1)")] double mergeToleranceMm = 1,
        [Description("Carry the block reference's rotation onto the instance (default true)")] bool applyBlockRotation = true,
        [Description("Extra rotation applied on top, in degrees")] double rotationOffsetDegrees = 0,
        [Description("Skip locations that already have an instance of this type (default true)")] bool skipExisting = true,
        [Description("How close an existing instance counts as the same location, in mm (default 50)")] double duplicateToleranceMm = 50,
        [Description("Cap on instances created (default 500, max 2000)")] int maxInstances = 500,
        [Description("View element ID for view-based (detail item) families")] long viewId = 0,
        [Description("Host element ID for hosted families")] long hostElementId = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendPlaceFromCad(
            "revit_preview_place_from_cad", layers, elevationMode, typeId, familyName, typeName, levelName,
            offsetMm, elevationMm, importInstanceId, pointSources, mergeToleranceMm, applyBlockRotation,
            rotationOffsetDegrees, skipExisting, duplicateToleranceMm, maxInstances, viewId, hostElementId,
            document, cancellationToken);

    [McpServerTool(Name = "revit_place_from_cad"),
     Description("Places a family at every location an imported DWG marks — block inserts, points, or circles on the layers you name. Requires approval. Layer names differ per project, so ask the user which layers hold the locations. A 2D drawing carries no mounting height, so elevationMode must be stated: 'dwg' keeps the drawing height, 'level' takes levelName + offsetMm, 'explicit' takes an absolute elevationMm. skipExisting (default true) means re-running tops the model up instead of doubling every location. Run revit_preview_place_from_cad first.")]
    public Task<string> PlaceFromCad(
        [Description("CAD layer names holding the locations — ask the user, names differ per project")] string[] layers,
        [Description("Elevation source: dwg (keep the drawing height) | level (levelName + offsetMm) | explicit (elevationMm)")] string elevationMode,
        [Description("Family type element ID to place")] long typeId = 0,
        [Description("Family name (partial match) when typeId is omitted")] string? familyName = null,
        [Description("Type name (partial match) when typeId is omitted")] string? typeName = null,
        [Description("Level name — required for elevationMode=level, also used as the placement level")] string? levelName = null,
        [Description("Height above the level, in mm (elevationMode=level)")] double offsetMm = 0,
        [Description("Absolute elevation in mm (elevationMode=explicit)")] double elevationMm = 0,
        [Description("CAD import element ID (required when the model has several CAD files)")] long importInstanceId = 0,
        [Description("Which geometry counts as a location: block | point | circle (default: all three)")] string[]? pointSources = null,
        [Description("Merge marks closer than this into one location, in mm (default 1)")] double mergeToleranceMm = 1,
        [Description("Carry the block reference's rotation onto the instance (default true)")] bool applyBlockRotation = true,
        [Description("Extra rotation applied on top, in degrees")] double rotationOffsetDegrees = 0,
        [Description("Skip locations that already have an instance of this type (default true)")] bool skipExisting = true,
        [Description("How close an existing instance counts as the same location, in mm (default 50)")] double duplicateToleranceMm = 50,
        [Description("Cap on instances created (default 500, max 2000)")] int maxInstances = 500,
        [Description("View element ID for view-based (detail item) families")] long viewId = 0,
        [Description("Host element ID for hosted families")] long hostElementId = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendPlaceFromCad(
            "revit_place_from_cad", layers, elevationMode, typeId, familyName, typeName, levelName,
            offsetMm, elevationMm, importInstanceId, pointSources, mergeToleranceMm, applyBlockRotation,
            rotationOffsetDegrees, skipExisting, duplicateToleranceMm, maxInstances, viewId, hostElementId,
            document, cancellationToken);

    private async Task<string> SendPlaceFromCad(
        string toolName,
        string[] layers,
        string elevationMode,
        long typeId,
        string? familyName,
        string? typeName,
        string? levelName,
        double offsetMm,
        double elevationMm,
        long importInstanceId,
        string[]? pointSources,
        double mergeToleranceMm,
        bool applyBlockRotation,
        double rotationOffsetDegrees,
        bool skipExisting,
        double duplicateToleranceMm,
        int maxInstances,
        long viewId,
        long hostElementId,
        string? document,
        CancellationToken cancellationToken)
    {
        if (layers == null || layers.Length == 0)
            return FormatBridgeError(
                "layers is required. Run revit_get_cad_placement_points without layers, show the user " +
                "which layers carry blocks, points or circles, and ask which ones hold the locations.");

        if (string.IsNullOrWhiteSpace(elevationMode))
            return FormatBridgeError(
                "elevationMode is required: 'dwg', 'level' (with levelName and offsetMm), or " +
                "'explicit' (with elevationMm). A 2D drawing has no mounting height — ask the user.");

        var args = new Dictionary<string, object?>
        {
            ["layers"] = layers,
            ["elevationMode"] = elevationMode,
            ["typeId"] = typeId,
            ["familyName"] = familyName ?? "",
            ["typeName"] = typeName ?? "",
            ["levelName"] = levelName ?? "",
            ["offsetMm"] = offsetMm,
            ["elevationMm"] = elevationMm,
            ["importInstanceId"] = importInstanceId,
            ["pointSources"] = pointSources ?? [],
            ["mergeToleranceMm"] = mergeToleranceMm,
            ["applyBlockRotation"] = applyBlockRotation,
            ["rotationOffsetDegrees"] = rotationOffsetDegrees,
            ["skipExisting"] = skipExisting,
            ["duplicateToleranceMm"] = duplicateToleranceMm,
            ["maxInstances"] = maxInstances,
            ["viewId"] = viewId,
            ["hostElementId"] = hostElementId
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(toolName, args, cancellationToken);
        return FormatResult(result);
    }

    // ── Placing From Loose CAD Geometry ───────────────────────────────────────
    // For drawings that never made their symbols into blocks: the fixtures are reconstructed from
    // the line work itself. The Revit API cannot read DWG text, so the drawing's type marks are not
    // available and shapes are identified by size.

    [McpServerTool(Name = "revit_get_cad_shapes", ReadOnly = true),
     Description("Finds the size, outline and bounding box of equipment drawn as loose lines in a linked or imported DWG (for blocks: revit_get_cad_placement_points includeExtents=true). Coordinates are in host model mm with the link transform applied, so there is no need to open the DWG to compare. Reconstructs fixtures from loose CAD line work — symbols drawn as bare lines, rectangles or circles that were never made into blocks, so revit_get_cad_placement_points finds nothing on them. Touching segments are grouped into one fixture and the smallest box around the group gives its centre and the angle it was drawn at. Call WITHOUT layers first for the layer inventory, then again WITH layers for the fixtures plus a signature table (e.g. 'rectangle 1200x200' x28) — those signatures are what revit_place_from_cad_shapes maps to family types. The Revit API cannot read DWG text, so the drawing's type marks (V11.1 and the like) are NOT available: tell the user that fixtures are identified by size, not by label. Read-only.")]
    public async Task<string> GetCadShapes(
        [Description("CAD layer names to reconstruct fixtures from; omit for the layer inventory")] string[]? layers = null,
        [Description("CAD import element ID (required when the model has several CAD files)")] long importInstanceId = 0,
        [Description("How close two endpoints must be to count as touching, in mm (default 2)")] double joinToleranceMm = 2,
        [Description("Size bucket for the signature, in mm (default 10) — no two drawn symbols measure exactly alike")] double signatureBucketMm = 10,
        [Description("Clusters longer than this are flagged as drawing line work, not fixtures, in mm (default 3000)")] double maxShapeSizeMm = 3000,
        [Description("Maximum fixtures to return (default 200, max 2000)")] int limit = 200,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["layers"] = layers ?? [],
            ["importInstanceId"] = importInstanceId,
            ["joinToleranceMm"] = joinToleranceMm,
            ["signatureBucketMm"] = signatureBucketMm,
            ["maxShapeSizeMm"] = maxShapeSizeMm,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_cad_shapes", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_preview_place_from_cad_shapes", ReadOnly = true),
     Description("Previews placing families on fixtures reconstructed from loose CAD line work, WITHOUT changing the model. Same arguments as revit_place_from_cad_shapes. Returns the signature table with the family type each one resolved to, how many instances would be created, how many fixtures already have one, and which signatures still have no type.")]
    public Task<string> PreviewPlaceFromCadShapes(
        [Description("CAD layer names holding the fixtures — ask the user, names differ per project")] string[] layers,
        [Description("Elevation source: dwg (keep the drawing height) | level (levelName + offsetMm) | explicit (elevationMm)")] string elevationMode,
        [Description("Signature-to-type map, JSON array: [{\"signature\": \"rectangle 1200x200\", \"typeId\": 123}] or the same with familyName/typeName")] string? typeMap = null,
        [Description("Level name — required for elevationMode=level, also used as the placement level")] string? levelName = null,
        [Description("Height above the level, in mm (elevationMode=level)")] double offsetMm = 0,
        [Description("Absolute elevation in mm (elevationMode=explicit)")] double elevationMm = 0,
        [Description("CAD import element ID (required when the model has several CAD files)")] long importInstanceId = 0,
        [Description("How close two endpoints must be to count as touching, in mm (default 2)")] double joinToleranceMm = 2,
        [Description("Size bucket for the signature, in mm (default 10)")] double signatureBucketMm = 10,
        [Description("Clusters longer than this are skipped as drawing line work, in mm (default 3000)")] double maxShapeSizeMm = 3000,
        [Description("Match unmapped signatures against the family's own footprint (default true)")] bool autoMatchTypes = true,
        [Description("Restrict auto-matching to families whose name contains this")] string? autoMatchFamilyName = null,
        [Description("Restrict auto-matching to this category, e.g. 'Lighting Fixtures'")] string? autoMatchCategory = null,
        [Description("How far a family footprint may differ and still auto-match, in mm (default 50)")] double autoMatchToleranceMm = 50,
        [Description("Carry the drawn rotation onto the instance (default true)")] bool applyShapeRotation = true,
        [Description("Extra rotation applied on top, in degrees")] double rotationOffsetDegrees = 0,
        [Description("Skip fixtures that already have an instance of their type (default true)")] bool skipExisting = true,
        [Description("How close an existing instance counts as the same fixture, in mm (default 50)")] double duplicateToleranceMm = 50,
        [Description("Cap on instances created (default 500, max 2000)")] int maxInstances = 500,
        [Description("View element ID for view-based (detail item) families")] long viewId = 0,
        [Description("Host element ID for hosted families")] long hostElementId = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendPlaceFromCadShapes(
            "revit_preview_place_from_cad_shapes", layers, elevationMode, typeMap, levelName, offsetMm,
            elevationMm, importInstanceId, joinToleranceMm, signatureBucketMm, maxShapeSizeMm,
            autoMatchTypes, autoMatchFamilyName, autoMatchCategory, autoMatchToleranceMm,
            applyShapeRotation, rotationOffsetDegrees, skipExisting, duplicateToleranceMm, maxInstances,
            viewId, hostElementId, document, cancellationToken);

    [McpServerTool(Name = "revit_place_from_cad_shapes"),
     Description("Places families on fixtures reconstructed from loose CAD line work — symbols drawn as bare lines or circles that were never made into blocks. Touching segments are grouped into one fixture; the smallest box around the group gives the insertion point and the rotation. Requires approval. Layer names differ per project, so ask the user which layers hold the fixtures. A 2D drawing carries no mounting height, so elevationMode must be stated. Types come from typeMap keyed on shape signature; unmapped signatures fall back to matching the family's own footprint and are skipped when nothing fits unambiguously. The Revit API cannot read DWG text, so the drawing's type marks (V11.1 and the like) cannot be used — say so rather than implying the labels were read. Run revit_preview_place_from_cad_shapes first.")]
    public Task<string> PlaceFromCadShapes(
        [Description("CAD layer names holding the fixtures — ask the user, names differ per project")] string[] layers,
        [Description("Elevation source: dwg (keep the drawing height) | level (levelName + offsetMm) | explicit (elevationMm)")] string elevationMode,
        [Description("Signature-to-type map, JSON array: [{\"signature\": \"rectangle 1200x200\", \"typeId\": 123}] or the same with familyName/typeName")] string? typeMap = null,
        [Description("Level name — required for elevationMode=level, also used as the placement level")] string? levelName = null,
        [Description("Height above the level, in mm (elevationMode=level)")] double offsetMm = 0,
        [Description("Absolute elevation in mm (elevationMode=explicit)")] double elevationMm = 0,
        [Description("CAD import element ID (required when the model has several CAD files)")] long importInstanceId = 0,
        [Description("How close two endpoints must be to count as touching, in mm (default 2)")] double joinToleranceMm = 2,
        [Description("Size bucket for the signature, in mm (default 10)")] double signatureBucketMm = 10,
        [Description("Clusters longer than this are skipped as drawing line work, in mm (default 3000)")] double maxShapeSizeMm = 3000,
        [Description("Match unmapped signatures against the family's own footprint (default true)")] bool autoMatchTypes = true,
        [Description("Restrict auto-matching to families whose name contains this")] string? autoMatchFamilyName = null,
        [Description("Restrict auto-matching to this category, e.g. 'Lighting Fixtures'")] string? autoMatchCategory = null,
        [Description("How far a family footprint may differ and still auto-match, in mm (default 50)")] double autoMatchToleranceMm = 50,
        [Description("Carry the drawn rotation onto the instance (default true)")] bool applyShapeRotation = true,
        [Description("Extra rotation applied on top, in degrees")] double rotationOffsetDegrees = 0,
        [Description("Skip fixtures that already have an instance of their type (default true)")] bool skipExisting = true,
        [Description("How close an existing instance counts as the same fixture, in mm (default 50)")] double duplicateToleranceMm = 50,
        [Description("Cap on instances created (default 500, max 2000)")] int maxInstances = 500,
        [Description("View element ID for view-based (detail item) families")] long viewId = 0,
        [Description("Host element ID for hosted families")] long hostElementId = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendPlaceFromCadShapes(
            "revit_place_from_cad_shapes", layers, elevationMode, typeMap, levelName, offsetMm,
            elevationMm, importInstanceId, joinToleranceMm, signatureBucketMm, maxShapeSizeMm,
            autoMatchTypes, autoMatchFamilyName, autoMatchCategory, autoMatchToleranceMm,
            applyShapeRotation, rotationOffsetDegrees, skipExisting, duplicateToleranceMm, maxInstances,
            viewId, hostElementId, document, cancellationToken);

    private async Task<string> SendPlaceFromCadShapes(
        string toolName,
        string[] layers,
        string elevationMode,
        string? typeMap,
        string? levelName,
        double offsetMm,
        double elevationMm,
        long importInstanceId,
        double joinToleranceMm,
        double signatureBucketMm,
        double maxShapeSizeMm,
        bool autoMatchTypes,
        string? autoMatchFamilyName,
        string? autoMatchCategory,
        double autoMatchToleranceMm,
        bool applyShapeRotation,
        double rotationOffsetDegrees,
        bool skipExisting,
        double duplicateToleranceMm,
        int maxInstances,
        long viewId,
        long hostElementId,
        string? document,
        CancellationToken cancellationToken)
    {
        if (layers == null || layers.Length == 0)
            return FormatBridgeError(
                "layers is required. Run revit_get_cad_shapes without layers, show the user which " +
                "layers carry curves, and ask which ones hold the fixtures.");

        if (string.IsNullOrWhiteSpace(elevationMode))
            return FormatBridgeError(
                "elevationMode is required: 'dwg', 'level' (with levelName and offsetMm), or " +
                "'explicit' (with elevationMm). A 2D drawing has no mounting height — ask the user.");

        var args = new Dictionary<string, object?>
        {
            ["layers"] = layers,
            ["elevationMode"] = elevationMode,
            ["typeMap"] = typeMap ?? "",
            ["levelName"] = levelName ?? "",
            ["offsetMm"] = offsetMm,
            ["elevationMm"] = elevationMm,
            ["importInstanceId"] = importInstanceId,
            ["joinToleranceMm"] = joinToleranceMm,
            ["signatureBucketMm"] = signatureBucketMm,
            ["maxShapeSizeMm"] = maxShapeSizeMm,
            ["autoMatchTypes"] = autoMatchTypes,
            ["autoMatchFamilyName"] = autoMatchFamilyName ?? "",
            ["autoMatchCategory"] = autoMatchCategory ?? "",
            ["autoMatchToleranceMm"] = autoMatchToleranceMm,
            ["applyShapeRotation"] = applyShapeRotation,
            ["rotationOffsetDegrees"] = rotationOffsetDegrees,
            ["skipExisting"] = skipExisting,
            ["duplicateToleranceMm"] = duplicateToleranceMm,
            ["maxInstances"] = maxInstances,
            ["viewId"] = viewId,
            ["hostElementId"] = hostElementId
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(toolName, args, cancellationToken);
        return FormatResult(result);
    }

    // ── Element Alignment ─────────────────────────────────────────────────────

    [McpServerTool(Name = "revit_preview_align_elements", ReadOnly = true),
     Description("Previews moving elements against the nearest wall, ceiling, floor, or whatever is closest, WITHOUT changes. Same arguments as revit_align_elements. Returns per element the surface it would land on (kind, source model, category, current gap, move distance) plus the other surfaces found in range, so a linked IFC that maps walls onto Generic Models can be checked before moving anything.")]
    public Task<string> PreviewAlignElements(
        [Description("Surface to align against: wall | ceiling | floor | nearest")] string surface,
        [Description("Host-model element IDs to move")] long[]? elementIds = null,
        [Description("Align the current Revit selection instead of elementIds")] bool useSelection = false,
        [Description("How far to look for a surface, in mm (default 3000, max 50000)")] double searchRadiusMm = 3000,
        [Description("Clearance to leave against the surface, in mm; negative embeds")] double gapMm = 0,
        [Description("Where to search: both | links | host (default both)")] string scope = "both",
        [Description("Only accept surfaces on elements of these categories (default: any)")] string[]? targetCategories = null,
        [Description("Only search these link instance IDs (default: all loaded links)")] long[]? linkInstanceIds = null,
        [Description("Also turn each element square to the wall it lands on (default false)")] bool rotateToSurface = false,
        [Description("How far a face may tilt and still count as wall/ceiling/floor, in degrees (1-44, default 30)")] double angleToleranceDegrees = 30,
        [Description("Horizontal directions sampled when looking for a wall (4-32, default 8)")] int horizontalSamples = 8,
        [Description("3D view used for ray casting; defaults to the active 3D view, else the least clipped 3D view (isometric without a section box first)")] long searchViewId = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendAlignElements(
            "revit_preview_align_elements", surface, elementIds, useSelection, searchRadiusMm, gapMm, scope,
            targetCategories, linkInstanceIds, rotateToSurface, angleToleranceDegrees, horizontalSamples,
            searchViewId, document, cancellationToken);

    [McpServerTool(Name = "revit_align_elements"),
     Description("Moves elements until they sit against the nearest wall, ceiling, floor, or whatever is closest. Requires approval. Surfaces are found by ray casting through the host model and loaded links, and classified by face orientation rather than category, so walls and slabs a linked IFC mapped onto Generic Models are still found. Run revit_preview_align_elements first.")]
    public Task<string> AlignElements(
        [Description("Surface to align against: wall | ceiling | floor | nearest")] string surface,
        [Description("Host-model element IDs to move")] long[]? elementIds = null,
        [Description("Align the current Revit selection instead of elementIds")] bool useSelection = false,
        [Description("How far to look for a surface, in mm (default 3000, max 50000)")] double searchRadiusMm = 3000,
        [Description("Clearance to leave against the surface, in mm; negative embeds")] double gapMm = 0,
        [Description("Where to search: both | links | host (default both)")] string scope = "both",
        [Description("Only accept surfaces on elements of these categories (default: any)")] string[]? targetCategories = null,
        [Description("Only search these link instance IDs (default: all loaded links)")] long[]? linkInstanceIds = null,
        [Description("Also turn each element square to the wall it lands on (default false)")] bool rotateToSurface = false,
        [Description("How far a face may tilt and still count as wall/ceiling/floor, in degrees (1-44, default 30)")] double angleToleranceDegrees = 30,
        [Description("Horizontal directions sampled when looking for a wall (4-32, default 8)")] int horizontalSamples = 8,
        [Description("3D view used for ray casting; defaults to the active 3D view, else the least clipped 3D view (isometric without a section box first)")] long searchViewId = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendAlignElements(
            "revit_align_elements", surface, elementIds, useSelection, searchRadiusMm, gapMm, scope,
            targetCategories, linkInstanceIds, rotateToSurface, angleToleranceDegrees, horizontalSamples,
            searchViewId, document, cancellationToken);

    private async Task<string> SendAlignElements(
        string toolName,
        string surface,
        long[]? elementIds,
        bool useSelection,
        double searchRadiusMm,
        double gapMm,
        string scope,
        string[]? targetCategories,
        long[]? linkInstanceIds,
        bool rotateToSurface,
        double angleToleranceDegrees,
        int horizontalSamples,
        long searchViewId,
        string? document,
        CancellationToken cancellationToken)
    {
        if ((elementIds == null || elementIds.Length == 0) && !useSelection)
            return FormatBridgeError("Provide elementIds, or set useSelection=true to align the current selection.");

        var args = new Dictionary<string, object?>
        {
            ["surface"] = surface ?? "",
            ["elementIds"] = elementIds ?? [],
            ["useSelection"] = useSelection,
            ["searchRadiusMm"] = searchRadiusMm,
            ["gapMm"] = gapMm,
            ["scope"] = scope ?? "both",
            ["targetCategories"] = targetCategories ?? [],
            ["linkInstanceIds"] = linkInstanceIds ?? [],
            ["rotateToSurface"] = rotateToSurface,
            ["angleToleranceDegrees"] = angleToleranceDegrees,
            ["horizontalSamples"] = horizontalSamples,
            ["searchViewId"] = searchViewId
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(toolName, args, cancellationToken);
        return FormatResult(result);
    }

    // ── Alignment Within A View ───────────────────────────────────────────────

    [McpServerTool(Name = "revit_preview_align_in_view", ReadOnly = true),
     Description("Previews lining elements up in a view WITHOUT changes: tags, text notes, detail lines, dimensions, viewports on a sheet, and model elements. Same arguments as revit_align_in_view. Returns per element the slide it would make in mm and which way, what was measured (bounding box or anchor point), and how far out of line the set currently is.")]
    public Task<string> PreviewAlignInView(
        [Description("How to line them up: left | right | top | bottom | centerVertical | centerHorizontal | distributeHorizontal | distributeVertical")] string mode,
        [Description("Element IDs to line up, in the order 'first' and 'last' refer to")] long[]? elementIds = null,
        [Description("Align the current Revit selection instead of elementIds")] bool useSelection = false,
        [Description("Which element sets the line: extreme (default, the outermost one) | first | last | min | max | average")] string alignTo = "extreme",
        [Description("Align everything to this element; it stays put. Must be one of the elements being aligned.")] long referenceElementId = 0,
        [Description("What a distribute equalises: centers (default) or gaps between bounding boxes")] string spread = "centers",
        [Description("Fixed distribute spacing in mm; 0 (default) fills the span the elements already occupy")] double spacingMm = 0,
        [Description("What to measure: auto (default; bounding box, but the anchor point for tags and text with leaders) | boundingBox | origin")] string anchor = "auto",
        [Description("View or sheet the alignment happens in; defaults to the active view")] long viewId = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendAlignInView(
            "revit_preview_align_in_view", mode, elementIds, useSelection, alignTo, referenceElementId,
            spread, spacingMm, anchor, viewId, document, cancellationToken);

    [McpServerTool(Name = "revit_align_in_view"),
     Description("Lines elements up in a view the way a drafting Align tool does — tags, text notes, detail lines, dimensions, viewports on a sheet, and model elements. Requires approval. Edge modes (left/right/top/bottom) and centre modes align onto a common line; distributeHorizontal/distributeVertical spread them evenly between the two outermost. Everything moves in the plane of the view only. Run revit_preview_align_in_view first.")]
    public Task<string> AlignInView(
        [Description("How to line them up: left | right | top | bottom | centerVertical | centerHorizontal | distributeHorizontal | distributeVertical")] string mode,
        [Description("Element IDs to line up, in the order 'first' and 'last' refer to")] long[]? elementIds = null,
        [Description("Align the current Revit selection instead of elementIds")] bool useSelection = false,
        [Description("Which element sets the line: extreme (default, the outermost one) | first | last | min | max | average")] string alignTo = "extreme",
        [Description("Align everything to this element; it stays put. Must be one of the elements being aligned.")] long referenceElementId = 0,
        [Description("What a distribute equalises: centers (default) or gaps between bounding boxes")] string spread = "centers",
        [Description("Fixed distribute spacing in mm; 0 (default) fills the span the elements already occupy")] double spacingMm = 0,
        [Description("What to measure: auto (default; bounding box, but the anchor point for tags and text with leaders) | boundingBox | origin")] string anchor = "auto",
        [Description("View or sheet the alignment happens in; defaults to the active view")] long viewId = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendAlignInView(
            "revit_align_in_view", mode, elementIds, useSelection, alignTo, referenceElementId,
            spread, spacingMm, anchor, viewId, document, cancellationToken);

    private async Task<string> SendAlignInView(
        string toolName,
        string mode,
        long[]? elementIds,
        bool useSelection,
        string alignTo,
        long referenceElementId,
        string spread,
        double spacingMm,
        string anchor,
        long viewId,
        string? document,
        CancellationToken cancellationToken)
    {
        if ((elementIds == null || elementIds.Length == 0) && !useSelection)
            return FormatBridgeError("Provide elementIds, or set useSelection=true to align the current selection.");

        var args = new Dictionary<string, object?>
        {
            ["mode"] = mode ?? "",
            ["elementIds"] = elementIds ?? [],
            ["useSelection"] = useSelection,
            ["alignTo"] = alignTo ?? "extreme",
            ["referenceElementId"] = referenceElementId,
            ["spread"] = spread ?? "centers",
            ["spacingMm"] = spacingMm,
            ["anchor"] = anchor ?? "auto",
            ["viewId"] = viewId
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(toolName, args, cancellationToken);
        return FormatResult(result);
    }

    // ── Moving Elements To Exact Coordinates ──────────────────────────────────

    [McpServerTool(Name = "revit_preview_move_elements", ReadOnly = true),
     Description("Previews moving existing elements, WITHOUT changes. Same arguments as revit_move_elements. Two ways to say where an element goes: an absolute target (targetXmm/Ymm/Zmm — the insertion point lands on that model coordinate; needs a LocationPoint; an omitted targetZmm keeps the elevation) or a displacement (deltaXmm/Ymm/Zmm along the model axes, or deltaRightMm/deltaUpMm along the owner view's right/up axes). Displacements are how Detail Items, detail lines, text notes and other view-specific elements are moved in plans, sections, elevations and drafting views, and they also work for elements without a LocationPoint (walls, pipes, lines). Returns per element the mode, current and target point, translation and distance in mm, owner view and its axes in model coordinates, pinned/group state and whether it can move. Optional expected coordinates are a concurrency check — an element that has drifted further than positionToleranceMm is reported stale. An absolute target on an element without a LocationPoint is reported as unsupported rather than guessed at from a bounding box.")]
    public Task<string> PreviewMoveElements(
        [Description("JSON array of moves. Each entry is one of: {elementId, targetXmm, targetYmm, targetZmm} (absolute; omit an axis to keep it), {elementId, deltaXmm, deltaYmm, deltaZmm} (displacement along the model axes), {elementId, deltaRightMm, deltaUpMm} (displacement along the owner view's right/up axes). Optional per entry: expectedXmm, expectedYmm, expectedZmm.")] string moves,
        [Description("How far the element may sit from expectedXmm/Ymm/Zmm before it counts as stale, in mm (default 1.0)")] double positionToleranceMm = 1.0,
        [Description("All or nothing: any failure undoes the whole batch (default true)")] bool atomic = true,
        [Description("Skip pinned elements instead of failing on them (default true)")] bool skipPinned = true,
        [Description("Only for deltaRightMm/deltaUpMm on model elements: the view whose right/up axes to follow. View-specific elements always use their owner view.")] long viewId = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendMoveElements(
            "revit_preview_move_elements", moves, positionToleranceMm, atomic, skipPinned, viewId, document, cancellationToken);

    [McpServerTool(Name = "revit_move_elements"),
     Description("Moves existing elements onto exact model coordinates or by a displacement. Requires approval. Nothing is deleted or recreated, so element ids, types, parameters, circuits and tags survive. Absolute: targetXmm/Ymm/Zmm put the insertion point on a model coordinate (needs a LocationPoint; an omitted targetZmm preserves the elevation). Displacement: deltaXmm/Ymm/Zmm along the model axes, or deltaRightMm/deltaUpMm along the owner view's right/up axes — use this for Detail Items, detail lines, text notes and other view-specific elements in plans, sections, elevations and drafting views, and for elements without a LocationPoint (walls, pipes, lines). View-specific elements only move within their view's plane; A group instance id moves the whole group (status GroupMoved); group members and pinned elements are reported, not moved, and a member names its group id. Optional expected coordinates guard against the model having changed. atomic=true (default) undoes the whole batch on any failure; atomic=false moves what it can. The response reports where each element ended up. Up to 2000 moves per call, one transaction, one Revit undo. Run revit_preview_move_elements first.")]
    public Task<string> MoveElements(
        [Description("JSON array of moves. Each entry is one of: {elementId, targetXmm, targetYmm, targetZmm} (absolute; omit an axis to keep it), {elementId, deltaXmm, deltaYmm, deltaZmm} (displacement along the model axes), {elementId, deltaRightMm, deltaUpMm} (displacement along the owner view's right/up axes). Optional per entry: expectedXmm, expectedYmm, expectedZmm.")] string moves,
        [Description("How far the element may sit from expectedXmm/Ymm/Zmm before it counts as stale, in mm (default 1.0)")] double positionToleranceMm = 1.0,
        [Description("All or nothing: any failure undoes the whole batch (default true)")] bool atomic = true,
        [Description("Skip pinned elements instead of failing on them (default true)")] bool skipPinned = true,
        [Description("Only for deltaRightMm/deltaUpMm on model elements: the view whose right/up axes to follow. View-specific elements always use their owner view.")] long viewId = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendMoveElements(
            "revit_move_elements", moves, positionToleranceMm, atomic, skipPinned, viewId, document, cancellationToken);

    private async Task<string> SendMoveElements(
        string toolName,
        string moves,
        double positionToleranceMm,
        bool atomic,
        bool skipPinned,
        long viewId,
        string? document,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(moves))
            return FormatBridgeError("Provide 'moves': a JSON array of {elementId, targetXmm, targetYmm, targetZmm} or {elementId, deltaXmm, deltaYmm, deltaZmm} / {elementId, deltaRightMm, deltaUpMm}.");
        if (!TryParseJsonArray(moves, "moves", out var parsedMoves, out var movesError))
            return FormatBridgeError(movesError!);

        var args = new Dictionary<string, object?>
        {
            ["moves"] = parsedMoves,
            ["positionToleranceMm"] = positionToleranceMm,
            ["atomic"] = atomic,
            ["skipPinned"] = skipPinned,
            ["viewId"] = viewId
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(toolName, args, cancellationToken);
        return FormatResult(result);
    }

    // ── Placing Face-Based Families ───────────────────────────────────────────

    private const string PlaceOnFacePlacements =
        "JSON array of placements in mm: [{x, y, z, mountOn, rotationDegrees}]. x/y/z is a point at or near the face. " +
        "mountOn: wall (search horizontally all round), ceiling (search up), floor (search down) or nearest; or give an " +
        "exact search direction with dx, dy, dz instead. rotationDegrees turns the family about the face normal.";

    [McpServerTool(Name = "revit_preview_place_on_face", ReadOnly = true),
     Description("Previews placing a face-based family on wall, ceiling or floor faces, WITHOUT changing the model. Same arguments as revit_place_on_face. For each point the face is found by ray casting in a 3D view, in the host model and in linked RVT/IFC models. Returns per point the face that would host the family (element, category, host model or link, wall/ceiling/floor, normal), where the family would land and how far that is from the point, its orientation, and other faces in reach. A trial run that is rolled back reports faces Revit refuses to host on. Use it to check the right wall or ceiling was found before placing.")]
    public Task<string> PreviewPlaceOnFace(
        [Description(PlaceOnFacePlacements)] string placements,
        [Description("Family name of the face-based family (partial match).")] string? familyName = null,
        [Description("Type name within the family (partial match).")] string? typeName = null,
        [Description("Exact family type element ID — skips name matching.")] long typeId = 0,
        [Description("Default surface for placements that name none: wall, ceiling, floor or nearest.")] string? mountOn = null,
        [Description("How far from each point to look for a face, in mm (default 1500).")] double maxDistanceMm = 1500,
        [Description("Consider faces of elements in this model (default true).")] bool includeHost = true,
        [Description("Consider faces in linked RVT/IFC models (default true).")] bool includeLinks = true,
        [Description("Only consider these link instances among the links.")] long[]? linkInstanceIds = null,
        [Description("Only consider faces of elements in these categories, e.g. [\"Walls\",\"Ceilings\"]. Linked IFC elements often have generic categories — leave empty for them.")] string[]? hostCategories = null,
        [Description("Sets the family's 'Offset from Host' in mm after placing.")] double? offsetFromHostMm = null,
        [Description("How far a face may lean from vertical/horizontal and still count as a wall, ceiling or floor, in degrees (default 10).")] double angleToleranceDegrees = 10,
        [Description("3D view used for the search. Only geometry visible in it can be found. Default: the active 3D view, else the least clipped 3D view (isometric without a section box first).")] long searchViewId = 0,
        [Description("true (default): any failure undoes the whole batch. false: place what can be placed.")] bool atomic = true,
        [Description("Let Revit try the placement in a transaction that is rolled back (default true).")] bool dryRun = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendPlaceOnFace("revit_preview_place_on_face", placements, familyName, typeName, typeId, mountOn, maxDistanceMm,
            includeHost, includeLinks, linkInstanceIds, hostCategories, offsetFromHostMm, angleToleranceDegrees,
            searchViewId, atomic, dryRun, document, cancellationToken);

    [McpServerTool(Name = "revit_place_on_face"),
     Description("Places instances of a face-based (or work-plane-based) family hosted on wall, ceiling or floor faces. Requires approval. Give the family type (typeId, or familyName and/or typeName) and points in mm; for each point the face is found by ray casting in a 3D view, in the host model and in linked RVT/IFC models, and the family is hosted on the nearest matching face within maxDistanceMm at the foot of the perpendicular from the point. mountOn=wall|ceiling|floor|nearest per placement or for the whole request, or an exact direction dx/dy/dz. On a wall the family stands upright; rotationDegrees turns it about the face normal. Returns each new element id with the face and host it is on and where it ended up. atomic=true (default) undoes the whole batch on any failure. One transaction, one Revit undo. Level-based and wall-hosted families use revit_place_family_instances. Run revit_preview_place_on_face first.")]
    public Task<string> PlaceOnFace(
        [Description(PlaceOnFacePlacements)] string placements,
        [Description("Family name of the face-based family (partial match).")] string? familyName = null,
        [Description("Type name within the family (partial match).")] string? typeName = null,
        [Description("Exact family type element ID — skips name matching.")] long typeId = 0,
        [Description("Default surface for placements that name none: wall, ceiling, floor or nearest.")] string? mountOn = null,
        [Description("How far from each point to look for a face, in mm (default 1500).")] double maxDistanceMm = 1500,
        [Description("Consider faces of elements in this model (default true).")] bool includeHost = true,
        [Description("Consider faces in linked RVT/IFC models (default true).")] bool includeLinks = true,
        [Description("Only consider these link instances among the links.")] long[]? linkInstanceIds = null,
        [Description("Only consider faces of elements in these categories, e.g. [\"Walls\",\"Ceilings\"]. Linked IFC elements often have generic categories — leave empty for them.")] string[]? hostCategories = null,
        [Description("Sets the family's 'Offset from Host' in mm after placing.")] double? offsetFromHostMm = null,
        [Description("How far a face may lean from vertical/horizontal and still count as a wall, ceiling or floor, in degrees (default 10).")] double angleToleranceDegrees = 10,
        [Description("3D view used for the search. Only geometry visible in it can be found. Default: the active 3D view, else the least clipped 3D view (isometric without a section box first).")] long searchViewId = 0,
        [Description("true (default): any failure undoes the whole batch. false: place what can be placed.")] bool atomic = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendPlaceOnFace("revit_place_on_face", placements, familyName, typeName, typeId, mountOn, maxDistanceMm,
            includeHost, includeLinks, linkInstanceIds, hostCategories, offsetFromHostMm, angleToleranceDegrees,
            searchViewId, atomic, null, document, cancellationToken);

    private async Task<string> SendPlaceOnFace(
        string toolName, string placements, string? familyName, string? typeName, long typeId, string? mountOn,
        double maxDistanceMm, bool includeHost, bool includeLinks, long[]? linkInstanceIds, string[]? hostCategories,
        double? offsetFromHostMm, double angleToleranceDegrees, long searchViewId, bool atomic, bool? dryRun,
        string? document,
        CancellationToken cancellationToken)
    {
        if (!TryParseJsonArray(placements, "placements", out var parsedPlacements, out var placementsError))
            return FormatBridgeError(placementsError!);

        var args = new Dictionary<string, object?>
        {
            ["placements"] = parsedPlacements,
            ["familyName"] = familyName ?? string.Empty,
            ["typeName"] = typeName ?? string.Empty,
            ["typeId"] = typeId,
            ["mountOn"] = mountOn ?? string.Empty,
            ["maxDistanceMm"] = maxDistanceMm,
            ["includeHost"] = includeHost,
            ["includeLinks"] = includeLinks,
            ["linkInstanceIds"] = linkInstanceIds ?? [],
            ["hostCategories"] = hostCategories ?? [],
            ["angleToleranceDegrees"] = angleToleranceDegrees,
            ["searchViewId"] = searchViewId,
            ["atomic"] = atomic
        };
        if (offsetFromHostMm.HasValue) args["offsetFromHostMm"] = offsetFromHostMm.Value;
        if (dryRun.HasValue) args["dryRun"] = dryRun.Value;

        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(toolName, args, cancellationToken);
        return FormatResult(result);
    }

    // ── Copying Elements ──────────────────────────────────────────────────────

    private const string CopyTranslationsDescription =
        "Several copies in one call: JSON array, one entry per copy, [{deltaXmm, deltaYmm, deltaZmm} | {deltaRightMm, deltaUpMm}, ...] (at most 500 entries and 5000 copies). Every element is copied once per entry, all in one transaction and one undo; the result lists the copy ids per translation. Do not combine with the single deltaXmm/.../deltaUpMm arguments.";

    private const string CopyElementsScope =
        "Works for every element Revit can copy — family instances, Detail Items, detail and model lines, text notes, tags, dimensions, walls, pipes and other curve-based elements, hosted and face-based instances — with no category whitelist and no LocationPoint requirement. A group instance id copies the whole group. Views, sheets and family types are not copied here: use revit_duplicate.";

    [McpServerTool(Name = "revit_preview_copy_elements", ReadOnly = true),
     Description("Previews copying elements by a translation, WITHOUT changing the model. Same arguments as revit_copy_elements. " + CopyElementsScope + " Returns per element whether it can be copied and why not, the Revit copy operation that would be used, and — from a trial run that is rolled back — how many elements Revit would create, including dependents. Incompatible view combinations and translations off the destination view's plane come back with the specific reason.")]
    public Task<string> PreviewCopyElements(
        [Description("Elements to copy. Leave empty with useSelection=true.")] long[]? elementIds = null,
        [Description("Copy the current Revit selection instead of elementIds.")] bool useSelection = false,
        [Description("Translation along model X, in mm.")] double? deltaXmm = null,
        [Description("Translation along model Y, in mm.")] double? deltaYmm = null,
        [Description("Translation along model Z, in mm.")] double? deltaZmm = null,
        [Description("Translation along the view's right direction, in mm. View-specific elements use their owner view (or targetViewId); model elements need sourceViewId. Do not mix with deltaX/Y/Zmm.")] double? deltaRightMm = null,
        [Description("Translation along the view's up direction, in mm.")] double? deltaUpMm = null,
        [Description(CopyTranslationsDescription)] string? translations = null,
        [Description("Destination view. Copies view-specific elements into another plan, section, elevation or drafting view; 0 = stay in the owner view / in the model.")] long targetViewId = 0,
        [Description("The view model elements are copied from when targetViewId is given, and the view whose axes deltaRightMm/deltaUpMm follow for model elements.")] long sourceViewId = 0,
        [Description("true (default): each set is copied together and any refusal undoes everything. false: element by element, keeping what succeeds.")] bool atomic = true,
        [Description("Let Revit try the copy in a transaction that is rolled back, for an accurate prediction (default true).")] bool dryRun = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendCopyElements("revit_preview_copy_elements", elementIds, useSelection, deltaXmm, deltaYmm, deltaZmm,
            deltaRightMm, deltaUpMm, translations, targetViewId, sourceViewId, atomic, dryRun, document, cancellationToken);

    [McpServerTool(Name = "revit_copy_elements"),
     Description("Copies elements by a translation in mm. Requires approval. " + CopyElementsScope + " Translation: deltaXmm/Ymm/Zmm along the model axes, or deltaRightMm/deltaUpMm along a view's right/up. View-specific elements are copied within their owner view, or into targetViewId (both views must be plans, sections, elevations or drafting views; the translation must lie in the destination view's plane). Model elements are copied in the model with rehosting, or into targetViewId's level when sourceViewId is given. Originals are untouched. Returns source-to-copy id pairs, every new element id including dependents, and a result per element. translations=[{deltaXmm, deltaYmm}, ...] makes one copy per entry in the same call (results per translation). atomic=true (default) copies each set together and undoes everything on any refusal; atomic=false copies element by element. One transaction, one Revit undo. Run revit_preview_copy_elements first.")]
    public Task<string> CopyElements(
        [Description("Elements to copy. Leave empty with useSelection=true.")] long[]? elementIds = null,
        [Description("Copy the current Revit selection instead of elementIds.")] bool useSelection = false,
        [Description("Translation along model X, in mm.")] double? deltaXmm = null,
        [Description("Translation along model Y, in mm.")] double? deltaYmm = null,
        [Description("Translation along model Z, in mm.")] double? deltaZmm = null,
        [Description("Translation along the view's right direction, in mm. View-specific elements use their owner view (or targetViewId); model elements need sourceViewId. Do not mix with deltaX/Y/Zmm.")] double? deltaRightMm = null,
        [Description("Translation along the view's up direction, in mm.")] double? deltaUpMm = null,
        [Description(CopyTranslationsDescription)] string? translations = null,
        [Description("Destination view. Copies view-specific elements into another plan, section, elevation or drafting view; 0 = stay in the owner view / in the model.")] long targetViewId = 0,
        [Description("The view model elements are copied from when targetViewId is given, and the view whose axes deltaRightMm/deltaUpMm follow for model elements.")] long sourceViewId = 0,
        [Description("true (default): each set is copied together and any refusal undoes everything. false: element by element, keeping what succeeds.")] bool atomic = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendCopyElements("revit_copy_elements", elementIds, useSelection, deltaXmm, deltaYmm, deltaZmm,
            deltaRightMm, deltaUpMm, translations, targetViewId, sourceViewId, atomic, null, document, cancellationToken);

    private async Task<string> SendCopyElements(
        string toolName, long[]? elementIds, bool useSelection, double? deltaXmm, double? deltaYmm, double? deltaZmm,
        double? deltaRightMm, double? deltaUpMm, string? translations, long targetViewId, long sourceViewId, bool atomic, bool? dryRun,
        string? document,
        CancellationToken cancellationToken)
    {
        if (!TryParseJsonArray(translations, "translations", out var parsedTranslations, out var translationsError))
            return FormatBridgeError(translationsError!);
        var args = new Dictionary<string, object?>
        {
            ["elementIds"] = elementIds ?? [],
            ["useSelection"] = useSelection,
            ["targetViewId"] = targetViewId,
            ["sourceViewId"] = sourceViewId,
            ["atomic"] = atomic
        };
        // Deltas are sent only when given: an absent axis and a zero are the same displacement, but
        // "which axes were named" decides between model and view axes.
        if (deltaXmm.HasValue) args["deltaXmm"] = deltaXmm.Value;
        if (deltaYmm.HasValue) args["deltaYmm"] = deltaYmm.Value;
        if (deltaZmm.HasValue) args["deltaZmm"] = deltaZmm.Value;
        if (deltaRightMm.HasValue) args["deltaRightMm"] = deltaRightMm.Value;
        if (deltaUpMm.HasValue) args["deltaUpMm"] = deltaUpMm.Value;
        if (!string.IsNullOrWhiteSpace(translations)) args["translations"] = parsedTranslations;
        if (dryRun.HasValue) args["dryRun"] = dryRun.Value;

        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(toolName, args, cancellationToken);
        return FormatResult(result);
    }

    // ── Family Types ──────────────────────────────────────────────────────────

    [McpServerTool(Name = "revit_list_family_types", ReadOnly = true),
     Description("Lists family types (loadable family symbols and system types) in the active document, with the typeIds used by revit_duplicate (entity=familyTypes) and revit_edit_family_types. Filter by category, familyName, typeName or typeIds. Options: includeSystemTypes, includeLoadableTypes, includeInstanceCounts, includeParameters (writable type parameters and their current values), limit (default 100).")]
    public async Task<string> ListFamilyTypes(
        [Description("Category name filter, e.g. 'Walls', 'Lighting Fixtures'")] string? category = null,
        [Description("Family name filter (partial match)")] string? familyName = null,
        [Description("Type name filter (partial match)")] string? typeName = null,
        [Description("Specific type element IDs to look up")] long[]? typeIds = null,
        [Description("Include system types such as wall/duct/pipe types (default true)")] bool includeSystemTypes = true,
        [Description("Include loadable family types (default true)")] bool includeLoadableTypes = true,
        [Description("Include the placed instance count per type (extra model scan, default false)")] bool includeInstanceCounts = false,
        [Description("Include writable type parameters and their current values (first 25 types, default false)")] bool includeParameters = false,
        [Description("Maximum types to return (default 100, max 1000)")] int limit = 100,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["category"] = category ?? "",
            ["familyName"] = familyName ?? "",
            ["typeName"] = typeName ?? "",
            ["typeIds"] = typeIds ?? [],
            ["includeSystemTypes"] = includeSystemTypes,
            ["includeLoadableTypes"] = includeLoadableTypes,
            ["includeInstanceCounts"] = includeInstanceCounts,
            ["includeParameters"] = includeParameters,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_list_family_types", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_preview_edit_family_types", ReadOnly = true),
     Description("Previews family type renames and type parameter edits WITHOUT changes. Same arguments as revit_edit_family_types. Returns the planned name change plus, per parameter, its current value, whether it is writable, and whether the new value parses.")]
    public Task<string> PreviewEditFamilyTypes(
        [Description("Per-type edits: [{typeId, newName, parameters}]")] object[]? edits = null,
        [Description("Type element IDs when using the shared newName/parameters form")] long[]? typeIds = null,
        [Description("Family name when typeIds is omitted")] string? familyName = null,
        [Description("Type name when typeIds is omitted")] string? typeName = null,
        [Description("New type name — only valid when a single type is targeted")] string? newName = null,
        [Description("Type parameter name-to-value object applied to every targeted type")] object? parameters = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendEditFamilyTypes(
            "revit_preview_edit_family_types", edits, typeIds, familyName, typeName, newName, parameters, document, cancellationToken);

    [McpServerTool(Name = "revit_edit_family_types"),
     Description("Renames family types and sets their type parameter values. Requires approval. Either edits ([{typeId, newName, parameters}], each type gets its own name and values) or typeIds/familyName/typeName with newName and/or parameters applied to all of them. Numeric values are written in project display units ('200' or '200 mm'). Renaming a type changes it for every placed instance. Run revit_preview_edit_family_types first.")]
    public Task<string> EditFamilyTypes(
        [Description("Per-type edits: [{typeId, newName, parameters}]")] object[]? edits = null,
        [Description("Type element IDs when using the shared newName/parameters form")] long[]? typeIds = null,
        [Description("Family name when typeIds is omitted")] string? familyName = null,
        [Description("Type name when typeIds is omitted")] string? typeName = null,
        [Description("New type name — only valid when a single type is targeted")] string? newName = null,
        [Description("Type parameter name-to-value object applied to every targeted type")] object? parameters = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default) =>
        SendEditFamilyTypes(
            "revit_edit_family_types", edits, typeIds, familyName, typeName, newName, parameters, document, cancellationToken);

    private async Task<string> SendEditFamilyTypes(
        string toolName,
        object[]? edits,
        long[]? typeIds,
        string? familyName,
        string? typeName,
        string? newName,
        object? parameters,
        string? document,
        CancellationToken cancellationToken)
    {
        var args = new Dictionary<string, object?>
        {
            ["edits"] = ToJToken(edits),
            ["typeIds"] = typeIds ?? [],
            ["familyName"] = familyName ?? "",
            ["typeName"] = typeName ?? "",
            ["newName"] = newName ?? "",
            ["parameters"] = ToJToken(parameters)
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(toolName, args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_list_tag_types", ReadOnly = true),
     Description("Lists loaded IndependentTag family types. Optionally filters by tagCategoryId and resolves Left/Right/Up/Down family-type variants using directionKeyword.")]
    public async Task<string> ListTagTypes(
        [Description("Optional tag category element ID.")] long tagCategoryId = 0,
        [Description("Optional family/type keyword used to find directional Left/Right/Up/Down variants.")] string? directionKeyword = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["tagCategoryId"] = tagCategoryId,
            ["directionKeyword"] = directionKeyword ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(
            "revit_list_tag_types",
            args,
            cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_find_managed_tags", ReadOnly = true),
     Description("Finds tags carrying the SmartTags-compatible management marker in a graphical view. Filters by tagIds or referenced host elementIds and returns type, reference, leader, orientation, head, creator, version, and timestamp data.")]
    public async Task<string> FindManagedTags(
        [Description("View element ID. Defaults to the active view.")] long viewId = 0,
        [Description("Optional managed tag element IDs.")] long[]? tagIds = null,
        [Description("Optional referenced host element IDs.")] long[]? elementIds = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["viewId"] = viewId,
            ["tagIds"] = tagIds ?? [],
            ["elementIds"] = elementIds ?? []
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(
            "revit_find_managed_tags",
            args,
            cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_preview_place_tags", ReadOnly = true),
     Description("Read-only preview of the SmartTags-compatible batch placement pipeline. Supports IDs, current selection, or all elements of one category, in the host or in a linked Revit/IFC model (linkInstanceId + linkedElementIds, linkedElements, or tagAllInView with linkInstanceId); nine anchors; direction-specific tag types; leaders; rotation; duplicate skipping; and collision avoidance.")]
    public async Task<string> PreviewPlaceTags(
        [Description("Element IDs to tag.")] long[]? elementIds = null,
        [Description("Use the current Revit selection as targets.")] bool useSelection = false,
        [Description("Tag every visible element in categoryId in the target view.")] bool tagAllInView = false,
        [Description("Target model-category element ID; required with tagAllInView.")] long categoryId = 0,
        [Description("View element ID. Defaults to the active view.")] long viewId = 0,
        [Description("Exact tag family type element ID.")] long tagTypeId = 0,
        [Description("Tag family name (partial match).")] string? tagFamilyName = null,
        [Description("Tag type name (partial match).")] string? tagTypeName = null,
        [Description("Right, Left, Up, or Down.")] string direction = "Right",
        [Description("Center, TopLeft, TopCenter, TopRight, LeftCenter, RightCenter, BottomLeft, BottomCenter, or BottomRight.")] string anchorPoint = "Center",
        [Description("Attached leader length in mm, multiplied by view scale.")] double attachedLengthMm = 0,
        [Description("Free leader length in mm, multiplied by view scale.")] double freeLengthMm = 0,
        [Description("Create a visible leader.")] bool addLeader = false,
        [Description("Attached or Free.")] string leaderEndCondition = "Attached",
        [Description("Horizontal or Vertical.")] string orientation = "Horizontal",
        [Description("Base tag rotation in degrees.")] double rotationDegrees = 0,
        [Description("Rotate placement and tag with each host's in-view orientation.")] bool detectElementRotation = false,
        [Description("Enable deterministic two-pass collision avoidance.")] bool enableCollisionDetection = true,
        [Description("Required collision gap in mm.")] double collisionGapMm = 1,
        [Description("Minimum host-to-tag offset in mm.")] double minimumOffsetMm = 300,
        [Description("Skip hosts already tagged in the view.")] bool skipAlreadyTagged = true,
        [Description("Optional Left tag type ID.")] long leftTagTypeId = 0,
        [Description("Optional Right tag type ID.")] long rightTagTypeId = 0,
        [Description("Optional Up tag type ID.")] long upTagTypeId = 0,
        [Description("Optional Down tag type ID.")] long downTagTypeId = 0,
        [Description("Optional keyword for automatic directional type discovery.")] string? directionKeyword = null,
        [Description(LinkInstanceIdTagDescription)] long linkInstanceId = 0,
        [Description("Element ids in the linked document (with linkInstanceId), e.g. from revit_query_linked_elements.")] long[]? linkedElementIds = null,
        [Description("Linked elements as graph ids \"link:<linkInstanceId>:<elementId>\".")] string[]? linkedElements = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildTagPlacementArgs(
            elementIds, useSelection, tagAllInView, categoryId, viewId,
            tagTypeId, tagFamilyName, tagTypeName, direction, anchorPoint,
            attachedLengthMm, freeLengthMm, addLeader, leaderEndCondition,
            orientation, rotationDegrees, detectElementRotation,
            enableCollisionDetection, collisionGapMm, minimumOffsetMm,
            skipAlreadyTagged, leftTagTypeId, rightTagTypeId, upTagTypeId,
            downTagTypeId, directionKeyword);
        args["linkInstanceId"] = linkInstanceId;
        args["linkedElementIds"] = linkedElementIds ?? [];
        args["linkedElements"] = linkedElements ?? [];
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(
            "revit_preview_place_tags",
            args,
            cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_place_tags"),
     Description("Places SmartTags-compatible IndependentTags using IDs, current selection, or all visible elements of one category. Also tags elements of a linked Revit/IFC model: linkInstanceId + linkedElementIds (ids in the linked document), linkedElements (graph ids \"link:<instance>:<id>\"), linked elements Tab-selected in Revit, or tagAllInView + categoryId + linkInstanceId; host and linked targets can be mixed, and tags through a link carry no managed-tag metadata. Supports nine anchors, direction-specific tag types, leader/orientation/rotation settings, host rotation detection, duplicate skipping, two-pass collision avoidance, and managed-tag metadata. One tag per element; for one tag on several elements add hosts afterwards with revit_set_tag_hosts. Requires approval and is reversible with one Revit Undo.")]
    public async Task<string> PlaceTags(
        [Description("Element IDs to tag.")] long[]? elementIds = null,
        [Description("Use the current Revit selection as targets.")] bool useSelection = false,
        [Description("Tag every visible element in categoryId in the target view.")] bool tagAllInView = false,
        [Description("Target model-category element ID; required with tagAllInView.")] long categoryId = 0,
        [Description("View element ID. Defaults to the active view.")] long viewId = 0,
        [Description("Exact tag family type element ID.")] long tagTypeId = 0,
        [Description("Tag family name (partial match).")] string? tagFamilyName = null,
        [Description("Tag type name (partial match).")] string? tagTypeName = null,
        [Description("Right, Left, Up, or Down.")] string direction = "Right",
        [Description("Center or one of the eight bounding-box edge/corner anchors.")] string anchorPoint = "Center",
        [Description("Attached leader length in mm, multiplied by view scale.")] double attachedLengthMm = 0,
        [Description("Free leader length in mm, multiplied by view scale.")] double freeLengthMm = 0,
        [Description("Create a visible leader.")] bool addLeader = false,
        [Description("Attached or Free.")] string leaderEndCondition = "Attached",
        [Description("Horizontal or Vertical.")] string orientation = "Horizontal",
        [Description("Base tag rotation in degrees.")] double rotationDegrees = 0,
        [Description("Rotate placement and tag with each host's in-view orientation.")] bool detectElementRotation = false,
        [Description("Enable deterministic two-pass collision avoidance.")] bool enableCollisionDetection = true,
        [Description("Required collision gap in mm.")] double collisionGapMm = 1,
        [Description("Minimum host-to-tag offset in mm.")] double minimumOffsetMm = 300,
        [Description("Skip hosts already tagged in the view.")] bool skipAlreadyTagged = true,
        [Description("Optional Left tag type ID.")] long leftTagTypeId = 0,
        [Description("Optional Right tag type ID.")] long rightTagTypeId = 0,
        [Description("Optional Up tag type ID.")] long upTagTypeId = 0,
        [Description("Optional Down tag type ID.")] long downTagTypeId = 0,
        [Description("Optional keyword for automatic directional type discovery.")] string? directionKeyword = null,
        [Description(LinkInstanceIdTagDescription)] long linkInstanceId = 0,
        [Description("Element ids in the linked document (with linkInstanceId), e.g. from revit_query_linked_elements.")] long[]? linkedElementIds = null,
        [Description("Linked elements as graph ids \"link:<linkInstanceId>:<elementId>\".")] string[]? linkedElements = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildTagPlacementArgs(
            elementIds, useSelection, tagAllInView, categoryId, viewId,
            tagTypeId, tagFamilyName, tagTypeName, direction, anchorPoint,
            attachedLengthMm, freeLengthMm, addLeader, leaderEndCondition,
            orientation, rotationDegrees, detectElementRotation,
            enableCollisionDetection, collisionGapMm, minimumOffsetMm,
            skipAlreadyTagged, leftTagTypeId, rightTagTypeId, upTagTypeId,
            downTagTypeId, directionKeyword);
        args["linkInstanceId"] = linkInstanceId;
        args["linkedElementIds"] = linkedElementIds ?? [];
        args["linkedElements"] = linkedElements ?? [];
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(
            "revit_place_tags",
            args,
            cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_analyze_selected_tag_template", ReadOnly = true),
     Description("Analyzes one selected example IndependentTag and its referenced FamilyInstance without changing Revit. Learns exact tag type, host-local right/front offsets, placement side/distance, anchor, rotation behavior, orientation, and leader geometry; previews matching targets with counts, skip reasons, warnings, and pagination. Use before revit_apply_selected_tag_template.")]
    public async Task<string> AnalyzeSelectedTagTemplate(
        [Description("Optional explicit source tag ID; normally leave 0 and select one example tag in Revit.")] long sourceTagId = 0,
        [Description("sameFamily (default), sameFamilyAndType, sameCategory, selection, or explicitElementIds.")] string scope = "sameFamily",
        [Description("Targets for scope=explicitElementIds.")] long[]? explicitElementIds = null,
        [Description("SmartTagCenter (default), LocationPoint, or ViewBoundingBoxCenter.")] string? anchorMode = null,
        [Description("Include the source host as a target in the example tag's own view. Default false (with a separate targetViewId the source host is an ordinary target).")] bool includeSourceHost = false,
        [Description("Skip targets that already have the same tag type in the target view (the example tag's view unless targetViewId). Default true.")] bool skipAlreadyTagged = true,
        [Description("Include every type in the source family for sameFamily. Default true.")] bool includeAllHostTypes = true,
        [Description("Optional learned local-right offset override in mm.")] double? localRightOffsetMm = null,
        [Description("Optional learned local-front offset override in mm.")] double? localFrontOffsetMm = null,
        [Description("Optional KeepViewAligned, FollowHost, or RelativeToHost override.")] string? rotationMode = null,
        [Description("Optional relative tag-to-host rotation override in degrees.")] double? relativeRotationDegrees = null,
        [Description("Optional Horizontal or Vertical orientation override.")] string? orientation = null,
        [Description("Optional leader on/off override.")] bool? hasLeader = null,
        [Description("1-based target-preview page.")] int page = 1,
        [Description("Target-preview page size, 1-500.")] int pageSize = 100,
        [Description("Optional view ID to preview targets in instead of the example tag's view (e.g. another floor plan). Must be a non-template plan, ceiling plan, section, elevation, detail or locked 3D view. 0 = the example tag's view.")] long targetViewId = 0,
        CancellationToken cancellationToken = default)
    {
        var args = BuildSelectedTagTemplateArgs(
            sourceTagId, scope, explicitElementIds, anchorMode,
            includeSourceHost, skipAlreadyTagged, false,
            includeAllHostTypes, false, 1, 0, localRightOffsetMm,
            localFrontOffsetMm, rotationMode, relativeRotationDegrees,
            orientation, hasLeader, null, page, pageSize);
        if (targetViewId != 0)
            args["targetViewId"] = targetViewId;
        var result = await pipeClient.SendAsync(
            "revit_analyze_selected_tag_template",
            args,
            cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_apply_selected_tag_template"),
     Description("Tags matching FamilyInstances like one selected example IndependentTag. Re-analyzes the live source, validates optional analyzedTemplateJson, and reconstructs head/leader positions from host-local right/front offsets so rotated, flipped, and mirrored targets preserve the visual rule. Uses the exact example tag type. Optional targetViewId applies the learned rule in another view (e.g. another floor) instead of the example tag's view. Existing matching tags are skipped by default; invisible targets report a specific reason when known (outside view range/crop, hidden category, ...). Requires approval; successful placements are one Revit Undo operation.")]
    public async Task<string> ApplySelectedTagTemplate(
        [Description("Optional explicit source tag ID; normally leave 0 and keep the analyzed example tag selected.")] long sourceTagId = 0,
        [Description("sameFamily (default), sameFamilyAndType, sameCategory, selection, or explicitElementIds.")] string scope = "sameFamily",
        [Description("Targets for scope=explicitElementIds.")] long[]? explicitElementIds = null,
        [Description("SmartTagCenter, LocationPoint, or ViewBoundingBoxCenter. Omit to use the analyzed/default anchor.")] string? anchorMode = null,
        [Description("Include the source host as a target in the example tag's own view. Default false (with a separate targetViewId the source host is an ordinary target).")] bool includeSourceHost = false,
        [Description("Skip targets that already have the same tag type in the target view (the example tag's view unless targetViewId). Default true.")] bool skipAlreadyTagged = true,
        [Description("Replacement/deletion is intentionally unsupported; must remain false.")] bool replaceExistingTags = false,
        [Description("Include every type in the source family for sameFamily. Default true.")] bool includeAllHostTypes = true,
        [Description("Enable collision avoidance after reproducing the learned rule. Default false.")] bool enableCollisionDetection = false,
        [Description("Required collision gap in mm.")] double collisionGapMm = 1,
        [Description("Optional minimum host-to-tag offset during collision adjustment, in mm.")] double minimumOffsetMm = 0,
        [Description("Optional learned local-right offset override in mm.")] double? localRightOffsetMm = null,
        [Description("Optional learned local-front offset override in mm.")] double? localFrontOffsetMm = null,
        [Description("Optional KeepViewAligned, FollowHost, or RelativeToHost override.")] string? rotationMode = null,
        [Description("Optional relative tag-to-host rotation override in degrees.")] double? relativeRotationDegrees = null,
        [Description("Optional Horizontal or Vertical orientation override.")] string? orientation = null,
        [Description("Optional leader on/off override.")] bool? hasLeader = null,
        [Description("Optional JSON object copied from the analysis response (source + inferredRule). Identity fields are revalidated before writing.")] string? analyzedTemplateJson = null,
        [Description("Optional view ID to place the tags in instead of the example tag's view (e.g. another floor plan); the learned tag type, offsets, orientation, rotation and leader are reapplied there and targets/visibility are resolved in that view. Must be a non-template plan, ceiling plan, section, elevation, detail or locked 3D view. 0 = the example tag's view.")] long targetViewId = 0,
        CancellationToken cancellationToken = default)
    {
        if (replaceExistingTags)
            return FormatBridgeError(
                "replaceExistingTags=true is not supported. This workflow never deletes existing tags.");
        if (!TryParseJsonObject(
                analyzedTemplateJson,
                "analyzedTemplateJson",
                out var analyzedTemplate,
                out var templateError))
            return FormatBridgeError(templateError!);

        var args = BuildSelectedTagTemplateArgs(
            sourceTagId, scope, explicitElementIds, anchorMode,
            includeSourceHost, skipAlreadyTagged, replaceExistingTags,
            includeAllHostTypes, enableCollisionDetection, collisionGapMm,
            minimumOffsetMm, localRightOffsetMm, localFrontOffsetMm,
            rotationMode, relativeRotationDegrees, orientation, hasLeader,
            analyzedTemplate, 1, 100);
        if (targetViewId != 0)
            args["targetViewId"] = targetViewId;
        var result = await pipeClient.SendAsync(
            "revit_apply_selected_tag_template",
            args,
            cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_preview_retag", ReadOnly = true),
     Description("Previews SmartTags-compatible retag/normalize adjustments for managed tags without changing Revit. Filter by viewId, tagIds, or referenced elementIds; with no filters, previews every managed tag in the view.")]
    public async Task<string> PreviewRetag(
        [Description("View ID. Defaults to active view.")] long viewId = 0,
        [Description("Managed tag IDs.")] long[]? tagIds = null,
        [Description("Referenced host IDs.")] long[]? elementIds = null,
        [Description("Right, Left, Up, or Down. Given: each head goes that way (nearest free spot when collision avoidance is on). Omitted: a collision-free tag keeps its head; others go Right.")] string? direction = null,
        [Description("Smart Tags anchor position.")] string anchorPoint = "Center",
        [Description("Attached length in mm.")] double attachedLengthMm = 0,
        [Description("Free length in mm.")] double freeLengthMm = 0,
        [Description("Leader on/off. Omit to keep each tag's leader.")] bool? addLeader = null,
        [Description("Attached or Free (tags with a leader). Omit to keep each tag's.")] string? leaderEndCondition = null,
        [Description("Horizontal or Vertical. Omit to keep each tag's orientation.")] string? orientation = null,
        [Description("Rotation in degrees.")] double rotationDegrees = 0,
        [Description("Follow host rotation.")] bool detectElementRotation = false,
        [Description("Enable collision avoidance.")] bool enableCollisionDetection = true,
        [Description("Collision gap in mm.")] double collisionGapMm = 1,
        [Description("Minimum offset in mm.")] double minimumOffsetMm = 300,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = TagToolArgs.BuildRetagArgs(
            viewId, tagIds, elementIds, direction, anchorPoint,
            attachedLengthMm, freeLengthMm, addLeader, leaderEndCondition,
            orientation, rotationDegrees, detectElementRotation,
            enableCollisionDetection, collisionGapMm, minimumOffsetMm);
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(
            "revit_preview_retag",
            args,
            cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_retag"),
     Description("Applies SmartTags-compatible retag/normalize adjustments to managed tags. Filter by viewId, tagIds, or referenced elementIds; with no filters, adjusts every managed tag in the view. Requires approval and supports Revit Undo. Use revit_preview_retag first.")]
    public async Task<string> Retag(
        [Description("View ID. Defaults to active view.")] long viewId = 0,
        [Description("Managed tag IDs.")] long[]? tagIds = null,
        [Description("Referenced host IDs.")] long[]? elementIds = null,
        [Description("Right, Left, Up, or Down. Given: each head goes that way (nearest free spot when collision avoidance is on). Omitted: a collision-free tag keeps its head; others go Right.")] string? direction = null,
        [Description("Smart Tags anchor position.")] string anchorPoint = "Center",
        [Description("Attached length in mm.")] double attachedLengthMm = 0,
        [Description("Free length in mm.")] double freeLengthMm = 0,
        [Description("Leader on/off. Omit to keep each tag's leader.")] bool? addLeader = null,
        [Description("Attached or Free (tags with a leader). Omit to keep each tag's.")] string? leaderEndCondition = null,
        [Description("Horizontal or Vertical. Omit to keep each tag's orientation.")] string? orientation = null,
        [Description("Rotation in degrees.")] double rotationDegrees = 0,
        [Description("Follow host rotation.")] bool detectElementRotation = false,
        [Description("Enable collision avoidance.")] bool enableCollisionDetection = true,
        [Description("Collision gap in mm.")] double collisionGapMm = 1,
        [Description("Minimum offset in mm.")] double minimumOffsetMm = 300,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = TagToolArgs.BuildRetagArgs(
            viewId, tagIds, elementIds, direction, anchorPoint,
            attachedLengthMm, freeLengthMm, addLeader, leaderEndCondition,
            orientation, rotationDegrees, detectElementRotation,
            enableCollisionDetection, collisionGapMm, minimumOffsetMm);
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(
            "revit_retag",
            args,
            cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_annotate_detail_lines"),
     Description("Places one loaded Detail Items family type at detail-line midpoints. Targets come from detailLineIds, current selection, or all detail lines in a view. Supports offset direction and optional alignment to each line. Requires approval and is reversible.")]
    public async Task<string> AnnotateDetailLines(
        [Description("Loaded Detail Items FamilySymbol ID.")] long detailItemTypeId,
        [Description("DetailCurve element IDs.")] long[]? detailLineIds = null,
        [Description("Use selected DetailCurve elements.")] bool useSelection = false,
        [Description("Annotate every DetailCurve in the target view.")] bool annotateAllInView = false,
        [Description("View ID. Defaults to active view.")] long viewId = 0,
        [Description("Offset from line midpoint in mm.")] double offsetMm = 0,
        [Description("Right, Left, Up, or Down.")] string direction = "Right",
        [Description("Rotate each detail item to the line direction.")] bool alignToLineDirection = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["detailItemTypeId"] = detailItemTypeId,
            ["detailLineIds"] = detailLineIds ?? [],
            ["useSelection"] = useSelection,
            ["annotateAllInView"] = annotateAllInView,
            ["viewId"] = viewId,
            ["offsetMm"] = offsetMm,
            ["direction"] = direction,
            ["alignToLineDirection"] = alignToLineDirection
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(
            "revit_annotate_detail_lines",
            args,
            cancellationToken);
        return FormatResult(result);
    }

    private const string LinkInstanceIdTagDescription =
        "Tag elements of a linked Revit/IFC model: the link instance id in the host (revit_list_open_documents). Use with linkedElementIds, or with tagAllInView + categoryId to tag the link's elements the view shows.";

    private static Dictionary<string, object?> BuildTagPlacementArgs(
        long[]? elementIds,
        bool useSelection,
        bool tagAllInView,
        long categoryId,
        long viewId,
        long tagTypeId,
        string? tagFamilyName,
        string? tagTypeName,
        string direction,
        string anchorPoint,
        double attachedLengthMm,
        double freeLengthMm,
        bool addLeader,
        string leaderEndCondition,
        string orientation,
        double rotationDegrees,
        bool detectElementRotation,
        bool enableCollisionDetection,
        double collisionGapMm,
        double minimumOffsetMm,
        bool skipAlreadyTagged,
        long leftTagTypeId,
        long rightTagTypeId,
        long upTagTypeId,
        long downTagTypeId,
        string? directionKeyword)
    {
        return new Dictionary<string, object?>
        {
            ["elementIds"] = elementIds ?? [],
            ["useSelection"] = useSelection,
            ["tagAllInView"] = tagAllInView,
            ["categoryId"] = categoryId,
            ["viewId"] = viewId,
            ["tagTypeId"] = tagTypeId,
            ["tagFamilyName"] = tagFamilyName ?? string.Empty,
            ["tagTypeName"] = tagTypeName ?? string.Empty,
            ["direction"] = direction,
            ["anchorPoint"] = anchorPoint,
            ["attachedLengthMm"] = attachedLengthMm,
            ["freeLengthMm"] = freeLengthMm,
            ["addLeader"] = addLeader,
            ["leaderEndCondition"] = leaderEndCondition,
            ["orientation"] = orientation,
            ["rotationDegrees"] = rotationDegrees,
            ["detectElementRotation"] = detectElementRotation,
            ["enableCollisionDetection"] = enableCollisionDetection,
            ["collisionGapMm"] = collisionGapMm,
            ["minimumOffsetMm"] = minimumOffsetMm,
            ["skipAlreadyTagged"] = skipAlreadyTagged,
            ["leftTagTypeId"] = leftTagTypeId,
            ["rightTagTypeId"] = rightTagTypeId,
            ["upTagTypeId"] = upTagTypeId,
            ["downTagTypeId"] = downTagTypeId,
            ["directionKeyword"] = directionKeyword ?? string.Empty
        };
    }

    private static Dictionary<string, object?> BuildSelectedTagTemplateArgs(
        long sourceTagId,
        string scope,
        long[]? explicitElementIds,
        string? anchorMode,
        bool includeSourceHost,
        bool skipAlreadyTagged,
        bool replaceExistingTags,
        bool includeAllHostTypes,
        bool enableCollisionDetection,
        double collisionGapMm,
        double minimumOffsetMm,
        double? localRightOffsetMm,
        double? localFrontOffsetMm,
        string? rotationMode,
        double? relativeRotationDegrees,
        string? orientation,
        bool? hasLeader,
        object? analyzedTemplate,
        int page,
        int pageSize)
    {
        var args = new Dictionary<string, object?>
        {
            ["sourceTagId"] = sourceTagId,
            ["scope"] = scope,
            ["explicitElementIds"] = explicitElementIds ?? [],
            ["includeSourceHost"] = includeSourceHost,
            ["skipAlreadyTagged"] = skipAlreadyTagged,
            ["replaceExistingTags"] = replaceExistingTags,
            ["includeAllHostTypes"] = includeAllHostTypes,
            ["enableCollisionDetection"] = enableCollisionDetection,
            ["collisionGapMm"] = collisionGapMm,
            ["minimumOffsetMm"] = minimumOffsetMm,
            ["page"] = page,
            ["pageSize"] = pageSize,
            // Approval binds the write to the exact selection analyzed.
            ["useSelection"] = true
        };
        if (!string.IsNullOrWhiteSpace(anchorMode))
            args["anchorMode"] = anchorMode;
        if (localRightOffsetMm.HasValue)
            args["localRightOffsetMm"] = localRightOffsetMm.Value;
        if (localFrontOffsetMm.HasValue)
            args["localFrontOffsetMm"] = localFrontOffsetMm.Value;
        if (!string.IsNullOrWhiteSpace(rotationMode))
            args["rotationMode"] = rotationMode;
        if (relativeRotationDegrees.HasValue)
            args["relativeRotationDegrees"] =
                relativeRotationDegrees.Value;
        if (!string.IsNullOrWhiteSpace(orientation))
            args["orientation"] = orientation;
        if (hasLeader.HasValue)
            args["hasLeader"] = hasLeader.Value;
        if (analyzedTemplate != null)
            args["analyzedTemplate"] = analyzedTemplate;
        return args;
    }

    [McpServerTool(Name = "revit_create_text_notes"),
     Description("Creates text notes in a view at given positions (millimetres, model coordinates). Uses the view's default text note type unless typeId or typeName is given. Requires approval; reversible via Revit Undo.")]
    public async Task<string> CreateTextNotes(
        [Description("JSON array of notes: [{text, x, y, z, widthMm, rotationDegrees}] — x/y/z in model mm. widthMm is the box width on PAPER (printed mm, not model mm: at 1:100 a 2000 mm value is a 2 m box on the sheet); omit it and the box fits the text. rotationDegrees optional.")] string notes,
        [Description("View element ID. Defaults to the active view.")] long viewId = 0,
        [Description("Text note type element ID.")] long typeId = 0,
        [Description("Text note type name (partial match), e.g. '2.5mm Arial'.")] string? typeName = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(notes, "notes", out var parsedNotes, out var notesError))
            return FormatBridgeError(notesError!);

        var args = new Dictionary<string, object?>
        {
            ["notes"] = parsedNotes,
            ["viewId"] = viewId,
            ["typeId"] = typeId,
            ["typeName"] = typeName ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_create_text_notes", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_preview_set_text_notes", ReadOnly = true),
     Description("Previews editing the content of existing text notes in place, without changing Revit. Same arguments as revit_set_text_notes. Returns old text → new text per note with its view id/name, plus changed/unchanged/skipped counts.")]
    public async Task<string> PreviewSetTextNotes(
        [Description("set | findReplace | append | prepend | map. Omit to change only the width (widthMm/autoWidth/fitWidth) or the rotation (rotationDeg).")] string? mode = null,
        [Description("Text note element IDs to edit. Takes precedence over useSelection and viewId.")] long[]? elementIds = null,
        [Description("Edit the text notes in the current Revit selection.")] bool useSelection = false,
        [Description("Scope when no elementIds/useSelection: -1 or omit = active view, 0 = all views, >0 = that view.")] long viewId = -1,
        [Description("Only edit notes whose current text contains this (case-insensitive).")] string? textFilter = null,
        [Description("mode=set: the new text. Use \\n for line breaks.")] string? text = null,
        [Description("mode=findReplace: text to find.")] string? find = null,
        [Description("mode=findReplace: replacement (may be empty).")] string? replace = null,
        [Description("mode=findReplace and map: case-sensitive match. Default false.")] bool matchCase = false,
        [Description("mode=findReplace: only whole-word matches. Default false.")] bool wholeWord = false,
        [Description("mode=append: text added at the end, e.g. ' // Data network connections'.")] string? suffix = null,
        [Description("mode=prepend: text added at the start.")] string? prefix = null,
        [Description("mode=map: JSON object {\"old text\": \"new text\"}. Matched against the whole note text, trimmed; notes not in the map stay unchanged.")] string? map = null,
        [Description("Set the note width on paper in mm (applied to notes whose text changes, or to all targets when mode is omitted).")] double widthMm = 0,
        [Description("Widen notes so the longest line fits (estimate from text size and width factor; never narrows).")] bool autoWidth = false,
        [Description(FitWidthDescription)] bool fitWidth = false,
        [Description(RotationDegDescription)] double? rotationDeg = null,
        [Description("Edited range's character formatting: keep (default) | plain | matchFirstRun.")] string? formatting = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuildSetTextNotesArgs(mode, elementIds, useSelection, viewId, textFilter, text, find, replace, matchCase, wholeWord,
                suffix, prefix, map, widthMm, autoWidth, out var args, out var error))
            return FormatBridgeError(error!);
        args["fitWidth"] = fitWidth;
        args["rotationDeg"] = rotationDeg;
        args["formatting"] = formatting ?? string.Empty;
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_preview_set_text_notes", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_set_text_notes"),
     Description("Edits the content of existing text notes in place; element ids are kept. Targets: elementIds, useSelection, or viewId (-1 active, 0 all views) narrowed by textFilter. Modes: set (text), findReplace (find/replace, matchCase, wholeWord), append (suffix), prepend (prefix), map (JSON old text → new text, whole trimmed text). Optional widthMm, autoWidth or fitWidth (fit the box to the text, narrowing or widening), and rotationDeg (absolute angle in the view). Edits are spliced into the note's formatted text, so bold/italic/underline runs outside the edited range are kept. formatting: keep (default, inserted text takes the neighbouring formatting), plain (no bold, italic or underline on the edited range), matchFirstRun (the note's first character's formatting). If Revit refuses that, the plain text is replaced and formattingPreserved=false. Notes borrowed by another user or out of date with central are skipped. One transaction; requires approval; reversible via Revit Undo. Run revit_preview_set_text_notes first.")]
    public async Task<string> SetTextNotes(
        [Description("set | findReplace | append | prepend | map. Omit to change only the width (widthMm/autoWidth/fitWidth) or the rotation (rotationDeg).")] string? mode = null,
        [Description("Text note element IDs to edit. Takes precedence over useSelection and viewId.")] long[]? elementIds = null,
        [Description("Edit the text notes in the current Revit selection.")] bool useSelection = false,
        [Description("Scope when no elementIds/useSelection: -1 or omit = active view, 0 = all views, >0 = that view.")] long viewId = -1,
        [Description("Only edit notes whose current text contains this (case-insensitive).")] string? textFilter = null,
        [Description("mode=set: the new text. Use \\n for line breaks.")] string? text = null,
        [Description("mode=findReplace: text to find.")] string? find = null,
        [Description("mode=findReplace: replacement (may be empty).")] string? replace = null,
        [Description("mode=findReplace and map: case-sensitive match. Default false.")] bool matchCase = false,
        [Description("mode=findReplace: only whole-word matches. Default false.")] bool wholeWord = false,
        [Description("mode=append: text added at the end, e.g. ' // Data network connections'.")] string? suffix = null,
        [Description("mode=prepend: text added at the start.")] string? prefix = null,
        [Description("mode=map: JSON object {\"old text\": \"new text\"}. Matched against the whole note text, trimmed; notes not in the map stay unchanged.")] string? map = null,
        [Description("Set the note width on paper in mm (applied to notes whose text changes, or to all targets when mode is omitted).")] double widthMm = 0,
        [Description("Widen notes so the longest line fits (estimate from text size and width factor; never narrows).")] bool autoWidth = false,
        [Description(FitWidthDescription)] bool fitWidth = false,
        [Description(RotationDegDescription)] double? rotationDeg = null,
        [Description("Edited range's character formatting: keep (default) | plain | matchFirstRun.")] string? formatting = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuildSetTextNotesArgs(mode, elementIds, useSelection, viewId, textFilter, text, find, replace, matchCase, wholeWord,
                suffix, prefix, map, widthMm, autoWidth, out var args, out var error))
            return FormatBridgeError(error!);
        args["fitWidth"] = fitWidth;
        args["rotationDeg"] = rotationDeg;
        args["formatting"] = formatting ?? string.Empty;
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_set_text_notes", args, cancellationToken);
        return FormatResult(result);
    }

    private const string FitWidthDescription =
        "Fit the box to the text: Revit finds the narrowest width that keeps each paragraph on as few lines as an unlimited width (shrinks an over-wide box, widens a wrapped one). Not with widthMm or autoWidth.";

    private const string RotationDegDescription =
        "Absolute angle of the notes in their view, degrees counter-clockwise from the view's right (0 = horizontal, 90 = reads bottom to top). Turns each note about its insertion point.";

    private static bool TryBuildSetTextNotesArgs(
        string? mode, long[]? elementIds, bool useSelection, long viewId, string? textFilter, string? text,
        string? find, string? replace, bool matchCase, bool wholeWord, string? suffix, string? prefix,
        string? map, double widthMm, bool autoWidth, out Dictionary<string, object?> args, out string? error)
    {
        args = new Dictionary<string, object?>();
        if (!TryParseJsonObject(map, "map", out var parsedMap, out error))
            return false;

        args["mode"] = mode ?? string.Empty;
        args["elementIds"] = elementIds ?? [];
        args["useSelection"] = useSelection;
        args["viewId"] = viewId;
        args["textFilter"] = textFilter ?? string.Empty;
        args["text"] = text ?? string.Empty;
        args["find"] = find ?? string.Empty;
        args["replace"] = replace ?? string.Empty;
        args["matchCase"] = matchCase;
        args["wholeWord"] = wholeWord;
        args["suffix"] = suffix ?? string.Empty;
        args["prefix"] = prefix ?? string.Empty;
        args["map"] = parsedMap;
        args["widthMm"] = widthMm;
        args["autoWidth"] = autoWidth;
        return true;
    }

    [McpServerTool(Name = "revit_create_lines"),
     Description("Creates straight lines from segments given in millimetres. kind='detail' draws view-specific detail lines in a view (viewId, default active); kind='model' draws model lines in 3D space — each segment automatically gets a sketch plane that contains it. Optional lineStyle name applied to all created lines. Requires approval; reversible via Revit Undo.")]
    public async Task<string> CreateLines(
        [Description("JSON array of segments in mm: [{x1, y1, z1, x2, y2, z2}]")] string lines,
        [Description("'detail' (view-specific) or 'model' (3D). Default 'detail'.")] string kind = "detail",
        [Description("View element ID for detail lines. Defaults to the active view.")] long viewId = 0,
        [Description("Line style name to apply (e.g. 'Hidden Lines'). Default style when omitted or not found.")] string? lineStyle = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(lines, "lines", out var parsedLines, out var linesError))
            return FormatBridgeError(linesError!);

        var args = new Dictionary<string, object?>
        {
            ["lines"] = parsedLines,
            ["kind"] = kind,
            ["viewId"] = viewId,
            ["lineStyle"] = lineStyle ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_create_lines", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_set_line_geometry"),
     Description("Changes existing detail and model lines, arcs, circles and ellipses in place: element ids, tags and dimensions stay, so resizing or moving needs no delete and redraw. Per entry: x1, y1, x2, y2 set a straight line's endpoints (a missing z keeps the point on its sketch plane); deltaXmm/deltaYmm/deltaZmm move any curve, arcs and ellipses included, without dragging joined neighbours (use it where revit_move_elements stops at joined lines); center, radius, startAngleDeg, endAngleDeg reshape an arc or circle and center, radiusX, radiusY, rotationDeg, startAngleDeg, endAngleDeg an ellipse, keeping whatever is left out; an entry with only elementId changes just the line style. Each result has the curve's geometry before and after (centre, radii, angles), so a first call that only sets lineStyle also reads them. Points off the plane, pinned curves and missing ids are skipped per entry with the reason. Requires approval (Direct Edit allowed). One transaction, one undo.")]
    public async Task<string> SetLineGeometry(
        [Description("JSON array in mm, one entry per curve: {elementId, x1, y1, x2, y2, z1?, z2?} (straight line) | {elementId, deltaXmm, deltaYmm, deltaZmm?} (move any curve) | {elementId, center?:{x,y,z?}, radius?, startAngleDeg?, endAngleDeg?} (arc/circle) | {elementId, center?, radiusX?, radiusY?, rotationDeg?, startAngleDeg?, endAngleDeg?} (ellipse; start/end are parameter angles from its own x axis) | {elementId} (style only). Angles are degrees counter-clockwise from the sketch plane's x axis. Optional lineStyle per entry.")] string lines,
        [Description("Line style name to apply to all of them (an entry's own lineStyle wins). Omit to keep each curve's style.")] string? lineStyle = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(lines, "lines", out var parsedLines, out var linesError))
            return FormatBridgeError(linesError!);

        var args = new Dictionary<string, object?>
        {
            ["lines"] = parsedLines,
            ["lineStyle"] = lineStyle ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_set_line_geometry", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_create_rectangle"),
     Description("Draws one rectangle as 4 detail lines in a view, from minX, minY, maxX, maxY or from center, width, height and rotationDeg, in mm. In a plan, drafting view or sheet these are model (sheet) x and y; in a section or elevation they run along the view's right and up directions. Optional lineStyle, centred text (textTypeId) and asGroup=true for a detail group, so later moves and deletes are one element. Returns lineIds, textId and groupId. Requires approval (Direct Edit allowed). One transaction, one undo.")]
    public async Task<string> CreateRectangle(
        [Description("View element ID. Defaults to the active view.")] long viewId = 0,
        [Description("Lowest x in mm (with minY, maxX, maxY).")] double? minX = null,
        [Description("Lowest y in mm.")] double? minY = null,
        [Description("Highest x in mm.")] double? maxX = null,
        [Description("Highest y in mm.")] double? maxY = null,
        [Description("Centre in mm: {x, y} (with width, height).")] object? center = null,
        [Description("Width in mm, along x before rotation.")] double? width = null,
        [Description("Height in mm, along y before rotation.")] double? height = null,
        [Description("Rotation around the centre in degrees, counter-clockwise. Default 0.")] double rotationDeg = 0,
        [Description("Line style name. Default style when omitted or not found.")] string? lineStyle = null,
        [Description("Text centred in the rectangle.")] string? text = null,
        [Description("Text note type id. Default: the document's default text type.")] long textTypeId = 0,
        [Description("Make a detail group of the lines and the text.")] bool asGroup = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["viewId"] = viewId,
            ["rotationDeg"] = rotationDeg,
            ["lineStyle"] = lineStyle ?? string.Empty,
            ["text"] = text ?? string.Empty,
            ["textTypeId"] = textTypeId,
            ["asGroup"] = asGroup
        };
        if (minX != null) args["minX"] = minX;
        if (minY != null) args["minY"] = minY;
        if (maxX != null) args["maxX"] = maxX;
        if (maxY != null) args["maxY"] = maxY;
        if (center != null) args["center"] = ToJToken(center);
        if (width != null) args["width"] = width;
        if (height != null) args["height"] = height;
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_create_rectangle", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_check_annotation_overlaps", ReadOnly = true),
     Description("For a view or sheet, reports text notes whose bounding box overlaps another text note, a tag or a detail line, or crosses a viewport's edge on a sheet, with both ids and the overlap in mm (overlapXmm, overlapYmm; on a line its length inside the note), also in paper mm for a scaled view. The box is the text's, not its leaders'. A sheet also checks each view placed on it, on its own. Finds what otherwise takes exporting an image and looking at it. Title block labels are not checked: the Revit API does not expose their areas. Read-only.")]
    public async Task<string> CheckAnnotationOverlaps(
        [Description("View or sheet element ID. Defaults to the active view.")] long viewId = 0,
        [Description("Sheet number, instead of viewId.")] string? sheetNumber = null,
        [Description("Ignore overlaps smaller than this, in paper mm. Default 0.5.")] double minOverlapMm = 0.5,
        [Description("Maximum overlaps to return, largest first. Default 200.")] int limit = 200,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["viewId"] = viewId,
            ["sheetNumber"] = sheetNumber ?? string.Empty,
            ["minOverlapMm"] = minOverlapMm,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_check_annotation_overlaps", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_list_dimension_types", ReadOnly = true),
     Description("Lists all dimension types in the model with their style (Linear, Angular, Radial, Diameter, ArcLength, SpotElevation, SpotCoordinate, SpotSlope). Use typeId as dimensionTypeId in revit_place_dimensions. Optional styleFilter narrows by style name. details=true adds the fields revit_set_dimension_types edits (text size mm, font, colour, line weight, tick mark, witness lines, units format, …); includeUsage=true counts the dimensions of each type.")]
    public async Task<string> ListDimensionTypes(
        [Description("Optional style filter, e.g. 'Linear' or 'Spot'")] string? styleFilter = null,
        [Description("Add each type's text, line, tick mark, witness line and units format values. Default false.")] bool details = false,
        [Description("Count the dimensions of each type. Default false.")] bool includeUsage = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["styleFilter"] = styleFilter ?? string.Empty,
            ["details"] = details,
            ["includeUsage"] = includeUsage
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_list_dimension_types", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_place_dimensions"),
     Description("Places dimensions in a view. Requires approval; reversible via Revit Undo. " +
                 "kind: aligned | horizontal | vertical (2+ elementIds → one dimension across all) | angular (exactly 2 linear elements) | " +
                 "radial | diameter | arcLength (arc elements, one dimension each; Revit 2025+) | spotElevation | spotCoordinate (one spot per element, with leader). " +
                 "References are auto-extracted from walls, grids, levels, reference planes, model/detail lines, and family instances with reference planes. " +
                 "offsetMm sets the distance of the dimension line / leader bend from the elements; leaderLengthMm sets the spot-dimension leader segment length.")]
    public async Task<string> PlaceDimensions(
        [Description("Dimension kind: aligned | horizontal | vertical | angular | radial | diameter | arcLength | spotElevation | spotCoordinate")] string kind,
        [Description("Element IDs to dimension")] long[] elementIds,
        [Description("View element ID. Defaults to the active view.")] long viewId = 0,
        [Description("Dimension type ID (from revit_list_dimension_types). Default type when omitted.")] long dimensionTypeId = 0,
        [Description("Distance of the dimension line / leader bend from the elements in mm (default 1000; sign flips the side)")] double offsetMm = 1000,
        [Description("Spot dimensions: horizontal leader segment length in mm (default 600)")] double leaderLengthMm = 600,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["kind"] = kind,
            ["elementIds"] = elementIds ?? [],
            ["viewId"] = viewId,
            ["dimensionTypeId"] = dimensionTypeId,
            ["offsetMm"] = offsetMm,
            ["leaderLengthMm"] = leaderLengthMm
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_place_dimensions", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Room geometry & device placement (issue #52) ─────────────────────────────

    [McpServerTool(Name = "revit_list_levels", ReadOnly = true),
     Description("Lists host levels (id, name, elevationMm, projectElevationMm = host internal Z) and, with linkInstanceId, the link's levels mapped to host levels by elevation.")]
    public async Task<string> ListLevels(
        [Description("Optional link instance id to also list and map the link's levels")] long linkInstanceId = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["linkInstanceId"] = linkInstanceId };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_list_levels", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_get_room_geometry", ReadOnly = true),
     Description("Reads rooms for device placement in host internal mm: boundary (outer clockwise + holes), centroid, interiorPoint, areaM2, heightMm, ceilingHeightMm (lowest linked ceiling, null if none), doors[] (location, widthMm, wallIndex, along range, facingIntoRoom, swingIntoRoom, hingeSide, lockSide) and windows[] (sillHeightMm). source=host|link; IFC links without Rooms fall back to IfcSpace geometry (Revit 2026). Values are live.")]
    public async Task<string> GetRoomGeometry(
        [Description("host | link (default: link when linkInstanceId is set, else host)")] string? source = null,
        [Description("Link instance id (AR link); optional when only one link is loaded")] long linkInstanceId = 0,
        [Description("Host or link level name filter")] string? levelName = null,
        [Description("Room numbers to read")] string[]? roomNumbers = null,
        [Description("Room name filter (text or regex, case-insensitive)")] string? nameFilter = null,
        [Description("Include doors (default true)")] bool includeDoors = true,
        [Description("Include windows (default true)")] bool includeWindows = true,
        [Description("Include ceiling height (default true)")] bool includeCeilingHeight = true,
        [Description("Max rooms (default 200)")] int limit = 200,
        [Description("Project root with .rktools config (optional; found above the model file)")] string? projectRoot = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RoomArgs(source, linkInstanceId, levelName, projectRoot);
        args["roomNumbers"] = roomNumbers ?? [];
        args["nameFilter"] = nameFilter ?? string.Empty;
        args["includeDoors"] = includeDoors;
        args["includeWindows"] = includeWindows;
        args["includeCeilingHeight"] = includeCeilingHeight;
        args["limit"] = limit;
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_get_room_geometry", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_get_room_walls", ReadOnly = true),
     Description("Lists one room's wall faces seen from inside (host mm): index (= wallIndex for revit_place_at_wall), wallId, typeName, thicknessMm, axis, innerFace, normalIntoRoom, lengthMm, isCurved, isSeparationLine and openings (fromMm/toMm along the face).")]
    public async Task<string> GetRoomWalls(
        [Description("Room number")] string? roomNumber = null,
        [Description("Room element id in the source model (alternative to roomNumber)")] long roomId = 0,
        [Description("host | link")] string? source = null,
        [Description("Link instance id")] long linkInstanceId = 0,
        [Description("Level name, when room numbers repeat across levels")] string? levelName = null,
        [Description("Project root (optional)")] string? projectRoot = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RoomArgs(source, linkInstanceId, levelName, projectRoot);
        args["roomNumber"] = roomNumber ?? string.Empty;
        args["roomId"] = roomId;
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_get_room_walls", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_get_device_codes", ReadOnly = true),
     Description("Reads the device code map ('deviceCodes' in the project config) and 'devicePlacement' settings, and checks every code against the model: ok | missingType | missingSource | missingFamily.")]
    public async Task<string> GetDeviceCodes(
        [Description("Project root (optional when a .rktools folder exists above the model file)")] string? projectRoot = null,
        [Description("Inline device codes overriding the project config: {CODE: {family, type, mount, ...}}")] object? deviceCodes = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["projectRoot"] = projectRoot ?? string.Empty };
        args["deviceCodes"] = ToJToken(deviceCodes);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_get_device_codes", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_set_device_codes"),
     Description("Writes device codes into the project config (requires approval, backs up first). deviceCodes: {CODE: {family, type, mount: wall|ceiling|floor, heightMm, offsetFromWallMm, offsetFromCeilingMm, doorSide: lock|hinge, doorOffsetMm, rotationOffsetDeg, avoidCategories[], clearanceMm, maxSpacingMm, maxDistFromWallMm, coverageRadiusMm, fovDeg, rangeM, detectorType (pointSmoke|linearSmoke|aspirating|pointHeat|linearHeat|flame|co|sounder), detectorClass, soundLevelDb (sounders, dB(A) at 1 m), tone, sourceType, typeParameters{}}}. Merges by code unless replace=true; removeCodes[] deletes. settings: {roomParameter, handOrientationPointsTo: latch|hinge, swingTowardFacing}. Invalid entries write nothing.")]
    public async Task<string> SetDeviceCodes(
        [Description("Device code entries keyed by code")] object? deviceCodes = null,
        [Description("Codes to remove")] string[]? removeCodes = null,
        [Description("Replace the whole map instead of merging (default false)")] bool replace = false,
        [Description("devicePlacement settings to merge: {roomParameter, handOrientationPointsTo, swingTowardFacing}")] object? settings = null,
        [Description("Project root (optional when a .rktools folder exists above the model file)")] string? projectRoot = null,
        [Description("Back up the config before writing (default true)")] bool backupBeforeOverwrite = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["deviceCodes"] = ToJToken(deviceCodes),
            ["removeCodes"] = removeCodes ?? [],
            ["replace"] = replace,
            ["settings"] = ToJToken(settings),
            ["projectRoot"] = projectRoot ?? string.Empty,
            ["backupBeforeOverwrite"] = backupBeforeOverwrite
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_set_device_codes", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_ensure_device_types", ReadOnly = true),
     Description("Previews which device-code family types exist, will be created by duplicating sourceType (same family), or are blocked, with a check of every typeParameters value. No changes.")]
    public async Task<string> PreviewEnsureDeviceTypes(
        [Description("Codes to process (default all)")] string[]? codes = null,
        [Description("Also write Type Comments = code")] bool setTypeCommentsToCode = false,
        [Description("Write typeParameters onto types that already exist")] bool updateExisting = false,
        [Description("Inline device codes overriding the config")] object? deviceCodes = null,
        [Description("Project root (optional)")] string? projectRoot = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = EnsureTypeArgs(codes, setTypeCommentsToCode, updateExisting, deviceCodes, projectRoot);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_ensure_device_types", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_ensure_device_types"),
     Description("Creates missing device-code family types by duplicating each code's sourceType in the same family and naming the copy after the code's type, then writes typeParameters. Requires approval; undoable. Run revit_preview_ensure_device_types first.")]
    public async Task<string> EnsureDeviceTypes(
        [Description("Codes to process (default all)")] string[]? codes = null,
        [Description("Also write Type Comments = code")] bool setTypeCommentsToCode = false,
        [Description("Write typeParameters onto types that already exist")] bool updateExisting = false,
        [Description("Inline device codes overriding the config")] object? deviceCodes = null,
        [Description("Project root (optional)")] string? projectRoot = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = EnsureTypeArgs(codes, setTypeCommentsToCode, updateExisting, deviceCodes, projectRoot);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_ensure_device_types", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_place_at_wall", ReadOnly = true),
     Description("Previews unhosted wall devices by device code against room walls (host or linked/IFC rooms), no changes. placements=[{deviceCode, roomNumber, levelName?, wallIndex | wallId | nearestToPoint{x,y} | nearDoorId, alongMm | alongFraction | nearDoorId + doorSide (lock|hinge) + offsetMm, heightMm?, count?, spacingMm?}]. Point = inner face + normal x offsetFromWallMm, facing into the room, z = level + heightMm. Warns: openings +-100 mm, door leaves, corners <200 mm, outside room, duplicates <200 mm.")]
    public async Task<string> PreviewPlaceAtWall(
        [Description("Placement entries (see description)")] object[] placements,
        [Description("host | link")] string? source = null,
        [Description("Link instance id (AR link)")] long linkInstanceId = 0,
        [Description("Default level name for room lookup")] string? levelName = null,
        [Description("Inline device codes overriding the config")] object? deviceCodes = null,
        [Description("Project root (optional)")] string? projectRoot = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RoomArgs(source, linkInstanceId, levelName, projectRoot);
        args["placements"] = ToJToken(placements);
        args["deviceCodes"] = ToJToken(deviceCodes);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_place_at_wall", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_place_at_wall"),
     Description("Places unhosted wall devices by device code. Requires approval; one undoable transaction. Same arguments as revit_preview_place_at_wall (run it first) plus skipDevicesWithWarnings and roomParameter (room number target parameter).")]
    public async Task<string> PlaceAtWall(
        [Description("Placement entries (see revit_preview_place_at_wall)")] object[] placements,
        [Description("host | link")] string? source = null,
        [Description("Link instance id (AR link)")] long linkInstanceId = 0,
        [Description("Default level name for room lookup")] string? levelName = null,
        [Description("Skip devices whose preview had warnings (default false)")] bool skipDevicesWithWarnings = false,
        [Description("Instance parameter that receives the room number (overrides config)")] string? roomParameter = null,
        [Description("Inline device codes overriding the config")] object? deviceCodes = null,
        [Description("Project root (optional)")] string? projectRoot = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RoomArgs(source, linkInstanceId, levelName, projectRoot);
        args["placements"] = ToJToken(placements);
        args["deviceCodes"] = ToJToken(deviceCodes);
        args["skipDevicesWithWarnings"] = skipDevicesWithWarnings;
        args["roomParameter"] = roomParameter ?? string.Empty;
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_place_at_wall", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_place_in_room", ReadOnly = true),
     Description("Previews unhosted devices inside rooms, no changes. strategy: center | grid (maxSpacingMm, maxDistFromWallMm, coverageRadiusMm; reports uncovered m2) | nearDoor (side inside|outside, doorSide lock|hinge, offsetMm) | points ([{u,v}] 0..1 of the room bbox). Ceiling codes: z = ceiling - offsetFromCeilingMm; others level + heightMm. Fire detectors (detectorType) follow the fire rules: grid spacing/wall distance from 6.5.2.2/6.5.2.3 (smoke 8.8/4.4 m, heat 6.4/3.2 m; corridors up to 2 m wide on the centreline at 12.4/9.0 m), ceilingSlopeDeg widens them, and Table 1 blocks unsuitable room heights. Warns about avoidCategories within clearanceMm, outside-room points, duplicates.")]
    public async Task<string> PreviewPlaceInRoom(
        [Description("Device code")] string deviceCode,
        [Description("Room numbers")] string[]? roomNumbers = null,
        [Description("Room name filter (text or regex)")] string? roomFilter = null,
        [Description("center | grid | nearDoor | points (default center)")] string strategy = "center",
        [Description("grid: max spacing between devices (default from code)")] double? maxSpacingMm = null,
        [Description("grid: max distance from walls (default from code)")] double? maxDistFromWallMm = null,
        [Description("grid: coverage radius to verify (default half the cell diagonal)")] double? coverageRadiusMm = null,
        [Description("nearDoor: inside | outside")] string side = "inside",
        [Description("nearDoor: lock | hinge (default from code)")] string? doorSide = null,
        [Description("nearDoor: clearance from the door edge (default from code)")] double? offsetMm = null,
        [Description("points: [{u, v}] relative to the room bounding box")] object[]? points = null,
        [Description("Override height (wall/floor: above level; ceiling: above floor)")] double? heightMm = null,
        [Description("Fire detectors: ceiling slope in degrees (+1 % spacing per degree, max 25 %)")] double ceilingSlopeDeg = 0,
        [Description("Fire detectors: auto (corridors up to 2 m wide get a centreline row) | off")] string corridorMode = "auto",
        [Description("Fire detectors: place even where Table 1 says the type is unsuitable for the room height")] bool allowUnsuitableHeight = false,
        [Description("host | link")] string? source = null,
        [Description("Link instance id")] long linkInstanceId = 0,
        [Description("Level name filter")] string? levelName = null,
        [Description("Inline device codes overriding the config")] object? deviceCodes = null,
        [Description("Project root (optional)")] string? projectRoot = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = InRoomArgs(deviceCode, roomNumbers, roomFilter, strategy, maxSpacingMm, maxDistFromWallMm, coverageRadiusMm,
            side, doorSide, offsetMm, points, heightMm, source, linkInstanceId, levelName, deviceCodes, projectRoot);
        AddFireArgs(args, ceilingSlopeDeg, corridorMode, allowUnsuitableHeight);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_place_in_room", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_place_in_room"),
     Description("Places unhosted devices inside rooms by device code (center | grid | nearDoor | points). Requires approval; one undoable transaction. Same arguments as revit_preview_place_in_room (run it first) plus skipDevicesWithWarnings and roomParameter.")]
    public async Task<string> PlaceInRoom(
        [Description("Device code")] string deviceCode,
        [Description("Room numbers")] string[]? roomNumbers = null,
        [Description("Room name filter (text or regex)")] string? roomFilter = null,
        [Description("center | grid | nearDoor | points (default center)")] string strategy = "center",
        [Description("grid: max spacing between devices")] double? maxSpacingMm = null,
        [Description("grid: max distance from walls")] double? maxDistFromWallMm = null,
        [Description("grid: coverage radius to verify")] double? coverageRadiusMm = null,
        [Description("nearDoor: inside | outside")] string side = "inside",
        [Description("nearDoor: lock | hinge")] string? doorSide = null,
        [Description("nearDoor: clearance from the door edge")] double? offsetMm = null,
        [Description("points: [{u, v}]")] object[]? points = null,
        [Description("Override height")] double? heightMm = null,
        [Description("Fire detectors: ceiling slope in degrees")] double ceilingSlopeDeg = 0,
        [Description("Fire detectors: auto | off (corridor centreline layout)")] string corridorMode = "auto",
        [Description("Fire detectors: place even where Table 1 says unsuitable")] bool allowUnsuitableHeight = false,
        [Description("host | link")] string? source = null,
        [Description("Link instance id")] long linkInstanceId = 0,
        [Description("Level name filter")] string? levelName = null,
        [Description("Skip devices whose preview had warnings (default false)")] bool skipDevicesWithWarnings = false,
        [Description("Instance parameter that receives the room number (overrides config)")] string? roomParameter = null,
        [Description("Inline device codes overriding the config")] object? deviceCodes = null,
        [Description("Project root (optional)")] string? projectRoot = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = InRoomArgs(deviceCode, roomNumbers, roomFilter, strategy, maxSpacingMm, maxDistFromWallMm, coverageRadiusMm,
            side, doorSide, offsetMm, points, heightMm, source, linkInstanceId, levelName, deviceCodes, projectRoot);
        args["skipDevicesWithWarnings"] = skipDevicesWithWarnings;
        args["roomParameter"] = roomParameter ?? string.Empty;
        AddFireArgs(args, ceilingSlopeDeg, corridorMode, allowUnsuitableHeight);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_place_in_room", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_export_view_image", ReadOnly = true),
     Description("Exports a view as PNG and returns the image so you can check placements visually. viewId (default active view); cropToRoom (room number, plan views) or bboxMm {minX,minY,maxX,maxY}; marginMm (default 1000); pixelSize (default 2000); highlightElementIds or highlightIds drawn red. Temporary crop/highlight is rolled back. imageTransform maps pixels to coordinates so positions can be measured on the image; it comes from a temporary line in a second export: {widthPx, heightPx, mmPerPx, coordinateSystem (model | sheet), originMm (the top-left pixel), rightDirection, upDirection, contentBoxPx (where the crop is; grids and annotation can make the image larger on any side)}. Model point = originMm + rightDirection*px*mmPerPx - upDirection*py*mmPerPx. It is null, with imageTransformNote, for a view without an active crop, a 3D view, or when it could not be measured.")]
    public async Task<IEnumerable<ModelContextProtocol.Protocol.ContentBlock>> ExportViewImage(
        [Description("View id (default: active view)")] long viewId = 0,
        [Description("Room number to crop to (plan views)")] string? cropToRoom = null,
        [Description("Crop box in host internal mm: {minX, minY, maxX, maxY}")] object? bboxMm = null,
        [Description("Margin around the crop (default 1000 mm)")] double marginMm = 1000,
        [Description("Image width in pixels (default 2000)")] int pixelSize = 2000,
        [Description("Element ids to highlight in red")] long[]? highlightElementIds = null,
        [Description("Same as highlightElementIds")] long[]? highlightIds = null,
        [Description("host | link (for cropToRoom)")] string? source = null,
        [Description("Link instance id (for cropToRoom)")] long linkInstanceId = 0,
        [Description("Level name (for cropToRoom)")] string? levelName = null,
        [Description("Return the image inline (default true); false returns only the path")] bool returnImage = true,
        [Description("Folder for the PNG (default %TEMP%\\RevitMCP\\images)")] string? outputFolder = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RoomArgs(source, linkInstanceId, levelName, null);
        args["viewId"] = viewId;
        args["cropToRoom"] = cropToRoom ?? string.Empty;
        args["bboxMm"] = ToJToken(bboxMm);
        args["marginMm"] = marginMm;
        args["pixelSize"] = pixelSize;
        args["highlightElementIds"] = highlightElementIds ?? [];
        args["highlightIds"] = highlightIds ?? [];
        args["outputFolder"] = outputFolder ?? string.Empty;

        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_export_view_image", args, cancellationToken);
        var blocks = new List<ModelContextProtocol.Protocol.ContentBlock>
        {
            new ModelContextProtocol.Protocol.TextContentBlock { Text = FormatResult(result) }
        };

        if (returnImage && result.Success && result.Data != null)
        {
            try
            {
                var path = Newtonsoft.Json.Linq.JToken.FromObject(result.Data)["imagePath"]?.ToString();
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    blocks.Add(ModelContextProtocol.Protocol.ImageContentBlock.FromBytes(
                        await File.ReadAllBytesAsync(path, cancellationToken), "image/png"));
            }
            catch (Exception ex)
            {
                blocks.Add(new ModelContextProtocol.Protocol.TextContentBlock { Text = $"Image could not be attached: {ex.Message}" });
            }
        }

        return blocks;
    }

    [McpServerTool(Name = "revit_get_linked_elements_in_room", ReadOnly = true),
     Description("Lists elements of given categories (Lighting Fixtures, Air Terminals, Ceilings, Furniture, …) standing in a room, host mm: id, model, category, typeName, location {x,y,z}, bbox. Rooms from source/linkInstanceId; elements from elementLinkInstanceIds[] (e.g. EK/KVJ links) and/or includeHost, default the room source model.")]
    public async Task<string> GetLinkedElementsInRoom(
        [Description("Categories to list")] string[] categories,
        [Description("Room number")] string? roomNumber = null,
        [Description("Room numbers")] string[]? roomNumbers = null,
        [Description("Room name filter (text or regex)")] string? roomFilter = null,
        [Description("Room source: host | link")] string? source = null,
        [Description("Room source link instance id (AR link)")] long linkInstanceId = 0,
        [Description("Links to read elements from (default: the room source model)")] long[]? elementLinkInstanceIds = null,
        [Description("Also read elements from the host model")] bool includeHost = false,
        [Description("Level name")] string? levelName = null,
        [Description("Max elements per room (default 500)")] int limitPerRoom = 500,
        [Description("Keep the pre-#107 flat bbox fields (minX…maxZ) next to the new ones. Default true, for one release.")] bool legacy = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RoomArgs(source, linkInstanceId, levelName, null);
        args["legacy"] = legacy;
        args["categories"] = categories;
        args["roomNumber"] = roomNumber ?? string.Empty;
        args["roomNumbers"] = roomNumbers ?? [];
        args["roomFilter"] = roomFilter ?? string.Empty;
        args["elementLinkInstanceIds"] = elementLinkInstanceIds ?? [];
        args["includeHost"] = includeHost;
        args["limitPerRoom"] = limitPerRoom;
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_get_linked_elements_in_room", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_rotate_elements", ReadOnly = true),
     Description("Previews rotating elements about their own insertion point, no changes. rotations=[{elementId, angleDeg (absolute facing, CCW from +X) | rotateByDeg | faceToward {x,y} (host mm), expectedAngleDeg?}] or elementIds + one shared target. expectedAngleDeg is a staleness check within angleToleranceDeg (default 0.5). Works on any element: family instances about their insertion point, text notes in their view about their insertion point (angleDeg = the text angle, 0 = horizontal; or use revit_set_text_notes rotationDeg), point elements about their point, lines about their midpoint, anything else about its box centre (rotateByDeg only). Every id is listed with kind and status.")]
    public async Task<string> PreviewRotateElements(
        [Description("Per-element rotations")] object[]? rotations = null,
        [Description("Elements sharing one target")] long[]? elementIds = null,
        [Description("Shared absolute facing angle")] double? angleDeg = null,
        [Description("Shared relative rotation")] double? rotateByDeg = null,
        [Description("Shared point to face {x, y} (host mm)")] object? faceToward = null,
        [Description("Staleness tolerance (default 0.5°)")] double angleToleranceDeg = 0.5,
        [Description("Skip pinned elements (default true)")] bool skipPinned = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RotateArgs(rotations, elementIds, angleDeg, rotateByDeg, faceToward, angleToleranceDeg, skipPinned);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_rotate_elements", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_rotate_elements"),
     Description("Rotates any element: family instances and point elements about their insertion point, text notes in their view, lines about their midpoint, other elements about their box centre. A group instance id rotates the whole group about its origin. Requires approval; one undoable transaction. Same arguments as revit_preview_rotate_elements plus atomic (default true).")]
    public async Task<string> RotateElements(
        [Description("Per-element rotations")] object[]? rotations = null,
        [Description("Elements sharing one target")] long[]? elementIds = null,
        [Description("Shared absolute facing angle")] double? angleDeg = null,
        [Description("Shared relative rotation")] double? rotateByDeg = null,
        [Description("Shared point to face {x, y} (host mm)")] object? faceToward = null,
        [Description("Staleness tolerance (default 0.5°)")] double angleToleranceDeg = 0.5,
        [Description("Skip pinned elements (default true)")] bool skipPinned = true,
        [Description("Any failure undoes all (default true)")] bool atomic = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RotateArgs(rotations, elementIds, angleDeg, rotateByDeg, faceToward, angleToleranceDeg, skipPinned);
        args["atomic"] = atomic;
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_rotate_elements", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_set_elevation", ReadOnly = true),
     Description("Previews setting elements' elevation above their level, no changes. elevations=[{elementId, elevationFromLevelMm, expectedElevationFromLevelMm?}] or elementIds + elevationFromLevelMm; expected values are a staleness check within toleranceMm (default 1).")]
    public async Task<string> PreviewSetElevation(
        [Description("Per-element elevations")] object[]? elevations = null,
        [Description("Elements sharing one elevation")] long[]? elementIds = null,
        [Description("Shared elevation above level")] double? elevationFromLevelMm = null,
        [Description("Staleness tolerance (default 1 mm)")] double toleranceMm = 1,
        [Description("Skip pinned elements (default true)")] bool skipPinned = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = ElevationArgs(elevations, elementIds, elevationFromLevelMm, toleranceMm, skipPinned);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_set_elevation", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_set_elevation"),
     Description("Sets elements' elevation above their level. Requires approval; one undoable transaction. Same arguments as revit_preview_set_elevation plus atomic (default true).")]
    public async Task<string> SetElevation(
        [Description("Per-element elevations")] object[]? elevations = null,
        [Description("Elements sharing one elevation")] long[]? elementIds = null,
        [Description("Shared elevation above level")] double? elevationFromLevelMm = null,
        [Description("Staleness tolerance (default 1 mm)")] double toleranceMm = 1,
        [Description("Skip pinned elements (default true)")] bool skipPinned = true,
        [Description("Any failure undoes all (default true)")] bool atomic = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = ElevationArgs(elevations, elementIds, elevationFromLevelMm, toleranceMm, skipPinned);
        args["atomic"] = atomic;
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_set_elevation", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_assign_room_to_elements", ReadOnly = true),
     Description("Previews writing the room number (from the room each device stands in) into a text parameter, no changes. Elements: elementIds or devices of the device code map (codes[] limits). roomParameter (default devicePlacement.roomParameter); onlyEmpty keeps existing values. Rooms from source/linkInstanceId (linked Room or IfcSpace).")]
    public async Task<string> PreviewAssignRoomToElements(
        [Description("Elements (default: all devices of the device code map)")] long[]? elementIds = null,
        [Description("Only devices with these codes")] string[]? codes = null,
        [Description("Text parameter for the room number")] string? roomParameter = null,
        [Description("Only fill empty values")] bool onlyEmpty = false,
        [Description("Room source: host | link")] string? source = null,
        [Description("Room source link instance id")] long linkInstanceId = 0,
        [Description("Level name")] string? levelName = null,
        [Description("Project root (optional)")] string? projectRoot = null,
        [Description("Inline device codes overriding the project config: {CODE: {family, type, mount, ...}}")] object? deviceCodes = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = AssignRoomArgs(elementIds, codes, roomParameter, onlyEmpty, source, linkInstanceId, levelName, projectRoot);
        args["deviceCodes"] = ToJToken(deviceCodes);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_assign_room_to_elements", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_assign_room_to_elements"),
     Description("Writes the room number into existing devices' room parameter. Requires approval; one undoable transaction. Same arguments as revit_preview_assign_room_to_elements plus atomic (default true).")]
    public async Task<string> AssignRoomToElements(
        [Description("Elements (default: all devices of the device code map)")] long[]? elementIds = null,
        [Description("Only devices with these codes")] string[]? codes = null,
        [Description("Text parameter for the room number")] string? roomParameter = null,
        [Description("Only fill empty values")] bool onlyEmpty = false,
        [Description("Room source: host | link")] string? source = null,
        [Description("Room source link instance id")] long linkInstanceId = 0,
        [Description("Level name")] string? levelName = null,
        [Description("Project root (optional)")] string? projectRoot = null,
        [Description("Any failure undoes all (default true)")] bool atomic = true,
        [Description("Inline device codes overriding the project config: {CODE: {family, type, mount, ...}}")] object? deviceCodes = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = AssignRoomArgs(elementIds, codes, roomParameter, onlyEmpty, source, linkInstanceId, levelName, projectRoot);
        args["atomic"] = atomic;
        args["deviceCodes"] = ToJToken(deviceCodes);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_assign_room_to_elements", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_check_devices_per_room", ReadOnly = true),
     Description("Checks device counts per room against rules=[{code, min?, max?, roomFilter? (name regex), excludeRoomFilter?, roomNumbers?, minAreaM2?, maxAreaM2?}], lists devices outside every room, and devices whose height is off their code by more than heightToleranceMm (default 50). Rooms from source/linkInstanceId; devices from the device code map (codes[] limits).")]
    public async Task<string> CheckDevicesPerRoom(
        [Description("Count rules")] object[] rules,
        [Description("Only devices with these codes")] string[]? codes = null,
        [Description("Height tolerance (default 50 mm)")] double heightToleranceMm = 50,
        [Description("Room source: host | link")] string? source = null,
        [Description("Room source link instance id")] long linkInstanceId = 0,
        [Description("Level name")] string? levelName = null,
        [Description("Project root (optional)")] string? projectRoot = null,
        [Description("Inline device codes overriding the project config: {CODE: {family, type, mount, ...}}")] object? deviceCodes = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RoomArgs(source, linkInstanceId, levelName, projectRoot);
        args["rules"] = ToJToken(rules);
        args["codes"] = codes ?? [];
        args["heightToleranceMm"] = heightToleranceMm;
        args["deviceCodes"] = ToJToken(deviceCodes);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_check_devices_per_room", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_check_device_alignment", ReadOnly = true),
     Description("Checks that unhosted devices still sit on their mount after a linked-model update: wall (distance from the nearest wall face vs offsetFromWallMm, negative = inside the wall; height vs heightMm), ceiling (gap below the linked ceiling vs offsetFromCeilingMm), floor (height vs heightMm); devices outside every room are listed. toleranceMm (default 20). Returns suggestedMoves for revit_preview_move_elements / revit_move_elements.")]
    public async Task<string> CheckDeviceAlignment(
        [Description("Only devices with these codes")] string[]? codes = null,
        [Description("Tolerance (default 20 mm)")] double toleranceMm = 20,
        [Description("Room source: host | link")] string? source = null,
        [Description("Room source link instance id")] long linkInstanceId = 0,
        [Description("Level name")] string? levelName = null,
        [Description("Project root (optional)")] string? projectRoot = null,
        [Description("Inline device codes overriding the project config: {CODE: {family, type, mount, ...}}")] object? deviceCodes = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RoomArgs(source, linkInstanceId, levelName, projectRoot);
        args["codes"] = codes ?? [];
        args["toleranceMm"] = toleranceMm;
        args["deviceCodes"] = ToJToken(deviceCodes);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_check_device_alignment", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_check_coverage", ReadOnly = true),
     Description("Checks per-room coverage on a sample grid (stepMm, default 500). Radius devices (smoke detectors, APs): radiusMm, else the code's coverageRadiusMm, else 7500. Cameras (codes with fovDeg): view sector fovDeg x rangeM. scope: room (only devices in the room count) | level (all devices on the storey; default for codes with coverageRadiusMm and no fovDeg). Returns covered %, uncovered m² and uncovered regions (area + centre) per room.")]
    public async Task<string> CheckCoverage(
        [Description("Device codes to check")] string[] codes,
        [Description("Room numbers")] string[]? roomNumbers = null,
        [Description("Room name filter (text or regex)")] string? roomFilter = null,
        [Description("Override radius for radius devices")] double? radiusMm = null,
        [Description("room | level (default per code)")] string? scope = null,
        [Description("Sample spacing (default 500 mm)")] double stepMm = 500,
        [Description("Uncovered regions listed per room (default 5)")] int maxRegionsPerRoom = 5,
        [Description("Ceiling slope for fire detector radii (+1 % per degree, max 25 %)")] double ceilingSlopeDeg = 0,
        [Description("Room source: host | link")] string? source = null,
        [Description("Room source link instance id")] long linkInstanceId = 0,
        [Description("Level name")] string? levelName = null,
        [Description("Project root (optional)")] string? projectRoot = null,
        [Description("Inline device codes overriding the project config: {CODE: {family, type, mount, ...}}")] object? deviceCodes = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RoomArgs(source, linkInstanceId, levelName, projectRoot);
        args["codes"] = codes;
        args["roomNumbers"] = roomNumbers ?? [];
        args["roomFilter"] = roomFilter ?? string.Empty;
        if (radiusMm != null) args["radiusMm"] = radiusMm;
        args["scope"] = scope ?? string.Empty;
        args["stepMm"] = stepMm;
        args["maxRegionsPerRoom"] = maxRegionsPerRoom;
        args["ceilingSlopeDeg"] = ceilingSlopeDeg;
        args["deviceCodes"] = ToJToken(deviceCodes);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_check_coverage", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_check_fire_alarm", ReadOnly = true),
     Description("Checks fire alarm devices per room (device codes with detectorType): Table 1 detector type vs room height (suitable/conditional/unsuitable), rooms without detection (excludeRoomFilter), point detector coverage (smoke/CO/ASD 6.2 m, heat 4.5 m, x ceilingSlopeDeg factor; corridor spacing and end distance), sounder levels (65 dB(A) or ambient + 10, 75 dB(A) in sleepingRoomFilter rooms, max 118 dB(A); free-field estimate) and one alarm tone for all sounders.")]
    public async Task<string> CheckFireAlarm(
        [Description("Room numbers")] string[]? roomNumbers = null,
        [Description("Room name filter (text or regex)")] string? roomFilter = null,
        [Description("Rooms that need no detection or alarm (name regex), e.g. WC")] string? excludeRoomFilter = null,
        [Description("Rooms where people sleep (name regex): 75 dB(A) needed")] string? sleepingRoomFilter = null,
        [Description("Ambient noise lasting over 30 s, dB(A), for all rooms")] double? ambientNoiseDb = null,
        [Description("Per-room ambient noise: [{roomFilter, ambientNoiseDb}]")] object[]? roomNoise = null,
        [Description("Sounders counted: room (default) | level")] string soundScope = "room",
        [Description("Ceiling slope in degrees")] double ceilingSlopeDeg = 0,
        [Description("Sample spacing (default 500 mm)")] double stepMm = 500,
        [Description("Only these device codes")] string[]? codes = null,
        [Description("Room source: host | link")] string? source = null,
        [Description("Room source link instance id")] long linkInstanceId = 0,
        [Description("Level name")] string? levelName = null,
        [Description("Project root (optional)")] string? projectRoot = null,
        [Description("Inline device codes overriding the project config: {CODE: {family, type, mount, ...}}")] object? deviceCodes = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RoomArgs(source, linkInstanceId, levelName, projectRoot);
        args["roomNumbers"] = roomNumbers ?? [];
        args["roomFilter"] = roomFilter ?? string.Empty;
        args["excludeRoomFilter"] = excludeRoomFilter ?? string.Empty;
        args["sleepingRoomFilter"] = sleepingRoomFilter ?? string.Empty;
        if (ambientNoiseDb != null) args["ambientNoiseDb"] = ambientNoiseDb;
        args["roomNoise"] = ToJToken(roomNoise);
        args["soundScope"] = soundScope;
        args["ceilingSlopeDeg"] = ceilingSlopeDeg;
        args["stepMm"] = stepMm;
        args["codes"] = codes ?? [];
        args["deviceCodes"] = ToJToken(deviceCodes);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_check_fire_alarm", args, cancellationToken));
    }

    private static void AddFireArgs(Dictionary<string, object?> args, double ceilingSlopeDeg, string corridorMode, bool allowUnsuitableHeight)
    {
        args["ceilingSlopeDeg"] = ceilingSlopeDeg;
        args["corridorMode"] = corridorMode;
        args["allowUnsuitableHeight"] = allowUnsuitableHeight;
    }

    private static Dictionary<string, object?> RotateArgs(
        object[]? rotations, long[]? elementIds, double? angleDeg, double? rotateByDeg, object? faceToward,
        double angleToleranceDeg, bool skipPinned)
    {
        var args = new Dictionary<string, object?>
        {
            ["rotations"] = ToJToken(rotations),
            ["elementIds"] = elementIds ?? [],
            ["angleToleranceDeg"] = angleToleranceDeg,
            ["skipPinned"] = skipPinned
        };
        if (angleDeg != null) args["angleDeg"] = angleDeg;
        if (rotateByDeg != null) args["rotateByDeg"] = rotateByDeg;
        if (faceToward != null) args["faceToward"] = ToJToken(faceToward);
        return args;
    }

    private static Dictionary<string, object?> ElevationArgs(
        object[]? elevations, long[]? elementIds, double? elevationFromLevelMm, double toleranceMm, bool skipPinned)
    {
        var args = new Dictionary<string, object?>
        {
            ["elevations"] = ToJToken(elevations),
            ["elementIds"] = elementIds ?? [],
            ["toleranceMm"] = toleranceMm,
            ["skipPinned"] = skipPinned
        };
        if (elevationFromLevelMm != null) args["elevationFromLevelMm"] = elevationFromLevelMm;
        return args;
    }

    private static Dictionary<string, object?> AssignRoomArgs(
        long[]? elementIds, string[]? codes, string? roomParameter, bool onlyEmpty,
        string? source, long linkInstanceId, string? levelName, string? projectRoot)
    {
        var args = RoomArgs(source, linkInstanceId, levelName, projectRoot);
        args["elementIds"] = elementIds ?? [];
        args["codes"] = codes ?? [];
        args["roomParameter"] = roomParameter ?? string.Empty;
        args["onlyEmpty"] = onlyEmpty;
        return args;
    }

    private static Dictionary<string, object?> RoomArgs(string? source, long linkInstanceId, string? levelName, string? projectRoot) =>
        new()
        {
            ["source"] = source ?? string.Empty,
            ["linkInstanceId"] = linkInstanceId,
            ["levelName"] = levelName ?? string.Empty,
            ["projectRoot"] = projectRoot ?? string.Empty
        };

    private static Dictionary<string, object?> EnsureTypeArgs(
        string[]? codes, bool setTypeCommentsToCode, bool updateExisting, object? deviceCodes, string? projectRoot) =>
        new()
        {
            ["codes"] = codes ?? [],
            ["setTypeCommentsToCode"] = setTypeCommentsToCode,
            ["updateExisting"] = updateExisting,
            ["deviceCodes"] = ToJToken(deviceCodes),
            ["projectRoot"] = projectRoot ?? string.Empty
        };

    private static Dictionary<string, object?> InRoomArgs(
        string deviceCode, string[]? roomNumbers, string? roomFilter, string strategy,
        double? maxSpacingMm, double? maxDistFromWallMm, double? coverageRadiusMm,
        string side, string? doorSide, double? offsetMm, object[]? points, double? heightMm,
        string? source, long linkInstanceId, string? levelName, object? deviceCodes, string? projectRoot)
    {
        var args = RoomArgs(source, linkInstanceId, levelName, projectRoot);
        args["deviceCode"] = deviceCode;
        args["roomNumbers"] = roomNumbers ?? [];
        args["roomFilter"] = roomFilter ?? string.Empty;
        args["strategy"] = strategy;
        args["side"] = side;
        args["points"] = ToJToken(points);
        args["deviceCodes"] = ToJToken(deviceCodes);
        // Optional numbers are only sent when given, so the add-in falls back to the code's defaults.
        if (maxSpacingMm != null) args["maxSpacingMm"] = maxSpacingMm;
        if (maxDistFromWallMm != null) args["maxDistFromWallMm"] = maxDistFromWallMm;
        if (coverageRadiusMm != null) args["coverageRadiusMm"] = coverageRadiusMm;
        if (doorSide != null) args["doorSide"] = doorSide;
        if (offsetMm != null) args["offsetMm"] = offsetMm;
        if (heightMm != null) args["heightMm"] = heightMm;
        return args;
    }

    private static readonly JsonSerializerSettings ResultSerializerSettings = new()
    {
        Formatting = Formatting.None,
        NullValueHandling = NullValueHandling.Ignore
    };

    private static string FormatResult(McpToolResult result)
    {
        var response = new
        {
            success = result.Success,
            status = result.Status,
            message = result.Message,
            durationMs = result.DurationMs,
            data = result.Data,
            warnings = result.Warnings is { Count: > 0 } ? result.Warnings : null,
            errors = result.Errors is { Count: > 0 } ? result.Errors : null
        };
        return JsonConvert.SerializeObject(response, ResultSerializerSettings);
    }

    // ── Electrical Circuit Tools ──────────────────────────────────────────────

    [McpServerTool(Name = "revit_get_electrical_circuits", ReadOnly = true),
     Description("Lists electrical circuits (systems) in the active Revit document. Filter by panelName, circuitNumber, systemType (e.g. PowerCircuit). Options: includeElements (bool), includeParameters (bool), limit (int).")]
    public async Task<string> GetElectricalCircuits(
        [Description("Optional panel name filter (partial match)")] string? panelName = null,
        [Description("Optional circuit number filter (partial match)")] string? circuitNumber = null,
        [Description("Optional system type filter (e.g. PowerCircuit, Data, FireAlarm)")] string? systemType = null,
        [Description("Include connected elements per circuit. Heavy on large models; opt-in. Default false: elementCount is then null (not counted).")] bool includeElements = false,
        [Description("Include circuit parameters in response")] bool includeParameters = false,
        [Description("Max circuits to return (default 500)")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? string.Empty,
            ["circuitNumber"] = circuitNumber ?? string.Empty,
            ["systemType"] = systemType ?? string.Empty,
            ["includeElements"] = includeElements,
            ["includeParameters"] = includeParameters,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_electrical_circuits", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_circuit_info", ReadOnly = true),
     Description("Returns detailed information for one electrical circuit by element ID.")]
    public async Task<string> GetCircuitInfo(
        [Description("Element ID of the circuit")] long circuitId,
        [Description("Include connected elements (default true; false leaves elementCount null)")] bool includeElements = true,
        [Description("Include circuit parameters")] bool includeCircuitParameters = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["circuitId"] = circuitId,
            ["includeElements"] = includeElements,
            ["includeCircuitParameters"] = includeCircuitParameters
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_circuit_info", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_available_panels", ReadOnly = true),
     Description("Lists electrical equipment elements (panels/distribution boards) that circuits can be assigned to.")]
    public async Task<string> GetAvailablePanels(
        [Description("Optional name filter (partial match)")] string? nameContains = null,
        [Description("Max panels to return (default 500)")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["nameContains"] = nameContains ?? string.Empty,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_available_panels", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_available_cable_types", ReadOnly = true),
     Description("Lists cable types in the project if available. Returns a warning if cable types are not separately defined — use revit_get_available_wire_types in that case.")]
    public async Task<string> GetAvailableCableTypes(
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("revit_get_available_cable_types", new Dictionary<string, object?> { ["document"] = document ?? string.Empty }, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_preview_create_cable_type", ReadOnly = true),
     Description("Previews cable type creation WITHOUT changes: resolves the source cable type and reports, per new name, create | skipExisting | blocked plus a check of every parameter. Same arguments as revit_create_cable_type.")]
    public async Task<string> PreviewCreateCableType(
        [Description("Source (template) cable type name, e.g. 'Default' (see revit_get_available_cable_types)")] string? sourceTypeName = null,
        [Description("Source cable type element ID (alternative to sourceTypeName)")] long sourceTypeId = 0,
        [Description("Name of the new cable type")] string? newName = null,
        [Description("Several new names in one call; parameters apply to each")] string[]? newNames = null,
        [Description("Type parameter name-to-value object for the new type(s); numbers in project units")] object? parameters = null,
        [Description("Batch form: [{newName, parameters}] — one entry per new type")] object[]? items = null,
        [Description("When a type with the name exists: skip (default, returns its id) | error")] string ifExists = "skip",
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildCreateCableTypeArgs(sourceTypeName, sourceTypeId, newName, newNames, parameters, items, ifExists);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_create_cable_type", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_create_cable_type"),
     Description("Creates cable types by duplicating an existing one (like Duplicate in Revit). Requires approval; transaction-wrapped and undoable. Returns the new type ids for immediate use with revit_change_circuit_cable_or_wire_type / revit_set_circuit_parameter. Run revit_preview_create_cable_type first.")]
    public async Task<string> CreateCableType(
        [Description("Source (template) cable type name, e.g. 'Default' (see revit_get_available_cable_types)")] string? sourceTypeName = null,
        [Description("Source cable type element ID (alternative to sourceTypeName)")] long sourceTypeId = 0,
        [Description("Name of the new cable type")] string? newName = null,
        [Description("Several new names in one call; parameters apply to each")] string[]? newNames = null,
        [Description("Type parameter name-to-value object for the new type(s); numbers in project units")] object? parameters = null,
        [Description("Batch form: [{newName, parameters}] — one entry per new type")] object[]? items = null,
        [Description("When a type with the name exists: skip (default, returns its id) | error")] string ifExists = "skip",
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildCreateCableTypeArgs(sourceTypeName, sourceTypeId, newName, newNames, parameters, items, ifExists);
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_create_cable_type", args, cancellationToken));
    }

    private static Dictionary<string, object?> BuildCreateCableTypeArgs(
        string? sourceTypeName,
        long sourceTypeId,
        string? newName,
        string[]? newNames,
        object? parameters,
        object[]? items,
        string ifExists) =>
        new()
        {
            ["sourceTypeName"] = sourceTypeName ?? string.Empty,
            ["sourceTypeId"] = sourceTypeId,
            ["newName"] = newName ?? string.Empty,
            ["newNames"] = newNames ?? [],
            ["parameters"] = ToJToken(parameters),
            ["items"] = ToJToken(items),
            ["ifExists"] = ifExists
        };

    [McpServerTool(Name = "revit_get_available_wire_types", ReadOnly = true),
     Description("Lists all wire types available in the active Revit document.")]
    public async Task<string> GetAvailableWireTypes(
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("revit_get_available_wire_types", new Dictionary<string, object?> { ["document"] = document ?? string.Empty }, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_circuit_compatible_elements", ReadOnly = true),
     Description("Finds elements and checks whether they can be added to an electrical circuit. Supports useSelection, elementIds, or category+filters query. Optionally validates against a targetCircuitId.")]
    public async Task<string> GetCircuitCompatibleElements(
        [Description("If true, check current Revit selection")] bool useSelection = false,
        [Description("Explicit element IDs to check")] long[]? elementIds = null,
        [Description("Category name for query")] string? category = null,
        [Description(FiltersDescription)] string? filters = null,
        [Description("Target circuit ID to validate membership against (optional)")] long targetCircuitId = 0,
        [Description("Max elements (default 500)")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(filters, "filters", out var parsedFilters, out var filtersError))
            return FormatBridgeError(filtersError!);

        var args = new Dictionary<string, object?>
        {
            ["useSelection"] = useSelection,
            ["elementIds"] = elementIds ?? [],
            ["category"] = category ?? string.Empty,
            ["filters"] = parsedFilters,
            ["targetCircuitId"] = targetCircuitId,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_circuit_compatible_elements", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_create_electrical_circuit"),
     Description("Creates a new electrical circuit. Requires approval. Source: useSelection, elementIds, or category+filters. Optional: systemType (PowerCircuit/Data/FireAlarm/etc), panelElementId, panelName, wireTypeName. For a family with several electrical connectors (e.g. 2xRJ45), pass ONE element id plus connectorId to circuit a specific connector.")]
    public async Task<string> CreateElectricalCircuit(
        [Description("If true, use current Revit selection")] bool useSelection = false,
        [Description("Explicit element IDs to add")] long[]? elementIds = null,
        [Description("Category name for query")] string? category = null,
        [Description(FiltersDescription)] string? filters = null,
        [Description("Electrical system type (default PowerCircuit)")] string systemType = "PowerCircuit",
        [Description("Panel element ID (preferred over panelName)")] long panelElementId = 0,
        [Description("Panel name (fallback if panelElementId not provided)")] string? panelName = null,
        [Description("Wire type name to assign to the new circuit")] string? wireTypeName = null,
        [Description("Specific electrical connector id on a single element (for multi-connector families); 0 = let Revit choose")] int connectorId = 0,
        [Description("Max elements (default 500)")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(filters, "filters", out var parsedFilters, out var filtersError))
            return FormatBridgeError(filtersError!);

        var args = new Dictionary<string, object?>
        {
            ["useSelection"] = useSelection,
            ["elementIds"] = elementIds ?? [],
            ["category"] = category ?? string.Empty,
            ["filters"] = parsedFilters,
            ["systemType"] = systemType,
            ["panelElementId"] = panelElementId,
            ["panelName"] = panelName ?? string.Empty,
            ["wireTypeName"] = wireTypeName ?? string.Empty,
            ["connectorId"] = connectorId,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_create_electrical_circuit", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_preview_assign_data_devices_to_patch_panels", ReadOnly = true),
     Description("Read-only preview of bulk data-device → patch-panel circuit assignment: sorts data devices clockwise around the floor, applies per-type connector rules (default '1 x RJ45'=1, '2 x RJ45'=2), and plans one Data circuit per connector onto the given panels without exceeding each panel's 'Maximum Amount of Circuits'. Returns the full plan, per-panel utilization and validation report. Run before revit_assign_data_devices_to_patch_panels.")]
    public async Task<string> PreviewAssignDataDevicesToPatchPanels(
        [Description("Level name to collect Data Devices from (e.g. '10.korrus'); ignored when elementIds given")] string? levelName = null,
        [Description("Explicit data device element IDs (overrides levelName)")] long[]? elementIds = null,
        [Description("Target panel element IDs, in allocation order")] long[]? panelElementIds = null,
        [Description("Target panel names, in allocation order (e.g. ['FD10.1-01','FD10.1-02'])")] string[]? panelNames = null,
        [Description("Electrical system type (default Data)")] string systemType = "Data",
        [Description("Device route order (default ClockwisePerimeter)")] string routeMode = "ClockwisePerimeter",
        [Description("Route start corner: TopLeft|TopRight|BottomRight|BottomLeft (default TopLeft)")] string startCorner = "TopLeft",
        [Description("Override every panel's capacity; 0 = read each panel's 'Maximum Amount of Circuits' parameter")] int maxCircuitsPerPanel = 0,
        [Description("Keep all circuits of one device on the same panel (default true)")] bool keepDeviceConnectorsTogether = true,
        [Description("JSON array of {typeNameRegex, connectorsToUse}; default RJ45 rules")] string? connectorRules = null,
        [Description("Treat already-circuited connectors as satisfying the rule quota (default true; makes reruns idempotent)")] bool skipAlreadyCircuitedConnectors = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(connectorRules, "connectorRules", out var parsedRules, out var rulesError))
            return FormatBridgeError(rulesError!);

        var args = new Dictionary<string, object?>
        {
            ["levelName"] = levelName ?? string.Empty,
            ["elementIds"] = elementIds ?? [],
            ["panelElementIds"] = panelElementIds ?? [],
            ["panelNames"] = panelNames ?? [],
            ["systemType"] = systemType,
            ["routeMode"] = routeMode,
            ["startCorner"] = startCorner,
            ["maxCircuitsPerPanel"] = maxCircuitsPerPanel,
            ["keepDeviceConnectorsTogether"] = keepDeviceConnectorsTogether,
            ["connectorRules"] = parsedRules,
            ["skipAlreadyCircuitedConnectors"] = skipAlreadyCircuitedConnectors
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_preview_assign_data_devices_to_patch_panels", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_assign_data_devices_to_patch_panels"),
     Description("Executes the data-device → patch-panel assignment previewed by revit_preview_assign_data_devices_to_patch_panels (pass the same arguments — the plan is rebuilt and re-validated; reruns never duplicate existing circuits). dryRun=true (default) only reports; atomic=true (default) rolls back everything on any failure. Requires approval in Revit.")]
    public async Task<string> AssignDataDevicesToPatchPanels(
        [Description("Level name to collect Data Devices from (e.g. '10.korrus'); ignored when elementIds given")] string? levelName = null,
        [Description("Explicit data device element IDs (overrides levelName)")] long[]? elementIds = null,
        [Description("Target panel element IDs, in allocation order")] long[]? panelElementIds = null,
        [Description("Target panel names, in allocation order (e.g. ['FD10.1-01','FD10.1-02'])")] string[]? panelNames = null,
        [Description("Electrical system type (default Data)")] string systemType = "Data",
        [Description("Device route order (default ClockwisePerimeter)")] string routeMode = "ClockwisePerimeter",
        [Description("Route start corner: TopLeft|TopRight|BottomRight|BottomLeft (default TopLeft)")] string startCorner = "TopLeft",
        [Description("Override every panel's capacity; 0 = read each panel's 'Maximum Amount of Circuits' parameter")] int maxCircuitsPerPanel = 0,
        [Description("Keep all circuits of one device on the same panel (default true)")] bool keepDeviceConnectorsTogether = true,
        [Description("JSON array of {typeNameRegex, connectorsToUse}; default RJ45 rules")] string? connectorRules = null,
        [Description("Treat already-circuited connectors as satisfying the rule quota (default true; makes reruns idempotent)")] bool skipAlreadyCircuitedConnectors = true,
        [Description("If true, roll back the entire operation when any device fails (default true)")] bool atomic = true,
        [Description("If true (default), make no model changes — report what would happen")] bool dryRun = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(connectorRules, "connectorRules", out var parsedRules, out var rulesError))
            return FormatBridgeError(rulesError!);

        var args = new Dictionary<string, object?>
        {
            ["levelName"] = levelName ?? string.Empty,
            ["elementIds"] = elementIds ?? [],
            ["panelElementIds"] = panelElementIds ?? [],
            ["panelNames"] = panelNames ?? [],
            ["systemType"] = systemType,
            ["routeMode"] = routeMode,
            ["startCorner"] = startCorner,
            ["maxCircuitsPerPanel"] = maxCircuitsPerPanel,
            ["keepDeviceConnectorsTogether"] = keepDeviceConnectorsTogether,
            ["connectorRules"] = parsedRules,
            ["skipAlreadyCircuitedConnectors"] = skipAlreadyCircuitedConnectors,
            ["atomic"] = atomic,
            ["dryRun"] = dryRun
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_assign_data_devices_to_patch_panels", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_add_elements_to_circuit"),
     Description("Adds elements to an existing electrical circuit. Requires approval. Provide targetCircuitId and source: useSelection, elementIds, or category+filters.")]
    public async Task<string> AddElementsToCircuit(
        [Description("Target circuit element ID")] long targetCircuitId,
        [Description("If true, use current Revit selection")] bool useSelection = false,
        [Description("Explicit element IDs to add")] long[]? elementIds = null,
        [Description("Category name for query")] string? category = null,
        [Description(FiltersDescription)] string? filters = null,
        [Description("Max elements (default 500)")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(filters, "filters", out var parsedFilters, out var filtersError))
            return FormatBridgeError(filtersError!);

        var args = new Dictionary<string, object?>
        {
            ["targetCircuitId"] = targetCircuitId,
            ["useSelection"] = useSelection,
            ["elementIds"] = elementIds ?? [],
            ["category"] = category ?? string.Empty,
            ["filters"] = parsedFilters,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_add_elements_to_circuit", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_move_elements_between_circuits"),
     Description("Moves elements off the circuit(s) they are on and onto another existing circuit. Requires approval. Provide targetCircuitId and source: useSelection, elementIds, or category+filters. A source circuit left with no elements is removed by Revit (reported as a warning).")]
    public async Task<string> MoveElementsBetweenCircuits(
        [Description("Target circuit element ID")] long targetCircuitId,
        [Description("If true, use current Revit selection")] bool useSelection = false,
        [Description("Explicit element IDs to move")] long[]? elementIds = null,
        [Description("Category name for query")] string? category = null,
        [Description(FiltersDescription)] string? filters = null,
        [Description("Max elements (default 500)")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(filters, "filters", out var parsedFilters, out var filtersError))
            return FormatBridgeError(filtersError!);

        var args = new Dictionary<string, object?>
        {
            ["targetCircuitId"] = targetCircuitId,
            ["useSelection"] = useSelection,
            ["elementIds"] = elementIds ?? [],
            ["category"] = category ?? string.Empty,
            ["filters"] = parsedFilters,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_move_elements_between_circuits", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_reassign_circuit_panel"),
     Description("Reassigns an electrical circuit to another panel. Requires approval. Provide circuitId and targetPanelElementId (preferred) or targetPanelName.")]
    public async Task<string> ReassignCircuitPanel(
        [Description("Circuit element ID")] long circuitId,
        [Description("Target panel element ID (preferred)")] long targetPanelElementId = 0,
        [Description("Target panel name (fallback)")] string? targetPanelName = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["circuitId"] = circuitId,
            ["targetPanelElementId"] = targetPanelElementId,
            ["targetPanelName"] = targetPanelName ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_reassign_circuit_panel", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_change_circuit_cable_or_wire_type"),
     Description("Changes the cable/wire type of a circuit. Requires approval. Provide cableTypeName and/or wireTypeName. preferCableType=true tries cable type first and falls back to wire type if fallbackToWireType=true.")]
    public async Task<string> ChangeCircuitCableOrWireType(
        [Description("Circuit element ID")] long circuitId,
        [Description("Cable type name to assign (resolved as WireType)")] string? cableTypeName = null,
        [Description("Wire type name to assign")] string? wireTypeName = null,
        [Description("Try cable type first (default true)")] bool preferCableType = true,
        [Description("Fall back to wire type if cable type not found (default true)")] bool fallbackToWireType = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["circuitId"] = circuitId,
            ["cableTypeName"] = cableTypeName ?? string.Empty,
            ["wireTypeName"] = wireTypeName ?? string.Empty,
            ["preferCableType"] = preferCableType,
            ["fallbackToWireType"] = fallbackToWireType
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_change_circuit_cable_or_wire_type", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_set_circuit_path_mode"),
     Description(
         "Sets the path mode of electrical circuits to 'All Devices'. Skips circuits with a user-defined " +
         "custom path. Scope: useSelection=true (circuits containing selected elements), circuitIds (explicit list), " +
         "or all circuits in the document when neither is provided. Requires approval.")]
    public async Task<string> SetCircuitPathMode(
        [Description("Circuit element IDs to target (optional — omit for all circuits)")] long[]? circuitIds = null,
        [Description("Use current Revit selection to determine target circuits")] bool useSelection = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["circuitIds"] = circuitIds ?? [],
            ["useSelection"] = useSelection
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_set_circuit_path_mode", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_set_circuit_parameter"),
     Description(
         "Sets a parameter value on one or more electrical circuits. Handles ALL storage types including " +
         "ElementId (e.g. 'Cable Type' parameters that reference a wire/cable type element). " +
         "'value' accepts: a numeric element ID (as string) for ElementId params, or a literal string/number. " +
         "Requires approval. Transaction-wrapped. Returns per-circuit success/failure detail.")]
    public async Task<string> SetCircuitParameter(
        [Description("Element IDs of the target circuits")] long[] circuitIds,
        [Description("Parameter name to set (partial match supported)")] string parameterName,
        [Description(
            "Value to assign. For ElementId parameters: provide the numeric element ID (e.g. '2518789') " +
            "or the exact element name (e.g. 'XX_EN_IT_Cat6a'). For String/Integer/Double: provide the value directly.")]
        string value,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["circuitIds"] = circuitIds ?? [],
            ["parameterName"] = parameterName,
            ["value"] = value
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_set_circuit_parameter", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_find_uncircuited_elements", ReadOnly = true),
     Description("Finds elements in electrical/lighting/data/fire/security categories that have no electrical circuit assignment. Checks via MEPModel.ElectricalSystems. Accepts: categories (string[], default all electrical), useSelection (bool), filters (JSON array), returnParameters (string[]), limit (int, default 1000).")]
    public async Task<string> FindUncircuitedElements(
        [Description("Category names to scan (empty = all default electrical categories)")] string[]? categories = null,
        [Description("If true, check current Revit selection instead of categories")] bool useSelection = false,
        [Description(FiltersDescription)] string? filters = null,
        [Description("Parameter names to include in each result (partial match supported)")] string[]? returnParameters = null,
        [Description("Max uncircuited elements to return (default 1000)")] int limit = 1000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(filters, "filters", out var parsedFilters, out var filtersError))
            return FormatBridgeError(filtersError!);

        var args = new Dictionary<string, object?>
        {
            ["categories"] = categories ?? Array.Empty<string>(),
            ["useSelection"] = useSelection,
            ["filters"] = parsedFilters,
            ["returnParameters"] = returnParameters ?? Array.Empty<string>(),
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_find_uncircuited_elements", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_check_circuit_health", ReadOnly = true),
     Description("Central circuit QA tool. Configurable checks: MissingPanel, EmptyCircuitNumber, DuplicateCircuitNumbers, MissingCableType (no cable or wire type resolves; MissingWireType is the same check), MissingLoadName, NoConnectedElements. Filter by panelName or systemType. Returns issue details with circuit IDs.")]
    public async Task<string> CheckCircuitHealth(
        [Description("Optional panel name filter (partial match)")] string? panelName = null,
        [Description("Optional system type filter (e.g. PowerCircuit, Data, FireAlarm)")] string? systemType = null,
        [Description("Checks to run — default all: MissingPanel, EmptyCircuitNumber, DuplicateCircuitNumbers, MissingCableType, MissingLoadName, NoConnectedElements")] string[]? checks = null,
        [Description("Include connected elements for circuits with issues")] bool includeElements = true,
        [Description("Max circuits to check (default 5000)")] int limit = 5000,
        [Description(ReturnIssueReportDescription)] bool returnIssueReport = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? string.Empty,
            ["systemType"] = systemType ?? string.Empty,
            ["checks"] = checks ?? Array.Empty<string>(),
            ["includeElements"] = includeElements,
            ["limit"] = limit,
            ["returnIssueReport"] = returnIssueReport
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_check_circuit_health", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_export_panel_circuit_list_to_excel", ReadOnly = true),
     Description("Exports a panel-organized circuit report to .xlsx. Sheets: Summary, Panel Circuits, Circuit Elements (optional), Health Issues (optional). Returns file path. Columns: Panel, Circuit Number, Load Name, Circuit Id, System Type, Elements Count, Apparent Load, Voltage, Poles, Cable/Wire Type, Comments.")]
    public async Task<string> ExportPanelCircuitListToExcel(
        [Description("Optional panel name filter")] string? panelName = null,
        [Description("Optional system type filter")] string? systemType = null,
        [Description("Include Circuit Elements sheet (can be slow for large models)")] bool includeElements = true,
        [Description("Include Health Issues sheet")] bool includeHealthCheck = true,
        [Description("Output file name (default Panel_Circuit_List.xlsx), or a full path to choose the folder")] string fileName = "Panel_Circuit_List.xlsx",
        [Description("Max circuits to export (default 5000)")] int limit = 5000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? string.Empty,
            ["systemType"] = systemType ?? string.Empty,
            ["includeElements"] = includeElements,
            ["includeHealthCheck"] = includeHealthCheck,
            ["fileName"] = fileName,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_export_panel_circuit_list_to_excel", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_find_circuits_by_element_parameter", ReadOnly = true),
     Description("Finds electrical circuits that contain elements matching category and parameter filters. Example uses: find circuits in room 201, find circuits containing devices of type X, find circuits where ELENEA_Osasüsteem = ATS. Returns distinct circuits with matched element IDs.")]
    public async Task<string> FindCircuitsByElementParameter(
        [Description("Category name for element search (e.g. 'Electrical Fixtures', 'Fire Alarm Devices')")] string? elementCategory = null,
        [Description(FiltersDescription)] string? filters = null,
        [Description("Include matched element IDs in each circuit result")] bool includeElements = true,
        [Description("Max candidate elements to scan (default 500)")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseJsonArray(filters, "filters", out var parsedFilters, out var filtersError))
            return FormatBridgeError(filtersError!);

        var args = new Dictionary<string, object?>
        {
            ["elementCategory"] = elementCategory ?? string.Empty,
            ["filters"] = parsedFilters,
            ["includeElements"] = includeElements,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_find_circuits_by_element_parameter", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_trace_circuit", ReadOnly = true),
     Description("Traces an element or circuit back to its panel. From an element (elementId or useSelection=true): finds its circuit(s) and panel(s). From a circuit (circuitId): finds the panel and optionally connected elements. Returns circuit number, load name, wire type, apparent load, panel name, panel element ID.")]
    public async Task<string> TraceCircuit(
        [Description("Element ID to trace (0 = not used)")] long elementId = 0,
        [Description("Circuit element ID to trace directly (0 = not used)")] long circuitId = 0,
        [Description("If true, trace the currently selected element in Revit")] bool useSelection = false,
        [Description("Include connected elements in circuit trace result")] bool includeConnectedElements = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["elementId"] = elementId,
            ["circuitId"] = circuitId,
            ["useSelection"] = useSelection,
            // The add-in reads includeElements; the public name stays for existing callers (M4).
            ["includeElements"] = includeConnectedElements
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_trace_circuit", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_check_circuit_parameter_completeness", ReadOnly = true),
     Description("Checks required parameters on electrical circuit elements. Returns per-parameter fill rates and circuit IDs with empty values. requiredParameters defaults to [Circuit Number, Load Name, Cable Type].")]
    public async Task<string> CheckCircuitParameterCompleteness(
        [Description("Optional panel name filter")] string? panelName = null,
        [Description("Optional system type filter")] string? systemType = null,
        [Description("Parameter names to check (default: Circuit Number, Load Name, Cable Type)")] string[]? requiredParameters = null,
        [Description("Treat whitespace-only values as empty (default true)")] bool treatWhitespaceAsEmpty = true,
        [Description("Include circuit IDs in result (default true)")] bool includeCircuitIds = true,
        [Description("Max circuits to check (default 1000)")] int limit = 1000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? "",
            ["systemType"] = systemType ?? "",
            ["requiredParameters"] = requiredParameters ?? [],
            ["treatWhitespaceAsEmpty"] = treatWhitespaceAsEmpty,
            ["includeCircuitIds"] = includeCircuitIds,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_check_circuit_parameter_completeness", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_select_circuit_elements"),
     Description("Selects all elements connected to a circuit in the Revit UI. Changes only the selection, not the model; needs no approval.")]
    public async Task<string> SelectCircuitElements(
        [Description("Element ID of the circuit")] long circuitId,
        [Description("Replace current selection (default true)")] bool replaceSelection = true,
        [Description("Zoom to selection after selecting (default false)")] bool zoomToSelection = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["circuitId"] = circuitId,
            ["replaceSelection"] = replaceSelection,
            ["zoomToSelection"] = zoomToSelection
        };
        var result = await pipeClient.SendAsync("revit_select_circuit_elements", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_select_elements_by_panel"),
     Description("Selects every element connected to any circuit assigned to a panel, in one operation — the fast path for \"select all elements on panel X\" instead of calling revit_select_circuit_elements once per circuit. Requires panelName or panelElementId.")]
    public async Task<string> SelectElementsByPanel(
        [Description("Panel name (partial match; errors if ambiguous). Provide this or panelElementId.")] string? panelName = null,
        [Description("Panel element ID. Provide this or panelName.")] long panelElementId = 0,
        [Description("Optional system type filter, e.g. 'PowerCircuit'")] string? systemType = null,
        [Description("Replace current selection (default true)")] bool replaceSelection = true,
        [Description("Zoom to selection after selecting (default false)")] bool zoomToSelection = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? string.Empty,
            ["panelElementId"] = panelElementId,
            ["systemType"] = systemType ?? string.Empty,
            ["replaceSelection"] = replaceSelection,
            ["zoomToSelection"] = zoomToSelection
        };
        var result = await pipeClient.SendAsync("revit_select_elements_by_panel", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_select_uncircuited_elements"),
     Description("Selects elements not assigned to any electrical circuit in the Revit UI. Changes only the selection, not the model; needs no approval.")]
    public async Task<string> SelectUncircuitedElements(
        [Description("Categories to search (default: all electrical categories)")] string[]? categories = null,
        [Description(FiltersDescription)] string? filters = null,
        [Description("Replace current selection (default true)")] bool replaceSelection = true,
        [Description("Zoom to selection after selecting (default false)")] bool zoomToSelection = false,
        [Description("Max elements to select (default 500)")] int limit = 500,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["categories"] = categories ?? [],
            ["filters"] = filters ?? "[]",
            ["replaceSelection"] = replaceSelection,
            ["zoomToSelection"] = zoomToSelection,
            ["limit"] = limit
        };
        var result = await pipeClient.SendAsync("revit_select_uncircuited_elements", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_export_circuit_health_to_excel", ReadOnly = true),
     Description("Exports circuit QA health issues (missing panel, duplicate numbers, missing cable type, missing load name) to a formatted .xlsx file. Returns the file path.")]
    public async Task<string> ExportCircuitHealthToExcel(
        [Description("Optional panel name filter")] string? panelName = null,
        [Description("Optional system type filter")] string? systemType = null,
        [Description("Output file name (default Circuit_Health_Report.xlsx), or a full path to choose the folder")] string fileName = "Circuit_Health_Report.xlsx",
        [Description("Max circuits to check (default 5000)")] int limit = 5000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? "",
            ["systemType"] = systemType ?? "",
            ["fileName"] = fileName,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_export_circuit_health_to_excel", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_export_uncircuited_elements_to_excel", ReadOnly = true),
     Description("Exports elements not assigned to any electrical circuit to a formatted .xlsx file. Returns the file path.")]
    public async Task<string> ExportUncircuitedElementsToExcel(
        [Description("Categories to search (default: all electrical categories)")] string[]? categories = null,
        [Description(FiltersDescription)] string? filters = null,
        [Description("Additional parameters to include as columns")] string[]? returnParameters = null,
        [Description("Output file name (default Uncircuited_Elements.xlsx), or a full path to choose the folder")] string fileName = "Uncircuited_Elements.xlsx",
        [Description("Max elements to export (default 2000)")] int limit = 2000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["categories"] = categories ?? [],
            ["filters"] = filters ?? "[]",
            ["returnParameters"] = returnParameters ?? [],
            ["fileName"] = fileName,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_export_uncircuited_elements_to_excel", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_circuits_for_selected_elements", ReadOnly = true),
     Description("Returns all electrical circuits for the currently selected Revit elements, de-duplicated across multiple selected elements.")]
    public async Task<string> GetCircuitsForSelectedElements(
        [Description("Include connected elements in response (default true)")] bool includeElements = true,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["includeElements"] = includeElements };
        var result = await pipeClient.SendAsync("revit_get_circuits_for_selected_elements", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_find_elements_on_circuit", ReadOnly = true),
     Description("Lists all elements connected to a specific electrical circuit with category, family, type, level, and optional parameter values.")]
    public async Task<string> FindElementsOnCircuit(
        [Description("Element ID of the circuit")] long circuitId,
        [Description("Parameter names to include in results")] string[]? returnParameters = null,
        [Description("Max elements to return (default 500)")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["circuitId"] = circuitId,
            ["returnParameters"] = returnParameters ?? [],
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_find_elements_on_circuit", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_circuit_load_summary", ReadOnly = true),
     Description("Summarizes circuit apparent loads grouped by Panel, SystemType, CableType, or WireType.")]
    public async Task<string> GetCircuitLoadSummary(
        [Description("Grouping keys (default: [Panel, SystemType]). Valid: Panel, SystemType, CableType, WireType")] string[]? groupBy = null,
        [Description("Optional panel name filter")] string? panelName = null,
        [Description("Optional system type filter")] string? systemType = null,
        [Description("Include per-circuit details in each group (default false)")] bool includeCircuitDetails = false,
        [Description("Max circuits (default 5000)")] int limit = 5000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["groupBy"] = groupBy ?? [],
            ["panelName"] = panelName ?? "",
            ["systemType"] = systemType ?? "",
            ["includeCircuitDetails"] = includeCircuitDetails,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_circuit_load_summary", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_check_panel_utilization", ReadOnly = true),
     Description("Checks circuit count, total apparent load, and data quality issues per panel. If panelName is empty, checks all panels.")]
    public async Task<string> CheckPanelUtilization(
        [Description("Optional panel name filter (empty = all panels)")] string? panelName = null,
        [Description("Optional system type filter")] string? systemType = null,
        [Description("Include per-circuit details in response (default false)")] bool includeCircuitDetails = false,
        [Description("Max circuits (default 5000)")] int limit = 5000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? "",
            ["systemType"] = systemType ?? "",
            ["includeCircuitDetails"] = includeCircuitDetails,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_check_panel_utilization", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_preview_circuit_numbering", ReadOnly = true),
     Description("Previews renumbering proposals for panel circuits without modifying the model. Returns old/new circuit number pairs with willChange flag.")]
    public async Task<string> PreviewCircuitNumbering(
        [Description("Panel name (required)")] string panelName,
        [Description("Starting number (default 1)")] int startNumber = 1,
        [Description("Increment between numbers (default 1)")] int increment = 1,
        [Description("Optional system type filter")] string? systemType = null,
        [Description("Sort circuits by: CurrentCircuitNumber (default) or LoadName")] string sortBy = "CurrentCircuitNumber",
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName,
            ["startNumber"] = startNumber,
            ["increment"] = increment,
            ["systemType"] = systemType ?? "",
            ["sortBy"] = sortBy
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_preview_circuit_numbering", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_apply_circuit_numbering"),
     Description("Applies circuit number changes after preview. Requires approval. Runs inside a transaction.")]
    public async Task<string> ApplyCircuitNumbering(
        [Description("JSON array: [{\"circuitId\": 12345, \"newCircuitNumber\": \"5\"}, ...]")] string changes,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["changes"] = changes };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_apply_circuit_numbering", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_preview_circuit_load_names", ReadOnly = true),
     Description("Previews load name proposals for circuits without modifying the model. Uses a template with {ParameterName} placeholders resolved from connected element or circuit parameters.")]
    public async Task<string> PreviewCircuitLoadNames(
        [Description("Optional panel name filter")] string? panelName = null,
        [Description("Template string with {ParameterName} placeholders, e.g. '{Room Number} {Category}'")] string? template = null,
        [Description("Where placeholders are read: ConnectedElements (default: the first connected element, then the circuit; {Category}, {Family}, {Type} name the element) or CircuitParameters")] string source = "ConnectedElements",
        [Description("Optional system type filter")] string? systemType = null,
        [Description("Max circuits (default 500)")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? "",
            ["template"] = template ?? "",
            ["source"] = source,
            ["systemType"] = systemType ?? "",
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_preview_circuit_load_names", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_apply_circuit_load_names"),
     Description("Applies load name changes to circuits after preview. Requires approval. Runs inside a transaction.")]
    public async Task<string> ApplyCircuitLoadNames(
        [Description("JSON array: [{\"circuitId\": 12345, \"newLoadName\": \"201 Sockets\"}, ...]")] string changes,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["changes"] = changes };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_apply_circuit_load_names", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_set_circuit_parameters_bulk"),
     Description("Sets multiple parameters on multiple circuits in a single transaction. Requires approval. Supports String, Integer, Double, and ElementId storage types.")]
    public async Task<string> SetCircuitParametersBulk(
        [Description("Circuit element IDs to target (optional — provide panelName if omitted)")] long[]? circuitIds = null,
        [Description("Panel name to target all circuits on a panel (used when circuitIds is empty)")] string? panelName = null,
        [Description("JSON array: [{\"parameterName\": \"Comments\", \"value\": \"Checked\"}, ...]")] string parameters = "[]",
        [Description("Max circuits when using panelName (default 1000)")] int limit = 1000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["circuitIds"] = circuitIds ?? [],
            ["panelName"] = panelName ?? "",
            ["parameters"] = parameters,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_set_circuit_parameters_bulk", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Electrical Dashboard (Group A) ────────────────────────────────────────

    [McpServerTool(Name = "revit_get_electrical_dashboard_summary", ReadOnly = true),
     Description("Returns a compact model-wide electrical QA summary: panel/circuit counts, issue breakdown, top problem panels, system type summary, load summary. Accepts: includePanels (bool), includeSystemTypes (bool), includeTopIssues (bool), includeUncircuitedSummary (bool — slower), includeLoadSummary (bool), limit (int).")]
    public async Task<string> GetElectricalDashboardSummary(
        [Description("Include top-issue panels in response (default true)")] bool includePanels = true,
        [Description("Include system type breakdown (default true)")] bool includeSystemTypes = true,
        [Description("Include top-issue breakdown (default true)")] bool includeTopIssues = true,
        [Description("Include uncircuited element summary (slower, default true)")] bool includeUncircuitedSummary = true,
        [Description("Include load summary (default true)")] bool includeLoadSummary = true,
        [Description("Max circuits to process (default 5000)")] int limit = 5000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["includePanels"] = includePanels,
            ["includeSystemTypes"] = includeSystemTypes,
            ["includeTopIssues"] = includeTopIssues,
            ["includeUncircuitedSummary"] = includeUncircuitedSummary,
            ["includeLoadSummary"] = includeLoadSummary,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_electrical_dashboard_summary", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_panel_issue_summary", ReadOnly = true),
     Description("Returns electrical QA data grouped by panel: circuit count, issue counts per type, total load. Accepts: panelName (optional partial filter), includeCircuitDetails (bool), includeIssueDetails (bool), limit (int).")]
    public async Task<string> GetPanelIssueSummary(
        [Description("Optional panel name filter (partial match)")] string? panelName = null,
        [Description("Include per-circuit details (default false)")] bool includeCircuitDetails = false,
        [Description("Include issue details (default true)")] bool includeIssueDetails = true,
        [Description("Max circuits to process (default 5000)")] int limit = 5000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? string.Empty,
            ["includeCircuitDetails"] = includeCircuitDetails,
            ["includeIssueDetails"] = includeIssueDetails,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_panel_issue_summary", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_export_electrical_dashboard_to_excel", ReadOnly = true),
     Description("Exports the electrical dashboard summary to an .xlsx file (sheets: Summary, Issue Breakdown, Panel Summary, System Type Summary). Accepts: fileName, includePanelSummary (bool), includeIssueDetails (bool), includeSystemTypeSummary (bool), limit (int).")]
    public async Task<string> ExportElectricalDashboardToExcel(
        [Description("Output file name (default Electrical_Dashboard_Summary.xlsx), or a full path to choose the folder")] string fileName = "Electrical_Dashboard_Summary.xlsx",
        [Description("Include panel summary sheet (default true)")] bool includePanelSummary = true,
        [Description("Include issue details sheet (default true)")] bool includeIssueDetails = true,
        [Description("Include system type summary sheet (default true)")] bool includeSystemTypeSummary = true,
        [Description("Max circuits to process (default 5000)")] int limit = 5000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["fileName"] = fileName,
            ["includePanelSummary"] = includePanelSummary,
            ["includeIssueDetails"] = includeIssueDetails,
            ["includeSystemTypeSummary"] = includeSystemTypeSummary,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_export_electrical_dashboard_to_excel", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Voltage-Drop Preparation (Group B) ───────────────────────────────────

    [McpServerTool(Name = "revit_get_circuit_route_assumptions", ReadOnly = true),
     Description("Returns the data that would be used to estimate a circuit's length: panel and element model locations (meters), and an assumptions/warnings list. Does not estimate length. Accepts: circuitId (required), includeConnectedElements (bool), includeLocations (bool).")]
    public async Task<string> GetCircuitRouteAssumptions(
        [Description("Circuit element ID (required)")] long circuitId,
        [Description("Include connected elements in response (default true)")] bool includeConnectedElements = true,
        [Description("Include element location data (default true)")] bool includeLocations = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["circuitId"] = circuitId,
            ["includeConnectedElements"] = includeConnectedElements,
            ["includeLocations"] = includeLocations
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_circuit_route_assumptions", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_estimate_circuit_length", ReadOnly = true),
     Description("Estimates cable length(s) by computing panel-to-element distances. Results are PRELIMINARY. Single circuit: pass circuitId (>0) — returns detail, supports includeElementBreakdown. Batch: omit circuitId and filter by panelName/systemType/circuitIds — returns one row per circuit. method: StraightLineMax, StraightLineSum, ManhattanMax (default), ManhattanSum, NearestNeighborPath.")]
    public async Task<string> EstimateCircuitLength(
        [Description("Single mode: circuit element ID (>0). Omit/0 for batch mode.")] long circuitId = 0,
        [Description("Length estimation method (default ManhattanMax)")] string method = "ManhattanMax",
        [Description("Multiplier to account for routing overhead (default 1.25)")] double routingMultiplier = 1.25,
        [Description("Single mode only: include per-element distance breakdown")] bool includeElementBreakdown = false,
        [Description("Batch mode: panel name filter")] string? panelName = null,
        [Description("Batch mode: system type filter")] string? systemType = null,
        [Description("Batch mode: explicit circuit element IDs")] long[]? circuitIds = null,
        [Description("Batch mode: max circuits (default 1000)")] int limit = 1000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        if (circuitId > 0)
        {
            var singleArgs = new Dictionary<string, object?>
            {
                ["circuitId"] = circuitId,
                ["method"] = method,
                ["routingMultiplier"] = routingMultiplier,
                ["includeElementBreakdown"] = includeElementBreakdown
            };
            singleArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_estimate_circuit_length", singleArgs, cancellationToken));
        }
        var batchArgs = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? string.Empty,
            ["systemType"] = systemType ?? string.Empty,
            ["circuitIds"] = circuitIds ?? [],
            ["method"] = method,
            ["routingMultiplier"] = routingMultiplier,
            ["limit"] = limit
        };
        batchArgs["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_estimate_circuit_lengths", batchArgs, cancellationToken));
    }

    [McpServerTool(Name = "revit_export_voltage_drop_input_to_excel", ReadOnly = true),
     Description("Exports circuit data and estimated lengths for manual voltage-drop calculations to .xlsx (sheets: Summary, Voltage Drop Input, Circuit Elements, Assumptions, Failures). Results are PRELIMINARY. Accepts: circuitIds (long[], optional — overrides other filters), panelName, systemType, method, routingMultiplier (double), fileName, limit.")]
    public async Task<string> ExportVoltageDropInputToExcel(
        [Description("Circuit element IDs to export (optional — when provided, panelName/systemType are ignored)")] long[]? circuitIds = null,
        [Description("Optional panel name filter (used when circuitIds is empty)")] string? panelName = null,
        [Description("Optional system type filter (used when circuitIds is empty)")] string? systemType = null,
        [Description("Length method (default ManhattanMax)")] string method = "ManhattanMax",
        [Description("Routing multiplier (default 1.25)")] double routingMultiplier = 1.25,
        [Description("Output file name (default Voltage_Drop_Input.xlsx), or a full path to choose the folder")] string fileName = "Voltage_Drop_Input.xlsx",
        [Description("Max circuits (default 1000)")] int limit = 1000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["circuitIds"] = circuitIds ?? [],
            ["panelName"] = panelName ?? string.Empty,
            ["systemType"] = systemType ?? string.Empty,
            ["method"] = method,
            ["routingMultiplier"] = routingMultiplier,
            ["fileName"] = fileName,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_export_voltage_drop_input_to_excel", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_voltage_drop_precheck", ReadOnly = true),
     Description("Reports whether circuits have enough data for voltage-drop calculation. Checks voltage, load, cable type, wire type, and location data. Does not calculate voltage drop. Accepts: circuitIds (long[], preferred for bulk) or circuitId (single long), requireCableType (bool), requireVoltage (bool), requireLoad (bool), requireLength (bool). Returns single result for one circuit, array summary for multiple.")]
    public async Task<string> GetVoltageDropPrecheck(
        [Description("Circuit element IDs (preferred — accepts one or more)")] long[]? circuitIds = null,
        [Description("Single circuit element ID (backward-compatible alternative to circuitIds)")] long circuitId = 0,
        [Description("Require cable type (default true)")] bool requireCableType = true,
        [Description("Require voltage (default true)")] bool requireVoltage = true,
        [Description("Require load (default true)")] bool requireLoad = true,
        [Description("Require estimable length (default true)")] bool requireLength = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["circuitIds"] = circuitIds ?? [],
            ["circuitId"] = circuitId,
            ["requireCableType"] = requireCableType,
            ["requireVoltage"] = requireVoltage,
            ["requireLoad"] = requireLoad,
            ["requireLength"] = requireLength
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_voltage_drop_precheck", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Fire Alarm / ATS Preset (Group C) ────────────────────────────────────

    [McpServerTool(Name = "revit_run_fire_alarm_circuit_preset", ReadOnly = true),
     Description("Runs the Fire Alarm Devices circuit preset: collects OST_FireAlarmDevices, groups by Ahela nr. (or custom loop parameter), resolves Seadme Nr. and device type, finds connected circuits, and classifies each loop (AddressableLoop, ConventionalSounderLine, ModuleLoop, Unknown). Accepts: panelName, loopParameterName (default 'Ahela nr.'), deviceNumberParameterName (default 'Seadme Nr.'), deviceTypeParameterName (default 'ELENEA_Nimetus'), descriptionParameterName, includeDeviceList (bool), includeCircuitInfo (bool), allowDeviceNumberXXX (bool), limit.")]
    public async Task<string> RunFireAlarmCircuitPreset(
        [Description("Optional panel name filter")] string? panelName = null,
        [Description("Loop/line parameter name (default 'Ahela nr.')")] string loopParameterName = "Ahela nr.",
        [Description("Device number parameter name (default 'Seadme Nr.')")] string deviceNumberParameterName = "Seadme Nr.",
        [Description("Device type parameter name (default 'ELENEA_Nimetus')")] string deviceTypeParameterName = "ELENEA_Nimetus",
        [Description("Description parameter name (default 'Description')")] string descriptionParameterName = "Description",
        [Description("Include device list in response (default true)")] bool includeDeviceList = true,
        [Description("Include circuit info per loop (default true)")] bool includeCircuitInfo = true,
        [Description("Allow device numbers matching 'xxx' prefix (default true)")] bool allowDeviceNumberXXX = true,
        [Description("Max devices to process (default 5000)")] int limit = 5000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? string.Empty,
            ["loopParameterName"] = loopParameterName,
            ["deviceNumberParameterName"] = deviceNumberParameterName,
            ["deviceTypeParameterName"] = deviceTypeParameterName,
            ["descriptionParameterName"] = descriptionParameterName,
            ["includeDeviceList"] = includeDeviceList,
            ["includeCircuitInfo"] = includeCircuitInfo,
            ["allowDeviceNumberXXX"] = allowDeviceNumberXXX,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_run_fire_alarm_circuit_preset", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_export_fire_alarm_circuit_preset_to_excel", ReadOnly = true),
     Description("Exports fire alarm circuit preset results to .xlsx (sheets: Summary, Loop Summary, Device List, Circuit Info, Voltage Drop Input, Warnings). Accepts: panelName, loopParameterName, deviceTypeParameterName, includeVoltageDropInput (bool), sounderCurrentMilliAmps (double), fallbackResistanceOhmPerMeter (double), fileName, limit.")]
    public async Task<string> ExportFireAlarmCircuitPresetToExcel(
        [Description("Optional panel name filter")] string? panelName = null,
        [Description("Loop parameter name (default 'Ahela nr.')")] string loopParameterName = "Ahela nr.",
        [Description("Device type parameter name (default 'ELENEA_Nimetus')")] string deviceTypeParameterName = "ELENEA_Nimetus",
        [Description("Include voltage drop input sheet (default true)")] bool includeVoltageDropInput = true,
        [Description("Sounder current per device in mA (default 50)")] double sounderCurrentMilliAmps = 50.0,
        [Description("Fallback resistance Ω/m if no profile matches (default 0.035)")] double fallbackResistanceOhmPerMeter = 0.035,
        [Description("Output file name (default FireAlarm_Circuit_Preset.xlsx), or a full path to choose the folder")] string fileName = "FireAlarm_Circuit_Preset.xlsx",
        [Description("Max devices (default 5000)")] int limit = 5000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? string.Empty,
            ["loopParameterName"] = loopParameterName,
            ["deviceTypeParameterName"] = deviceTypeParameterName,
            ["includeVoltageDropInput"] = includeVoltageDropInput,
            ["sounderCurrentMilliAmps"] = sounderCurrentMilliAmps,
            ["fallbackResistanceOhmPerMeter"] = fallbackResistanceOhmPerMeter,
            ["fileName"] = fileName,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_export_fire_alarm_circuit_preset_to_excel", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_fire_alarm_visualization_data", ReadOnly = true),
     Description("Returns structured fire alarm data for diagram/spatial visualization, grouped by Ahela nr. Each loop contains device list with element IDs, levels, device types, and model coordinates. Accepts: panelName, loopParameterName (default 'Ahela nr.'), deviceTypeParameterName, limit.")]
    public async Task<string> GetFireAlarmVisualizationData(
        [Description("Optional panel name filter")] string? panelName = null,
        [Description("Loop parameter name (default 'Ahela nr.')")] string loopParameterName = "Ahela nr.",
        [Description("Device type parameter name (default 'ELENEA_Nimetus')")] string deviceTypeParameterName = "ELENEA_Nimetus",
        [Description("Max devices (default 5000)")] int limit = 5000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? string.Empty,
            ["loopParameterName"] = loopParameterName,
            ["deviceTypeParameterName"] = deviceTypeParameterName,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_fire_alarm_visualization_data", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_fire_alarm_voltage_drop_summary", ReadOnly = true),
     Description("Returns preliminary voltage-drop (sounder lines) or loop resistance (addressable loops) estimates for fire alarm circuits. Uses cable resistance profiles or fallback. Accepts: panelName, loopParameterName, deviceTypeParameterName, sounderCurrentMilliAmps (default 50), sounderSupplyVoltage (default 24), minimumSounderVoltage (default 18), addressableLoopMaxResistanceOhm (default 120), fallbackResistanceOhmPerMeter (default 0.035), limit.")]
    public async Task<string> GetFireAlarmVoltageDropSummary(
        [Description("Optional panel name filter")] string? panelName = null,
        [Description("Loop parameter name (default 'Ahela nr.')")] string loopParameterName = "Ahela nr.",
        [Description("Device type parameter name (default 'ELENEA_Nimetus')")] string deviceTypeParameterName = "ELENEA_Nimetus",
        [Description("Sounder current per device in mA (default 50)")] double sounderCurrentMilliAmps = 50.0,
        [Description("Supply voltage to sounder line V (default 24)")] double sounderSupplyVoltage = 24.0,
        [Description("Minimum required voltage at last sounder V (default 18)")] double minimumSounderVoltage = 18.0,
        [Description("Addressable loop max resistance Ω (default 120)")] double addressableLoopMaxResistanceOhm = 120.0,
        [Description("Fallback resistance Ω/m if no cable profile matches (default 0.035)")] double fallbackResistanceOhmPerMeter = 0.035,
        [Description("Max devices (default 5000)")] int limit = 5000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panelName"] = panelName ?? string.Empty,
            ["loopParameterName"] = loopParameterName,
            ["deviceTypeParameterName"] = deviceTypeParameterName,
            ["sounderCurrentMilliAmps"] = sounderCurrentMilliAmps,
            ["sounderSupplyVoltage"] = sounderSupplyVoltage,
            ["minimumSounderVoltage"] = minimumSounderVoltage,
            ["addressableLoopMaxResistanceOhm"] = addressableLoopMaxResistanceOhm,
            ["fallbackResistanceOhmPerMeter"] = fallbackResistanceOhmPerMeter,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_fire_alarm_voltage_drop_summary", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_list_cable_resistance_profiles", ReadOnly = true),
     Description("Lists all configured cable resistance profiles from %AppData%\\RKTools\\RevitMCP\\electrical-cable-profiles.json. Returns profile name, description, and resistance Ω/m. Default profiles are created on first use.")]
    public async Task<string> ListCableResistanceProfiles(CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("revit_list_cable_resistance_profiles", [], cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_matching_cable_resistance_profile", ReadOnly = true),
     Description("Returns the cable resistance profile that matches the given cable type name (case-insensitive Contains match), or indicates no match. Accepts: cableTypeName (required).")]
    public async Task<string> GetMatchingCableResistanceProfile(
        [Description("Cable type name to look up")] string cableTypeName,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["cableTypeName"] = cableTypeName };
        var result = await pipeClient.SendAsync("revit_get_matching_cable_resistance_profile", args, cancellationToken);
        return FormatResult(result);
    }

    // ── View / Sheet / Documentation — Phase 1 Discovery ────────────────────

    [McpServerTool(Name = "revit_get_titleblock_values", ReadOnly = true),
     Description("Reads the title block values of sheets and checks them: the title block family and type, the sheet's and the title block instance's parameter values, the real size in mm and the matching ISO size (A4...A0 and extended formats like A3x3). Warnings (also in findings with a code): the written format does not match the real size, dates or versions differ between the sheets. The format, date and version parameters are found by common English and Estonian names, or named explicitly. The Revit API does not say which parameter a label shows or how wide it is, so text overflow is not checked: use revit_export_view_image and revit_check_annotation_overlaps. Write with revit_set_parameters_bulk entity=sheets includeTitleBlockInstance=true.")]
    public async Task<string> GetTitleBlockValues(
        [Description("Sheet element IDs")] long[]? sheetIds = null,
        [Description("Sheet numbers")] string[]? sheetNumbers = null,
        [Description("Name of the parameter holding the written format, when it is not a common one")] string? formatParameter = null,
        [Description("Name of the parameter holding the date, when it is not a common one")] string? dateParameter = null,
        [Description("Name of the parameter holding the version, when it is not a common one")] string? versionParameter = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["sheetIds"] = sheetIds ?? [],
            ["sheetNumbers"] = sheetNumbers ?? [],
            ["formatParameter"] = formatParameter ?? string.Empty,
            ["dateParameter"] = dateParameter ?? string.Empty,
            ["versionParameter"] = versionParameter ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_get_titleblock_values", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_list_titleblocks", ReadOnly = true),
     Description("Lists all title block family symbols loaded in the active document. Returns familySymbolId, familyName, typeName, isInUse. Use familySymbolId when creating sheets.")]
    public async Task<string> ListTitleBlocks(
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("revit_list_titleblocks", new Dictionary<string, object?> { ["document"] = document ?? string.Empty }, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_list_view_templates", ReadOnly = true),
     Description("Lists all view templates in the active document. Optional: viewType (string e.g. \"FloorPlan\"). Returns elementId, name, viewType, assignedViewCount.")]
    public async Task<string> ListViewTemplates(
        [Description("Filter by view type (e.g. FloorPlan, Section, Elevation)")] string? viewType = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["viewType"] = viewType ?? "" };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_list_view_templates", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_list_revisions", ReadOnly = true),
     Description("Lists all revisions defined in the active document. Returns elementId, sequenceNumber, revisionDate, description, issuedBy, issuedTo, revisionNumber, visibility, numbering.")]
    public async Task<string> ListRevisions(
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("revit_list_revisions", new Dictionary<string, object?> { ["document"] = document ?? string.Empty }, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_sheet_viewports", ReadOnly = true),
     Description("Returns detailed viewport information for one or more sheets. Provide sheetIds (long[]) or sheetNumbers (string[]). Returns viewportId, viewId, viewName, viewType, sheetPosition, detailNumber per viewport.")]
    public async Task<string> GetSheetViewports(
        [Description("Element IDs of target sheets")] long[]? sheetIds = null,
        [Description("Sheet numbers of target sheets (e.g. [\"E-01\", \"E-02\"])")] string[]? sheetNumbers = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["sheetIds"] = sheetIds ?? [], ["sheetNumbers"] = sheetNumbers ?? [] };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_sheet_viewports", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_find_unplaced_views", ReadOnly = true),
     Description("Finds views not placed on any sheet. Optional: viewTypes (string[]), nameFilter (string), includeTemplates (bool), limit (int).")]
    public async Task<string> FindUnplacedViews(
        [Description("Filter by view types (e.g. [\"FloorPlan\",\"Section\"])")] string[]? viewTypes = null,
        [Description("Filter by name substring")] string? nameFilter = null,
        [Description("Include view templates (default false)")] bool includeTemplates = false,
        [Description("Max results (0 = all)")] int limit = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["viewTypes"] = viewTypes ?? [],
            ["nameFilter"] = nameFilter ?? "",
            ["includeTemplates"] = includeTemplates,
            ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_find_unplaced_views", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_view_sheet_summary", ReadOnly = true),
     Description("Returns a high-level summary: total sheets/views, placed vs unplaced, template coverage, title block coverage.")]
    public async Task<string> GetViewSheetSummary(
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("revit_get_view_sheet_summary", new Dictionary<string, object?> { ["document"] = document ?? string.Empty }, cancellationToken);
        return FormatResult(result);
    }

    // ── View / Sheet / Documentation — Phase 2 Preview ───────────────────────

    [McpServerTool(Name = "revit_preview_place_views_on_sheets", ReadOnly = true),
     Description("Previews which views would be placed on which sheets WITHOUT making changes. Required: viewIds. Optional: sheetIds, allSheets, matchMode (ExactName|Contains|Fuzzy|SheetNumberPrefix|SheetNumberSuffix|CustomParameter), fuzzyThreshold, customParamName, skipAlreadyPlaced; placement xMm/yMm, viewportType, alignTo/alignBy (resolved and echoed as placement).")]
    public async Task<string> PreviewPlaceViewsOnSheets(
        [Description("View element IDs to place")] long[] viewIds,
        [Description("Target sheet IDs (omit or use allSheets=true for all sheets)")] long[]? sheetIds = null,
        [Description("Match against all sheets in document")] bool allSheets = true,
        [Description("Match mode: ExactName|Contains|Fuzzy|SheetNumberPrefix|SheetNumberSuffix|CustomParameter")] string matchMode = "Contains",
        [Description("Fuzzy similarity threshold 0-1 (default 0.6)")] double fuzzyThreshold = 0.6,
        [Description("Parameter name for CustomParameter match mode")] string? customParamName = null,
        [Description("Skip views already placed on sheets (default true)")] bool skipAlreadyPlaced = true,
        [Description(PlacementXDescription)] double? xMm = null,
        [Description(PlacementYDescription)] double? yMm = null,
        [Description(PlacementTypeDescription)] string? viewportType = null,
        [Description(PlacementAlignToDescription)] long? alignTo = null,
        [Description(PlacementAlignByDescription)] string? alignBy = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["viewIds"] = viewIds,
            ["sheetIds"] = sheetIds ?? [],
            ["allSheets"] = allSheets,
            ["matchMode"] = matchMode,
            ["fuzzyThreshold"] = fuzzyThreshold,
            ["customParamName"] = customParamName ?? "",
            ["skipAlreadyPlaced"] = skipAlreadyPlaced
        };
        AddViewportPlacement(args, xMm, yMm, viewportType, alignTo, alignBy);
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_preview_place_views_on_sheets", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_preview_duplicate", ReadOnly = true),
     Description("Previews view/sheet/family-type duplication WITHOUT changes. entity=sheets: sourceSheetIds or sourceSheetNumbers; newNumberSuffix (default _COPY), newNameSuffix (default ' - Copy'), keepTitleBlock, copyParameters. entity=views: viewIds; duplicateOption (Duplicate|DuplicateWithDetailing|AsDependent), nameSuffix, namePrefix. entity=familyTypes: typeIds (or familyName/typeName); newTypeNames, variants, parameterOverrides, numberOfCopies, nameSuffix, namePrefix.")]
    public async Task<string> PreviewDuplicate(
        [Description("What to duplicate: views | sheets | familyTypes")] string entity,
        [Description("sheets only: source sheet element IDs")] long[]? sourceSheetIds = null,
        [Description("sheets only: source sheet numbers")] string[]? sourceSheetNumbers = null,
        [Description("sheets only: suffix for new sheet number (default _COPY)")] string newNumberSuffix = "_COPY",
        [Description("sheets only: suffix for new sheet name (default ' - Copy')")] string newNameSuffix = " - Copy",
        [Description("sheets only: keep same title block (default true)")] bool keepTitleBlock = true,
        [Description("sheets/views only: copy instance parameters (default true)")] bool copyParameters = true,
        [Description("sheets only: EmptySheet (default) | WithSheetDetailing | WithViews")] string duplicateMode = "EmptySheet",
        [Description("sheets only: keep legends on the copies (default false)")] bool keepLegends = false,
        [Description("sheets only: keep schedules on the copies (default false)")] bool keepSchedules = false,
        [Description("sheets only: copy revisions (default false)")] bool copyRevisions = false,
        [Description("sheets only: copy title block parameters (default: copyParameters)")] bool? copyTitleBlockParameters = null,
        [Description("views only: view element IDs to duplicate")] long[]? viewIds = null,
        [Description("views, and the views of sheets with duplicateMode=WithViews: Duplicate|DuplicateWithDetailing|AsDependent")] string duplicateOption = "DuplicateWithDetailing",
        [Description("views/familyTypes only: suffix for the new name (default ' - Copy'); supports {index}")] string nameSuffix = " - Copy",
        [Description("views/familyTypes only: prefix for the new name; supports {index}")] string namePrefix = "",
        [Description("familyTypes only: source type element IDs (see revit_list_family_types)")] long[]? typeIds = null,
        [Description("familyTypes only: family name when typeIds is omitted")] string? familyName = null,
        [Description("familyTypes only: type name when typeIds is omitted")] string? typeName = null,
        [Description("copies per source (1-50, default 1)")] int numberOfCopies = 1,
        [Description("familyTypes only: one explicit name per source type")] string[]? newTypeNames = null,
        [Description("familyTypes only: [{name, parameters}] — one copy per entry, single source type")] object[]? variants = null,
        [Description("views/familyTypes only: parameter name-to-value object applied to every copy; numbers in project units")] object? parameterOverrides = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var e = entity?.Trim().ToLowerInvariant();
        if (e == "sheets")
        {
            var sheetArgs = BuildSheetDuplicateArgs(
                sourceSheetIds, sourceSheetNumbers, newNumberSuffix, newNameSuffix, keepTitleBlock, copyParameters,
                numberOfCopies, duplicateMode, duplicateOption, keepLegends, keepSchedules, copyRevisions, copyTitleBlockParameters);
            sheetArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_preview_duplicate_sheets", sheetArgs, cancellationToken));
        }
        if (e == "views")
        {
            if (viewIds == null || viewIds.Length == 0)
                return FormatBridgeError("entity=views requires viewIds.");
            var viewArgs = new Dictionary<string, object?>
            {
                ["viewIds"] = viewIds,
                ["numberOfCopies"] = numberOfCopies,
                ["duplicateOption"] = duplicateOption,
                ["nameSuffix"] = nameSuffix,
                ["namePrefix"] = namePrefix,
                ["copyParameters"] = copyParameters,
                ["parameterOverrides"] = ToJToken(parameterOverrides)
            };
            viewArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_preview_duplicate_views", viewArgs, cancellationToken));
        }
        if (e == "familytypes")
        {
            var familyTypeArgs = BuildFamilyTypeDuplicateArgs(
                typeIds, familyName, typeName, numberOfCopies, nameSuffix, namePrefix,
                newTypeNames, variants, parameterOverrides);
            familyTypeArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync(
                "revit_preview_duplicate_family_types", familyTypeArgs, cancellationToken));
        }
        return FormatBridgeError($"Invalid entity '{entity}'. Expected: views, sheets or familyTypes.");
    }

    [McpServerTool(Name = "revit_preview_create_sheets_from_table", ReadOnly = true),
     Description("Previews sheet creation from a table WITHOUT changes. Required: rows (array of {sheetNumber, sheetName, ...params}), titleBlockId (use revit_list_titleblocks). Returns valid, conflict, issues per row.")]
    public async Task<string> PreviewCreateSheetsFromTable(
        [Description("Array of row objects, each with sheetNumber, sheetName, and optional parameter key-values")] object[] rows,
        [Description("Title block family symbol element ID")] long titleBlockId,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["rows"] = ToJToken(rows), ["titleBlockId"] = titleBlockId };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_preview_create_sheets_from_table", args, cancellationToken);
        return FormatResult(result);
    }

    private const string FamilyIdsRenameDescription =
        "families only: loadable family IDs (a family type or instance ID picks its family)";

    private const string FamilyCategoryRenameDescription =
        "families only: category name of the families, e.g. 'Lighting Fixtures'";

    [McpServerTool(Name = "revit_preview_rename", ReadOnly = true),
     Description("Previews view/sheet/family renames WITHOUT changes. mode=FindReplace|PrefixSuffix|Template|RegexFindReplace (params: find/replace, prefix/suffix, template with {Name}). entity=views: viewIds/viewTypes/nameFilter. entity=sheets: sheetIds/nameFilter/numberFilter + target (Name|Number|Both). entity=families: familyIds/familyCategory/nameFilter (loadable families; a type or instance id picks its family). target=Parameter with parameterName renames a parameter value instead (views and sheets).")]
    public async Task<string> PreviewRename(
        [Description("What to rename: views | sheets | families")] string entity,
        [Description("Rename mode: FindReplace|PrefixSuffix|Template|RegexFindReplace")] string mode,
        [Description("views only: view element IDs")] long[]? viewIds = null,
        [Description("views only: filter by view types")] string[]? viewTypes = null,
        [Description("sheets only: sheet element IDs")] long[]? sheetIds = null,
        [Description(FamilyIdsRenameDescription)] long[]? familyIds = null,
        [Description(FamilyCategoryRenameDescription)] string? familyCategory = null,
        [Description("Field to change: Name (default), Number or Both (sheets), or Parameter (views and sheets, with parameterName)")] string target = "Name",
        [Description("target=Parameter: the writable text parameter to rename")] string? parameterName = null,
        [Description("sheets only: filter by number substring")] string? numberFilter = null,
        [Description("Filter by name substring")] string? nameFilter = null,
        [Description("Text to find (FindReplace/Regex modes)")] string? find = null,
        [Description("Replacement text")] string? replace = null,
        [Description("Prefix to add (PrefixSuffix mode)")] string? prefix = null,
        [Description("Suffix to add (PrefixSuffix mode)")] string? suffix = null,
        [Description("Template pattern using {Name} (Template mode)")] string? template = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var e = entity?.Trim().ToLowerInvariant();
        if (e == "views")
        {
            var viewArgs = new Dictionary<string, object?>
            {
                ["mode"] = mode, ["target"] = target, ["parameterName"] = parameterName ?? "",
                ["viewIds"] = viewIds ?? [], ["viewTypes"] = viewTypes ?? [],
                ["nameFilter"] = nameFilter ?? "", ["find"] = find ?? "", ["replace"] = replace ?? "",
                ["prefix"] = prefix ?? "", ["suffix"] = suffix ?? "", ["template"] = template ?? ""
            };
            viewArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_preview_rename_views", viewArgs, cancellationToken));
        }
        if (e == "sheets")
        {
            var sheetArgs = new Dictionary<string, object?>
            {
                ["mode"] = mode, ["target"] = target, ["parameterName"] = parameterName ?? "", ["sheetIds"] = sheetIds ?? [],
                ["nameFilter"] = nameFilter ?? "", ["numberFilter"] = numberFilter ?? "",
                ["find"] = find ?? "", ["replace"] = replace ?? "",
                ["prefix"] = prefix ?? "", ["suffix"] = suffix ?? "", ["template"] = template ?? ""
            };
            sheetArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_preview_rename_sheets", sheetArgs, cancellationToken));
        }
        if (e == "families")
        {
            var familyArgs = new Dictionary<string, object?>
            {
                ["mode"] = mode, ["familyIds"] = familyIds ?? [], ["familyCategory"] = familyCategory ?? "",
                ["nameFilter"] = nameFilter ?? "", ["find"] = find ?? "", ["replace"] = replace ?? "",
                ["prefix"] = prefix ?? "", ["suffix"] = suffix ?? "", ["template"] = template ?? ""
            };
            familyArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_preview_rename_families", familyArgs, cancellationToken));
        }
        return FormatBridgeError($"Invalid entity '{entity}'. Expected: views, sheets or families.");
    }

    // ── View / Sheet / Documentation — Phase 3 Write ─────────────────────────

    [McpServerTool(Name = "revit_place_views_on_sheets"),
     Description("Places views on matched sheets. Requires approval. Required: viewIds. " +
                 "Option A (direct): targetSheetId — places ALL views on one specific sheet, no matching needed. " +
                 "Option B (matching): same parameters as revit_preview_place_views_on_sheets. " +
                 "Placement: xMm/yMm (box centre, sheet mm; default sheet centre), viewportType, alignTo (line up with a placed viewport, e.g. the same floor on another discipline's sheet). Run preview first.")]
    public async Task<string> PlaceViewsOnSheets(
        [Description("View element IDs to place")] long[] viewIds,
        [Description("Direct target sheet ID — bypasses matching; all views go to this sheet")] long? targetSheetId = null,
        [Description("Target sheet IDs for matching (Option B)")] long[]? sheetIds = null,
        [Description("Match against all sheets (Option B)")] bool allSheets = true,
        [Description("Match mode: ExactName|Contains|Fuzzy|SheetNumberPrefix|SheetNumberSuffix|CustomParameter")] string matchMode = "Contains",
        [Description("Fuzzy threshold 0-1")] double fuzzyThreshold = 0.6,
        [Description("Parameter name for CustomParameter mode")] string? customParamName = null,
        [Description("Skip views already on sheets (default true)")] bool skipAlreadyPlaced = true,
        [Description(PlacementXDescription)] double? xMm = null,
        [Description(PlacementYDescription)] double? yMm = null,
        [Description(PlacementTypeDescription)] string? viewportType = null,
        [Description(PlacementAlignToDescription)] long? alignTo = null,
        [Description(PlacementAlignByDescription)] string? alignBy = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["viewIds"] = viewIds, ["targetSheetId"] = targetSheetId ?? 0L,
            ["sheetIds"] = sheetIds ?? [], ["allSheets"] = allSheets,
            ["matchMode"] = matchMode, ["fuzzyThreshold"] = fuzzyThreshold,
            ["customParamName"] = customParamName ?? "", ["skipAlreadyPlaced"] = skipAlreadyPlaced
        };
        AddViewportPlacement(args, xMm, yMm, viewportType, alignTo, alignBy);
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_place_views_on_sheets", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_duplicate"),
     Description("Duplicates views/sheets/family types. Requires approval. Run revit_preview_duplicate first. entity=sheets: sourceSheetIds or sourceSheetNumbers (empty shell, same titleblock + copied params). entity=views: viewIds; duplicateOption, nameSuffix, namePrefix. entity=familyTypes: typeIds (or familyName/typeName); name the copies with newTypeNames or nameSuffix/namePrefix, and set their type parameters with parameterOverrides or variants.")]
    public async Task<string> Duplicate(
        [Description("What to duplicate: views | sheets | familyTypes")] string entity,
        [Description("sheets only: source sheet element IDs")] long[]? sourceSheetIds = null,
        [Description("sheets only: source sheet numbers")] string[]? sourceSheetNumbers = null,
        [Description("sheets only: suffix for new sheet number (default _COPY)")] string newNumberSuffix = "_COPY",
        [Description("sheets only: suffix for new sheet name (default ' - Copy')")] string newNameSuffix = " - Copy",
        [Description("sheets only: keep same title block (default true)")] bool keepTitleBlock = true,
        [Description("sheets/views only: copy instance parameters (default true)")] bool copyParameters = true,
        [Description("sheets only: EmptySheet (default) | WithSheetDetailing | WithViews")] string duplicateMode = "EmptySheet",
        [Description("sheets only: keep legends on the copies (default false)")] bool keepLegends = false,
        [Description("sheets only: keep schedules on the copies (default false)")] bool keepSchedules = false,
        [Description("sheets only: copy revisions (default false)")] bool copyRevisions = false,
        [Description("sheets only: copy title block parameters (default: copyParameters)")] bool? copyTitleBlockParameters = null,
        [Description("views only: view element IDs to duplicate")] long[]? viewIds = null,
        [Description("views, and the views of sheets with duplicateMode=WithViews: Duplicate|DuplicateWithDetailing|AsDependent")] string duplicateOption = "DuplicateWithDetailing",
        [Description("views/familyTypes only: suffix for the new name (default ' - Copy'); supports {index}")] string nameSuffix = " - Copy",
        [Description("views/familyTypes only: prefix for the new name; supports {index}")] string namePrefix = "",
        [Description("familyTypes only: source type element IDs (see revit_list_family_types)")] long[]? typeIds = null,
        [Description("familyTypes only: family name when typeIds is omitted")] string? familyName = null,
        [Description("familyTypes only: type name when typeIds is omitted")] string? typeName = null,
        [Description("copies per source (1-50, default 1)")] int numberOfCopies = 1,
        [Description("familyTypes only: one explicit name per source type")] string[]? newTypeNames = null,
        [Description("familyTypes only: [{name, parameters}] — one copy per entry, single source type")] object[]? variants = null,
        [Description("views/familyTypes only: parameter name-to-value object applied to every copy; numbers in project units")] object? parameterOverrides = null,
        [Description("familyTypes only: roll a copy back if any of its parameters cannot be set (default false)")] bool requireAllParameters = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var e = entity?.Trim().ToLowerInvariant();
        if (e == "sheets")
        {
            var sheetArgs = BuildSheetDuplicateArgs(
                sourceSheetIds, sourceSheetNumbers, newNumberSuffix, newNameSuffix, keepTitleBlock, copyParameters,
                numberOfCopies, duplicateMode, duplicateOption, keepLegends, keepSchedules, copyRevisions, copyTitleBlockParameters);
            sheetArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_duplicate_sheets", sheetArgs, cancellationToken));
        }
        if (e == "views")
        {
            if (viewIds == null || viewIds.Length == 0)
                return FormatBridgeError("entity=views requires viewIds.");
            var viewArgs = new Dictionary<string, object?>
            {
                ["viewIds"] = viewIds, ["numberOfCopies"] = numberOfCopies,
                ["duplicateOption"] = duplicateOption,
                ["nameSuffix"] = nameSuffix, ["namePrefix"] = namePrefix,
                ["copyParameters"] = copyParameters, ["parameterOverrides"] = ToJToken(parameterOverrides)
            };
            viewArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_duplicate_views", viewArgs, cancellationToken));
        }
        if (e == "familytypes")
        {
            var familyTypeArgs = BuildFamilyTypeDuplicateArgs(
                typeIds, familyName, typeName, numberOfCopies, nameSuffix, namePrefix,
                newTypeNames, variants, parameterOverrides);
            familyTypeArgs["requireAllParameters"] = requireAllParameters;
            familyTypeArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync(
                "revit_duplicate_family_types", familyTypeArgs, cancellationToken));
        }
        return FormatBridgeError($"Invalid entity '{entity}'. Expected: views, sheets or familyTypes.");
    }

    private static Dictionary<string, object?> BuildSheetDuplicateArgs(
        long[]? sourceSheetIds,
        string[]? sourceSheetNumbers,
        string newNumberSuffix,
        string newNameSuffix,
        bool keepTitleBlock,
        bool copyParameters,
        int numberOfCopies,
        string duplicateMode,
        string viewDuplicateOption,
        bool keepLegends,
        bool keepSchedules,
        bool copyRevisions,
        bool? copyTitleBlockParameters)
    {
        var args = new Dictionary<string, object?>
        {
            ["sourceSheetIds"] = sourceSheetIds ?? [],
            ["sourceSheetNumbers"] = sourceSheetNumbers ?? [],
            ["newNumberSuffix"] = newNumberSuffix,
            ["newNameSuffix"] = newNameSuffix,
            ["keepTitleBlock"] = keepTitleBlock,
            ["copyParameters"] = copyParameters,
            ["numberOfCopies"] = numberOfCopies,
            ["duplicateMode"] = duplicateMode,
            ["viewDuplicateOption"] = viewDuplicateOption,
            ["keepLegends"] = keepLegends,
            ["keepSchedules"] = keepSchedules,
            ["copyRevisions"] = copyRevisions
        };
        // Absent means "same as copyParameters" in the add-in, so it is only sent when given.
        if (copyTitleBlockParameters is bool copyTitleBlock) args["copyTitleBlockParameters"] = copyTitleBlock;
        return args;
    }

    private static Dictionary<string, object?> BuildFamilyTypeDuplicateArgs(
        long[]? typeIds,
        string? familyName,
        string? typeName,
        int numberOfCopies,
        string nameSuffix,
        string namePrefix,
        string[]? newTypeNames,
        object[]? variants,
        object? parameterOverrides) =>
        new()
        {
            ["typeIds"] = typeIds ?? [],
            ["familyName"] = familyName ?? "",
            ["typeName"] = typeName ?? "",
            ["numberOfCopies"] = numberOfCopies,
            ["nameSuffix"] = nameSuffix,
            ["namePrefix"] = namePrefix,
            ["newTypeNames"] = newTypeNames ?? [],
            ["variants"] = ToJToken(variants),
            ["parameterOverrides"] = ToJToken(parameterOverrides)
        };

    [McpServerTool(Name = "revit_create_sheets_from_table"),
     Description("Creates multiple sheets from a table. Requires approval. Required: rows (array of {sheetNumber, sheetName, ...params}), titleBlockId. Run revit_preview_create_sheets_from_table first.")]
    public async Task<string> CreateSheetsFromTable(
        [Description("Row objects each with sheetNumber, sheetName, and optional parameter values")] object[] rows,
        [Description("Title block family symbol element ID (from revit_list_titleblocks)")] long titleBlockId,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["rows"] = ToJToken(rows), ["titleBlockId"] = titleBlockId };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_create_sheets_from_table", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_apply_view_template"),
     Description("Applies a view template to one or more views. Requires approval. Required: viewTemplateId (from revit_list_view_templates), viewIds or (viewTypes + nameFilter).")]
    public async Task<string> ApplyViewTemplate(
        [Description("View template element ID")] long viewTemplateId,
        [Description("View element IDs")] long[]? viewIds = null,
        [Description("Filter by view types")] string[]? viewTypes = null,
        [Description("Filter by name substring")] string? nameFilter = null,
        [Description("Max views to update (default 500)")] int limit = 500,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["viewTemplateId"] = viewTemplateId, ["viewIds"] = viewIds ?? [],
            ["viewTypes"] = viewTypes ?? [], ["nameFilter"] = nameFilter ?? "", ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_apply_view_template", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_set_parameters_bulk"),
     Description("Sets parameters on multiple views/sheets in one transaction. Requires approval. parameters = name→value map (e.g. {\"Märkus\": \"Rev A\"}). entity=views: viewIds or viewTypes+nameFilter, includeTemplates, limit. entity=sheets: sheetIds or sheetNumbers, nameFilter, includeTitleBlockInstance=true also writes parameters the sheet does not have to the title block instance on the sheet.")]
    public async Task<string> SetParametersBulk(
        [Description("What to update: views | sheets")] string entity,
        [Description("Parameter name→value map")] object? parameters = null,
        [Description("views only: view element IDs")] long[]? viewIds = null,
        [Description("views only: filter by view types")] string[]? viewTypes = null,
        [Description("views only: include view templates (default false)")] bool includeTemplates = false,
        [Description("views only: max views to update (default 500)")] int limit = 500,
        [Description("sheets only: sheet element IDs")] long[]? sheetIds = null,
        [Description("sheets only: sheet numbers")] string[]? sheetNumbers = null,
        [Description("Filter by name substring")] string? nameFilter = null,
        [Description("sheets only: a parameter the sheet does not have is written to its title block instance (default false)")] bool includeTitleBlockInstance = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var e = entity?.Trim().ToLowerInvariant();
        if (e == "views")
        {
            var viewArgs = new Dictionary<string, object?>
            {
                ["viewIds"] = viewIds ?? [], ["viewTypes"] = viewTypes ?? [],
                ["nameFilter"] = nameFilter ?? "", ["includeTemplates"] = includeTemplates,
                ["limit"] = limit, ["parameters"] = ToJToken(parameters)
            };
            viewArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_set_view_parameters_bulk", viewArgs, cancellationToken));
        }
        if (e == "sheets")
        {
            var sheetArgs = new Dictionary<string, object?>
            {
                ["sheetIds"] = sheetIds ?? [], ["sheetNumbers"] = sheetNumbers ?? [],
                ["nameFilter"] = nameFilter ?? "", ["parameters"] = ToJToken(parameters),
                ["includeTitleBlockInstance"] = includeTitleBlockInstance
            };
            sheetArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_set_sheet_parameters_bulk", sheetArgs, cancellationToken));
        }
        return FormatBridgeError($"Invalid entity '{entity}'. Expected: views or sheets.");
    }

    [McpServerTool(Name = "revit_rename"),
     Description("Renames views/sheets/families. Requires approval. Run revit_preview_rename first. mode=FindReplace|PrefixSuffix|Template|RegexFindReplace. entity=views: viewIds or viewTypes+nameFilter. entity=sheets: target (Name|Number|Both), sheetIds/nameFilter/numberFilter. entity=families: familyIds/familyCategory/nameFilter; all or nothing, names may swap, a taken or invalid name is reported and left; the .rfa file is not renamed (family types: revit_edit_family_types newName). target=Parameter with parameterName renames a parameter value instead (views and sheets).")]
    public async Task<string> Rename(
        [Description("What to rename: views | sheets | families")] string entity,
        [Description("Rename mode")] string mode,
        [Description("views only: view element IDs")] long[]? viewIds = null,
        [Description("views only: filter by view types")] string[]? viewTypes = null,
        [Description("sheets only: sheet element IDs")] long[]? sheetIds = null,
        [Description(FamilyIdsRenameDescription)] long[]? familyIds = null,
        [Description(FamilyCategoryRenameDescription)] string? familyCategory = null,
        [Description("Field to change: Name (default), Number or Both (sheets), or Parameter (views and sheets, with parameterName)")] string target = "Name",
        [Description("target=Parameter: the writable text parameter to rename")] string? parameterName = null,
        [Description("sheets only: filter by number substring")] string? numberFilter = null,
        [Description("Filter by name substring")] string? nameFilter = null,
        [Description("Find text (FindReplace/Regex)")] string? find = null,
        [Description("Replace text")] string? replace = null,
        [Description("Prefix (PrefixSuffix)")] string? prefix = null,
        [Description("Suffix (PrefixSuffix)")] string? suffix = null,
        [Description("Template with {Name} (Template)")] string? template = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var e = entity?.Trim().ToLowerInvariant();
        if (e == "views")
        {
            var viewArgs = new Dictionary<string, object?>
            {
                ["mode"] = mode, ["target"] = target, ["parameterName"] = parameterName ?? "",
                ["viewIds"] = viewIds ?? [], ["viewTypes"] = viewTypes ?? [],
                ["nameFilter"] = nameFilter ?? "", ["find"] = find ?? "", ["replace"] = replace ?? "",
                ["prefix"] = prefix ?? "", ["suffix"] = suffix ?? "", ["template"] = template ?? ""
            };
            viewArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_rename_views", viewArgs, cancellationToken));
        }
        if (e == "sheets")
        {
            var sheetArgs = new Dictionary<string, object?>
            {
                ["mode"] = mode, ["target"] = target, ["parameterName"] = parameterName ?? "", ["sheetIds"] = sheetIds ?? [],
                ["nameFilter"] = nameFilter ?? "", ["numberFilter"] = numberFilter ?? "",
                ["find"] = find ?? "", ["replace"] = replace ?? "",
                ["prefix"] = prefix ?? "", ["suffix"] = suffix ?? "", ["template"] = template ?? ""
            };
            sheetArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_rename_sheets", sheetArgs, cancellationToken));
        }
        if (e == "families")
        {
            var familyArgs = new Dictionary<string, object?>
            {
                ["mode"] = mode, ["familyIds"] = familyIds ?? [], ["familyCategory"] = familyCategory ?? "",
                ["nameFilter"] = nameFilter ?? "", ["find"] = find ?? "", ["replace"] = replace ?? "",
                ["prefix"] = prefix ?? "", ["suffix"] = suffix ?? "", ["template"] = template ?? ""
            };
            familyArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_rename_families", familyArgs, cancellationToken));
        }
        return FormatBridgeError($"Invalid entity '{entity}'. Expected: views, sheets or families.");
    }

    // ── View / Sheet / Documentation — Phase 4 Destructive ───────────────────

    [McpServerTool(Name = "revit_preview_delete", ReadOnly = true),
     Description("Previews which views/sheets/elements would be deleted WITHOUT changes. target=views: viewIds or viewTypes+nameFilter, skipPlacedOnSheets (default true). target=sheets: sheetIds/sheetNumbers/nameFilter, skipSheetsWithViews (default true). target=elements: elementIds, skipPinned (default true) — dependent elements are deleted too.")]
    public async Task<string> PreviewDelete(
        [Description("What to preview: views | sheets | elements")] string target,
        [Description("views only: view element IDs")] long[]? viewIds = null,
        [Description("views only: filter by view types")] string[]? viewTypes = null,
        [Description("sheets only: sheet element IDs")] long[]? sheetIds = null,
        [Description("sheets only: sheet numbers")] string[]? sheetNumbers = null,
        [Description("Filter by name substring")] string? nameFilter = null,
        [Description("views only: skip views placed on sheets (default true)")] bool skipPlacedOnSheets = true,
        [Description("sheets only: skip sheets with placed views (default true)")] bool skipSheetsWithViews = true,
        [Description("elements only: model element IDs")] long[]? elementIds = null,
        [Description("elements only: skip pinned elements (default true)")] bool skipPinned = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var t = target?.Trim().ToLowerInvariant();
        if (t == "views")
        {
            var viewArgs = new Dictionary<string, object?>
            {
                ["viewIds"] = viewIds ?? [], ["viewTypes"] = viewTypes ?? [],
                ["nameFilter"] = nameFilter ?? "", ["skipPlacedOnSheets"] = skipPlacedOnSheets
            };
            viewArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_preview_delete_views", viewArgs, cancellationToken));
        }
        if (t == "sheets")
        {
            var sheetArgs = new Dictionary<string, object?>
            {
                ["sheetIds"] = sheetIds ?? [], ["sheetNumbers"] = sheetNumbers ?? [],
                ["nameFilter"] = nameFilter ?? "", ["skipSheetsWithViews"] = skipSheetsWithViews
            };
            sheetArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_preview_delete_sheets", sheetArgs, cancellationToken));
        }
        if (t == "elements")
        {
            var elementArgs = new Dictionary<string, object?>
            {
                ["elementIds"] = elementIds ?? [], ["skipPinned"] = skipPinned
            };
            elementArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_preview_delete_elements", elementArgs, cancellationToken));
        }
        return FormatBridgeError($"Invalid target '{target}'. Expected: views, sheets, or elements.");
    }

    [McpServerTool(Name = "revit_delete"),
     Description("DESTRUCTIVE: permanently deletes views/sheets/elements. Always requires manual approval — cannot be bypassed by Direct Edit. Run revit_preview_delete first. target=views: viewIds required. target=sheets: sheetIds or sheetNumbers required. target=elements: elementIds required — dependent elements (tags, dimensions, hosted elements) are deleted too.")]
    public async Task<string> Delete(
        [Description("What to delete: views | sheets | elements")] string target,
        [Description("views only: view element IDs to delete")] long[]? viewIds = null,
        [Description("sheets only: sheet element IDs to delete")] long[]? sheetIds = null,
        [Description("sheets only: sheet numbers to delete")] string[]? sheetNumbers = null,
        [Description("views only: skip views placed on sheets (default true)")] bool skipPlacedOnSheets = true,
        [Description("sheets only: skip sheets with placed views (default true)")] bool skipSheetsWithViews = true,
        [Description("elements only: model element IDs to delete")] long[]? elementIds = null,
        [Description("elements only: skip pinned elements (default true)")] bool skipPinned = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var t = target?.Trim().ToLowerInvariant();
        if (t == "views")
        {
            if (viewIds == null || viewIds.Length == 0)
                return FormatBridgeError("target=views requires viewIds.");
            var viewArgs = new Dictionary<string, object?>
            {
                ["viewIds"] = viewIds, ["skipPlacedOnSheets"] = skipPlacedOnSheets
            };
            viewArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_delete_views", viewArgs, cancellationToken));
        }
        if (t == "sheets")
        {
            var sheetArgs = new Dictionary<string, object?>
            {
                ["sheetIds"] = sheetIds ?? [], ["sheetNumbers"] = sheetNumbers ?? [],
                ["skipSheetsWithViews"] = skipSheetsWithViews
            };
            sheetArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_delete_sheets", sheetArgs, cancellationToken));
        }
        if (t == "elements")
        {
            if (elementIds == null || elementIds.Length == 0)
                return FormatBridgeError("target=elements requires elementIds.");
            var elementArgs = new Dictionary<string, object?>
            {
                ["elementIds"] = elementIds, ["skipPinned"] = skipPinned
            };
            elementArgs["document"] = document ?? string.Empty;
            return FormatResult(await pipeClient.SendAsync("revit_delete_elements", elementArgs, cancellationToken));
        }
        return FormatBridgeError($"Invalid target '{target}'. Expected: views, sheets, or elements.");
    }

    // -----------------------------------------------------------------------
    // Revision Numbering Sequences
    // -----------------------------------------------------------------------

    [McpServerTool(Name = "revit_list_revision_numbering_sequences", ReadOnly = true),
     Description("Lists revision numbering sequences defined in the active document. Returns sequenceId, name, numberingType, prefix, suffix, minimumDigits. Projects without custom sequences return an empty list.")]
    public async Task<string> ListRevisionNumberingSequences(
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("revit_list_revision_numbering_sequences", new Dictionary<string, object?> { ["document"] = document ?? string.Empty }, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_sheet_revisions", ReadOnly = true),
     Description("Returns revisions visible/assigned on one or more sheets. Accepts sheetIds (long[]) or sheetNumbers (string[]). Returns per-sheet: sheetNumber, sheetName, revisionCount, revisions (revisionId, sequenceNumber, revisionNumber, revisionDate, description, issuedBy, issuedTo).")]
    public async Task<string> GetSheetRevisions(
        [Description("Element IDs of target sheets")] long[]? sheetIds = null,
        [Description("Sheet numbers of target sheets, e.g. [\"A-01\", \"S-02\"]")] string[]? sheetNumbers = null,
        [Description("Include full revision detail per sheet (default true)")] bool includeRevisionDetails = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["sheetIds"]               = sheetIds ?? [],
            ["sheetNumbers"]           = sheetNumbers ?? [],
            ["includeRevisionDetails"] = includeRevisionDetails
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_sheet_revisions", args, cancellationToken);
        return FormatResult(result);
    }

    // -----------------------------------------------------------------------
    // PlaceViews / Sheet Manager Preset Tools
    // -----------------------------------------------------------------------

    [McpServerTool(Name = "revit_list_view_sheet_presets", ReadOnly = true),
     Description("Lists available PlaceViews / Sheet Manager preset JSON files from the RK Tools preset folder. Returns fileName, detectedType, sizeBytes, modifiedUtc. Optional: overrideFolderPath.")]
    public async Task<string> ListViewSheetPresets(
        [Description("Override the default preset folder path (optional)")] string? overrideFolderPath = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["overrideFolderPath"] = overrideFolderPath ?? string.Empty
        };
        var result = await pipeClient.SendAsync("revit_list_view_sheet_presets", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_view_sheet_preset", ReadOnly = true),
     Description("Reads and returns the contents of a named PlaceViews / Sheet Manager preset JSON file. Accepts: presetName (filename with or without .json). Returns: fileName, workflowType, parsedContent.")]
    public async Task<string> GetViewSheetPreset(
        [Description("Preset filename (with or without .json extension)")] string presetName = "",
        [Description("Override the default preset folder path (optional)")] string? overrideFolderPath = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["presetName"]         = presetName,
            ["overrideFolderPath"] = overrideFolderPath ?? string.Empty
        };
        var result = await pipeClient.SendAsync("revit_get_view_sheet_preset", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_validate_view_sheet_preset", ReadOnly = true),
     Description("Validates the structure of a PlaceViews / Sheet Manager preset JSON file. Returns: isValid, workflowType, errors[], suggestions[]. Does not modify the model.")]
    public async Task<string> ValidateViewSheetPreset(
        [Description("Preset filename (with or without .json extension)")] string presetName = "",
        [Description("Override the default preset folder path (optional)")] string? overrideFolderPath = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["presetName"]         = presetName,
            ["overrideFolderPath"] = overrideFolderPath ?? string.Empty
        };
        var result = await pipeClient.SendAsync("revit_validate_view_sheet_preset", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_run_view_sheet_workflow_preset", ReadOnly = true),
     Description("Plans a view/sheet workflow from a preset — returns a structured preview of what the workflow would do without modifying the model. Returns: workflowType, stepCount, steps[], notes[]. Execute steps with revit_duplicate entity=sheets, revit_place_views_on_sheets, etc.")]
    public async Task<string> RunViewSheetWorkflowPreset(
        [Description("Preset filename (with or without .json extension)")] string presetName = "",
        [Description("Override the default preset folder path (optional)")] string? overrideFolderPath = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["presetName"]         = presetName,
            ["overrideFolderPath"] = overrideFolderPath ?? string.Empty
        };
        var result = await pipeClient.SendAsync("revit_run_view_sheet_workflow_preset", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Coordination / Clash Detection ──────────────────────────────────────────

    [McpServerTool(Name = "revit_list_clashable_categories", ReadOnly = true),
     Description("Lists every model category with solid geometry (any discipline: devices, fixtures, equipment, doors, fittings, ...) in the active document and loaded links, with element counts. Pass these names to the detect or candidate tools.")]
    public async Task<string> ListClashableCategories(
        [Description("Include linked models (default true)")] bool includeLinks = true,
        [Description("Include Generic Models category (default true)")] bool includeGenericModels = true,
        [Description("Include imported geometry (DWG/DXF) (default true)")] bool includeImportedGeometry = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["includeLinks"] = includeLinks,
            ["includeGenericModels"] = includeGenericModels,
            ["includeImportedGeometry"] = includeImportedGeometry
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_list_clashable_categories", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_list_clashable_links", ReadOnly = true),
     Description("Lists all Revit link instances and imported geometry in the active document that can participate in clash detection, including load status.")]
    public async Task<string> ListClashableLinks(
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("revit_list_clashable_links", new Dictionary<string, object?> { ["document"] = document ?? string.Empty }, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_clash_candidates", ReadOnly = true),
     Description("Returns candidate element counts for a clash check WITHOUT running detection. Use to estimate scope before committing to a full run.")]
    public async Task<string> GetClashCandidates(
        [Description("Source element categories to check (e.g. 'Cable Trays', 'Conduits')")] string[] sourceCategories,
        [Description("Target element categories to check against (e.g. 'Ducts', 'Pipes')")] string[] targetCategories,
        [Description("Include linked models (default true)")] bool includeLinks = true,
        [Description("Include Generic Models (default true)")] bool includeGenericModels = true,
        [Description("Include imported geometry (default true)")] bool includeImportedGeometry = true,
        [Description("Filter by link name substrings (optional)")] string[]? linkNameFilters = null,
        [Description("Max candidates per set (0 = unlimited, default 5000)")] int limit = 5000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["sourceCategories"] = sourceCategories, ["targetCategories"] = targetCategories,
            ["includeLinks"] = includeLinks, ["includeGenericModels"] = includeGenericModels,
            ["includeImportedGeometry"] = includeImportedGeometry,
            ["linkNameFilters"] = linkNameFilters ?? [], ["limit"] = limit
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_get_clash_candidates", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_detect_clashes", ReadOnly = true),
     Description("Detects clashes between two category sets. mode=hard: physical solid intersection (Confidence=High; set allowBoundingBoxFallback for low-confidence bbox results; toleranceMm). mode=clearance: expanded-bbox clearance violations (clearanceMm; conservative estimates, review visually). Saves as last run by default.")]
    public async Task<string> DetectClashes(
        [Description("Detection mode: hard | clearance")] string mode,
        [Description("Source element categories")] string[] sourceCategories,
        [Description("Target element categories")] string[] targetCategories,
        [Description("clearance only: required clearance in mm (default 50)")] double clearanceMm = 50,
        [Description("hard only: min intersection volume tolerance in mm³ (default 5)")] double toleranceMm = 5,
        [Description("hard only: allow low-confidence bbox fallback when solids fail. Default false.")] bool allowBoundingBoxFallback = false,
        [Description("Include linked models (default true)")] bool includeLinks = true,
        [Description("Include Generic Models (default true)")] bool includeGenericModels = true,
        [Description("Include imported geometry (default true)")] bool includeImportedGeometry = true,
        [Description("Filter by link name substrings")] string[]? linkNameFilters = null,
        [Description("Maximum clashes to return (default 1000)")] int limit = 1000,
        [Description("Stop after this many element pairs (default 100000)")] int maxPairs = 100000,
        [Description("Save as last run for navigation tools (default true)")] bool saveAsLastRun = true,
        [Description("Rule name label. Empty = default per mode.")] string? ruleName = null,
        [Description("Severity: Low | Medium | High | Critical (default Medium)")] string severity = "Medium",
        [Description(ReturnIssueReportDescription)] bool returnIssueReport = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var m = mode?.Trim().ToLowerInvariant();
        if (m != "hard" && m != "clearance")
            return FormatBridgeError($"Invalid mode '{mode}'. Expected: hard or clearance.");

        var args = new Dictionary<string, object?>
        {
            ["sourceCategories"] = sourceCategories, ["targetCategories"] = targetCategories,
            ["includeLinks"] = includeLinks, ["includeGenericModels"] = includeGenericModels,
            ["includeImportedGeometry"] = includeImportedGeometry,
            ["linkNameFilters"] = linkNameFilters ?? [], ["limit"] = limit,
            ["maxPairs"] = maxPairs, ["saveAsLastRun"] = saveAsLastRun,
            ["severity"] = severity, ["returnIssueReport"] = returnIssueReport
        };

        string toolName;
        if (m == "hard")
        {
            toolName = "revit_detect_hard_clashes";
            args["toleranceMm"] = toleranceMm;
            args["allowBoundingBoxFallback"] = allowBoundingBoxFallback;
            args["ruleName"] = string.IsNullOrWhiteSpace(ruleName) ? "Ad-hoc Hard Clash" : ruleName;
        }
        else
        {
            toolName = "revit_detect_clearance_clashes";
            args["clearanceMm"] = clearanceMm;
            args["ruleName"] = string.IsNullOrWhiteSpace(ruleName) ? "Ad-hoc Clearance" : ruleName;
        }

        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync(toolName, args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_clash_summary", ReadOnly = true),
     Description("Returns a grouped summary of clash results from the last run or from provided JSON. Groups by Rule, Level, LinkedModel, CategoryPair, and/or Severity.")]
    public async Task<string> GetClashSummary(
        [Description("Use results from last detection run (default true)")] bool useLastRun = true,
        [Description("Raw ClashRunResultDto JSON string (used when useLastRun=false)")] string clashesJson = "",
        [Description("Group-by fields: Rule, Level, LinkedModel, CategoryPair, Severity")] string[]? groupBy = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["useLastRun"] = useLastRun, ["clashesJson"] = clashesJson,
            ["groupBy"] = groupBy ?? []
        };
        var result = await pipeClient.SendAsync("revit_get_clash_summary", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_list_clash_presets", ReadOnly = true),
     Description("Lists all available clash detection presets including names, descriptions, and rule counts.")]
    public async Task<string> ListClashPresets(CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("revit_list_clash_presets", [], cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_clash_preset", ReadOnly = true),
     Description("Returns the full definition of a named clash detection preset including all rules and parameters.")]
    public async Task<string> GetClashPreset(
        [Description("Preset name (case-insensitive)")] string presetName,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["presetName"] = presetName };
        var result = await pipeClient.SendAsync("revit_get_clash_preset", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_validate_clash_preset", ReadOnly = true),
     Description("Validates a named clash detection preset and returns any validation errors.")]
    public async Task<string> ValidateClashPreset(
        [Description("Preset name to validate")] string presetName,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["presetName"] = presetName };
        var result = await pipeClient.SendAsync("revit_validate_clash_preset", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_run_clash_preset", ReadOnly = true),
     Description("Runs all rules in a named clash detection preset and returns merged results with per-rule clash counts. " +
                 "Hard clash rules use strict solid-intersection by default (Confidence=High). " +
                 "Set allowBoundingBoxFallback=true to also return low-confidence bbox-only results.")]
    public async Task<string> RunClashPreset(
        [Description("Preset name to run")] string presetName,
        [Description("Include linked models (default true)")] bool includeLinks = true,
        [Description("Include Generic Models (default true)")] bool includeGenericModels = true,
        [Description("Include imported geometry (default true)")] bool includeImportedGeometry = true,
        [Description("Max results per rule (default 1000)")] int limit = 1000,
        [Description("Max pairs per rule (default 100000)")] int maxPairs = 100000,
        [Description("Save merged result as last run (default true)")] bool saveAsLastRun = true,
        [Description("Allow low-confidence bounding-box fallback for hard clash rules when solids are unavailable. Default false.")]
        bool allowBoundingBoxFallback = false,
        [Description("Only links whose name contains one of these (all rules)")] string[]? linkNameFilters = null,
        [Description(ReturnIssueReportDescription)] bool returnIssueReport = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["presetName"] = presetName, ["includeLinks"] = includeLinks,
            ["includeGenericModels"] = includeGenericModels, ["includeImportedGeometry"] = includeImportedGeometry,
            ["limit"] = limit, ["maxPairs"] = maxPairs, ["saveAsLastRun"] = saveAsLastRun,
            ["allowBoundingBoxFallback"] = allowBoundingBoxFallback,
            ["linkNameFilters"] = linkNameFilters ?? [], ["returnIssueReport"] = returnIssueReport
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_run_clash_preset", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_export_clash_report_to_excel", ReadOnly = true),
     Description("Exports clash detection results to an Excel workbook with summary, per-rule, per-level, per-linked-model, and per-category-pair sheets.")]
    public async Task<string> ExportClashReportToExcel(
        [Description("Use last detection run (default true)")] bool useLastRun = true,
        [Description("Raw ClashRunResultDto JSON (when useLastRun=false)")] string clashesJson = "",
        [Description("Output file name (default Clash_Report.xlsx), or a full path to choose the folder")] string fileName = "Clash_Report.xlsx",
        [Description("Include summary sheet (default true)")] bool includeSummary = true,
        [Description("Include 'By Rule' sheet (default true)")] bool includeByRule = true,
        [Description("Include 'By Level' sheet (default true)")] bool includeByLevel = true,
        [Description("Include 'By Linked Model' sheet (default true)")] bool includeByLinkedModel = true,
        [Description("Include 'By Category Pair' sheet (default true)")] bool includeByCategoryPair = true,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["useLastRun"] = useLastRun, ["clashesJson"] = clashesJson, ["fileName"] = fileName,
            ["includeSummary"] = includeSummary, ["includeByRule"] = includeByRule,
            ["includeByLevel"] = includeByLevel, ["includeByLinkedModel"] = includeByLinkedModel,
            ["includeByCategoryPair"] = includeByCategoryPair
        };
        var result = await pipeClient.SendAsync("revit_export_clash_report_to_excel", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_clash_dashboard_summary", ReadOnly = true),
     Description("Returns a rich dashboard summary of clash results grouped by multiple dimensions simultaneously for a quick project health overview.")]
    public async Task<string> GetClashDashboardSummary(
        [Description("Use last detection run (default true)")] bool useLastRun = true,
        [Description("Raw ClashRunResultDto JSON (when useLastRun=false)")] string clashesJson = "",
        [Description("Group-by fields: Rule, Level, LinkedModel, CategoryPair, Severity")] string[]? groupBy = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["useLastRun"] = useLastRun, ["clashesJson"] = clashesJson,
            ["groupBy"] = groupBy ?? []
        };
        var result = await pipeClient.SendAsync("revit_get_clash_dashboard_summary", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_adjacent_clash", ReadOnly = true),
     Description("Navigates to the next/previous clash in the last run result. direction=next|previous. Returns clash details and position; wraps around.")]
    public async Task<string> GetAdjacentClash(
        [Description("Direction: next | previous")] string direction,
        CancellationToken cancellationToken = default)
    {
        var d = direction?.Trim().ToLowerInvariant();
        var toolName = d switch
        {
            "next" => "revit_get_next_clash",
            "previous" or "prev" => "revit_get_previous_clash",
            _ => null
        };
        if (toolName == null)
            return FormatBridgeError($"Invalid direction '{direction}'. Expected: next or previous.");

        var result = await pipeClient.SendAsync(toolName, [], cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_create_clash_review_view"),
     Description("Creates or reuses the 'MCP Clash Review' 3D view. Optionally scopes the section box to a specific clash by ClashId. Requires approval.")]
    public async Task<string> CreateClashReviewView(
        [Description("Clash ID to focus the section box on (optional)")] string clashId = "",
        [Description("Section box padding in mm (default 1000)")] double sectionBoxPaddingMm = 1000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["clashId"] = clashId, ["sectionBoxPaddingMm"] = sectionBoxPaddingMm
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_create_clash_review_view", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_focus_clash"),
     Description("Activates the MCP Clash Review view, scopes the section box to the specified clash, and selects the source and target elements. Requires approval.")]
    public async Task<string> FocusClash(
        [Description("Clash ID to focus on (required)")] string clashId,
        [Description("Section box padding in mm (default 1000)")] double sectionBoxPaddingMm = 1000,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["clashId"] = clashId, ["sectionBoxPaddingMm"] = sectionBoxPaddingMm
        };
        var result = await pipeClient.SendAsync("revit_focus_clash", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_select_clash_elements"),
     Description("Selects the source and target elements of a clash in the Revit UI. For linked-model targets, selects the RevitLinkInstance instead. Changes only the selection, not the model; needs no approval.")]
    public async Task<string> SelectClashElements(
        [Description("Clash ID (required)")] string clashId,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["clashId"] = clashId };
        var result = await pipeClient.SendAsync("revit_select_clash_elements", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Family Creation ───────────────────────────────────────────────────────

    [McpServerTool(Name = "revit_create_panel_schematic_symbol_from_dwg"),
     Description(
         "Creates a Detail Item family (.rfa) from a local DWG file using a company preset. " +
         "The family is saved to the output folder and is NOT loaded into the active project. " +
         "Required: dwgPath (full path to .dwg), userDefinedName (used after the Kilp_ prefix). " +
         "Optional: presetName (default \"DefaultPanelSchematicSymbol\"), outputFolder (override). " +
         "If the target file already exists, a _01/_02 version suffix is applied. Requires approval.")]
    public async Task<string> CreatePanelSchematicSymbolFromDwg(
        [Description("Full local path to the source DWG file (must end with .dwg).")]
        string dwgPath,
        [Description("User-defined symbol name appended after the Kilp_ prefix, e.g. \"QF_3P\". Spaces and invalid filename chars are replaced with underscores.")]
        string userDefinedName,
        [Description("Preset name from DwgDetailItemPresets.json. Default: DefaultPanelSchematicSymbol.")]
        string presetName = "DefaultPanelSchematicSymbol",
        [Description("Override output folder. If empty, the preset's configured folder is used.")]
        string? outputFolder = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["dwgPath"]         = dwgPath,
            ["userDefinedName"] = userDefinedName,
            ["presetName"]      = presetName,
            ["outputFolder"]    = outputFolder ?? string.Empty
        };
        var result = await pipeClient.SendAsync(
            "revit_create_panel_schematic_symbol_from_dwg", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Skills ────────────────────────────────────────────────────────────────

    [McpServerTool(Name = "revit_list_skills", ReadOnly = true),
     Description("Lists all available company skills with their IDs, names, versions and task counts. " +
                 "Optional: projectId (used to flag whether a project override exists for each skill).")]
    public async Task<string> ListSkills(
        [Description("Optional project ID used to check for existing overrides")] string? projectId = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["projectId"] = projectId ?? string.Empty };
        var result = await pipeClient.SendAsync("revit_list_skills", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_get_skill_details", ReadOnly = true),
     Description("Returns the full definition for a specific skill. " +
                 "Args: skillId (required), projectId, includeProjectOverride (bool — merge the project override into the response).")]
    public async Task<string> GetSkillDetails(
        [Description("ID of the skill, e.g. company.electrical.qa")] string skillId,
        [Description("Optional project ID for override lookup")] string? projectId = null,
        [Description("Merge the project override into the response")] bool includeProjectOverride = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["skillId"] = skillId,
            ["projectId"] = projectId ?? string.Empty,
            ["includeProjectOverride"] = includeProjectOverride
        };
        var result = await pipeClient.SendAsync("revit_get_skill_details", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Skill Builder — guided skill creation (issue #20) ────────────────────

    [McpServerTool(Name = "revit_skill_builder_guide", ReadOnly = true),
     Description("START HERE when the user wants to create (or design) a new Revit skill. " +
                 "Returns the guided interview workflow: how to question the user, compose the skill from task building blocks, create it, and explain activation. " +
                 "No Revit connection needed — this is static guidance.")]
    public string SkillBuilderGuide() => """
        # Skill Builder — guided workflow for creating a new skill

        A skill is a JSON recipe (.skill.json) that chains prebuilt task blocks — validations,
        scans, comparisons, report exports — into a repeatable workflow that runs inside Revit
        via revit_run_skill. Skills are composed ONLY from the existing task catalog; new task
        types require C# code and cannot be created here.

        Follow these steps with the user:

        1. UNDERSTAND THE GOAL. Ask the user to describe, at a high level, what they want the
           skill to do and what result they expect (a report? a validation? applied changes?).
           Restate the goal back in your own words.

        2. LEARN THE BUILDING BLOCKS. Call revit_list_skill_tasks (task catalog with example
           settings) and revit_list_skills (existing skills). If an existing skill already
           covers the goal, suggest running it — or a project override via
           revit_manage_project_skill_override — instead of creating a duplicate.

        3. INTERVIEW THE USER. Ask focused follow-up questions, a few at a time, and repeat
           until every required setting has a confirmed value. Typical topics: which checks or
           tasks to include and their order; file paths (delivery folder, Excel register);
           parameter names and allowed values; report outputs (Excel report, HTML dashboard)
           and their titles; whether the skill may modify the model
           (requiresUserConfirmationBeforeModelChanges). Do NOT guess values the user can
           answer — keep asking until nothing important is ambiguous.

        4. DRAFT AND CONFIRM. Present a readable summary of the proposed skill (name,
           description, ordered tasks with their settings) in the USER'S language and ask for
           confirmation before creating anything.

        5. CREATE. Call revit_create_skill. IMPORTANT: author ALL skill content — id, name,
           description, setting values — in ENGLISH, even when the conversation is in Estonian
           or any other language. Recommended id pattern: 'user.<area>.<short-name>'
           (e.g. 'user.delivery.pdf-check'). The call requires approval in the Revit MCP window.

        6. ANNOUNCE ACTIVATION. Tell the user (in their language) that the skill was created
           and how to activate it: ask "Run skill '<name>'" — which maps to revit_run_skill
           with skillId='<id>' — and recommend a dry run first via revit_preview_skill_run.

        7. EDITING LATER. The user can change the skill at any time: fetch the current
           definition with revit_get_skill_details, interview for the changes, then call
           revit_update_skill (tasks are a FULL replacement). Company master skills cannot be
           edited this way — use revit_manage_project_skill_override instead.
        """;

    [McpServerTool(Name = "revit_list_skill_tasks", ReadOnly = true),
     Description("Lists all available skill task building blocks for composing skills: id, name, changesModel, " +
                 "exampleSettings (from an existing skill that uses the task), usedBySkills. " +
                 "Use with revit_create_skill / revit_update_skill.")]
    public async Task<string> ListSkillTasks(CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("revit_list_skill_tasks", new Dictionary<string, object?>(), cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_create_skill"),
     Description("Creates a new skill (.skill.json) in the skill library from task building blocks. Requires approval. " +
                 "Follow revit_skill_builder_guide first and author ALL content in ENGLISH regardless of conversation language. " +
                 "Required: skillId (lowercase, e.g. 'user.delivery.pdf-check'), name, description, tasks (array of {id, enabled, settings}). " +
                 "Task ids come from revit_list_skill_tasks.")]
    public async Task<string> CreateSkill(
        [Description("Unique skill id — lowercase letters/digits separated by '.', '-' or '_'; recommended prefix 'user.'")] string skillId,
        [Description("Human-readable skill name (English)")] string name,
        [Description("What the skill does and when to use it (English)")] string description,
        [Description("Ordered task array: objects with id (required), enabled (default true), settings (object)")] object[] tasks,
        [Description("Semantic version (default 1.0.0)")] string? version = null,
        [Description("Author name (default 'RevitMCP Skill Builder')")] string? author = null,
        [Description("Stop the run when a task fails critically (default false)")] bool stopOnCriticalFailure = false,
        [Description("Ask for user confirmation before model-changing tasks (default true)")] bool requiresUserConfirmationBeforeModelChanges = true,
        [Description("Replace an existing non-master skill with the same id (default false)")] bool overwrite = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["skillId"] = skillId,
            ["name"] = name,
            ["description"] = description,
            ["tasks"] = ToJToken(tasks),
            ["version"] = version ?? string.Empty,
            ["author"] = author ?? string.Empty,
            ["stopOnCriticalFailure"] = stopOnCriticalFailure,
            ["requiresUserConfirmationBeforeModelChanges"] = requiresUserConfirmationBeforeModelChanges,
            ["overwrite"] = overwrite
        };
        var result = await pipeClient.SendAsync("revit_create_skill", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_update_skill"),
     Description("Updates an existing user-created skill. Requires approval. Only provided fields change; tasks is a FULL replacement. " +
                 "Author ALL content in ENGLISH. Company master skills are protected — use revit_manage_project_skill_override instead. " +
                 "Fetch the current definition with revit_get_skill_details first.")]
    public async Task<string> UpdateSkill(
        [Description("ID of the skill to update")] string skillId,
        [Description("New name (omit to keep)")] string? name = null,
        [Description("New description (omit to keep)")] string? description = null,
        [Description("New version (omit to keep)")] string? version = null,
        [Description("New author (omit to keep)")] string? author = null,
        [Description("FULL replacement task array: objects with id, enabled, settings (omit to keep)")] object[]? tasks = null,
        [Description("Stop the run when a task fails critically (omit to keep)")] bool? stopOnCriticalFailure = null,
        [Description("Ask for user confirmation before model-changing tasks (omit to keep)")] bool? requiresUserConfirmationBeforeModelChanges = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["skillId"] = skillId };
        if (!string.IsNullOrWhiteSpace(name)) args["name"] = name;
        if (!string.IsNullOrWhiteSpace(description)) args["description"] = description;
        if (!string.IsNullOrWhiteSpace(version)) args["version"] = version;
        if (!string.IsNullOrWhiteSpace(author)) args["author"] = author;
        if (tasks is not null) args["tasks"] = ToJToken(tasks);
        if (stopOnCriticalFailure is not null) args["stopOnCriticalFailure"] = stopOnCriticalFailure.Value;
        if (requiresUserConfirmationBeforeModelChanges is not null) args["requiresUserConfirmationBeforeModelChanges"] = requiresUserConfirmationBeforeModelChanges.Value;
        var result = await pipeClient.SendAsync("revit_update_skill", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_preview_skill_run", ReadOnly = true),
     Description("Previews what a skill run will do: task list, which tasks change the model, and whether user confirmation is required. " +
                 "Call this before revit_run_skill to understand the impact. " +
                 "Args: skillId (required), projectId, useProjectOverride (bool).")]
    public async Task<string> PreviewSkillRun(
        [Description("ID of the skill to preview")] string skillId,
        [Description("Optional project ID for override lookup")] string? projectId = null,
        [Description("Apply the project override in the preview")] bool useProjectOverride = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["skillId"] = skillId,
            ["projectId"] = projectId ?? string.Empty,
            ["useProjectOverride"] = useProjectOverride
        };
        var result = await pipeClient.SendAsync("revit_preview_skill_run", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_run_skill"),
     Description("Runs all enabled tasks in a company skill. Needs approval when an enabled task changes the model (revit_preview_skill_run lists modelChangingTasks); checks and reports run without. " +
                 "Call revit_preview_skill_run first to understand the impact. " +
                 "Args: skillId (required), projectId, useProjectOverride (bool, default false).")]
    public async Task<string> RunSkill(
        [Description("ID of the skill to run, e.g. company.electrical.qa")] string skillId,
        [Description("Optional project ID for override lookup")] string? projectId = null,
        [Description("Apply the project override when running")] bool useProjectOverride = false,
        [Description(ReturnIssueReportDescription)] bool returnIssueReport = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["skillId"] = skillId,
            ["projectId"] = projectId ?? string.Empty,
            ["useProjectOverride"] = useProjectOverride,
            ["returnIssueReport"] = returnIssueReport
        };
        var result = await pipeClient.SendAsync("revit_run_skill", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_run_skill_task"),
     Description("Runs a single task within a skill. Useful for re-running or debugging one task. Needs approval when the task changes the model. " +
                 "Args: skillId (required), taskId (required), projectId, useProjectOverride (bool).")]
    public async Task<string> RunSkillTask(
        [Description("ID of the skill containing the task")] string skillId,
        [Description("ID of the task to run, e.g. check.cabletray.vs.ducts")] string taskId,
        [Description("Optional project ID for override lookup")] string? projectId = null,
        [Description("Apply the project override when running")] bool useProjectOverride = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["skillId"] = skillId,
            ["taskId"] = taskId,
            ["projectId"] = projectId ?? string.Empty,
            ["useProjectOverride"] = useProjectOverride
        };
        var result = await pipeClient.SendAsync("revit_run_skill_task", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_manage_project_skill_override"),
     Description("Manages a project-specific override for a company skill. action=create (new override; supports projectName, changesJson, note), update (merge changesJson into existing; supports note), reset (delete override, revert to master). changesJson structure: {\"tasks\":{\"<taskId>\":{\"enabled\":true,\"settings\":{\"clearanceMm\":100}}}}.")]
    public async Task<string> ManageProjectSkillOverride(
        [Description("Action: create | update | reset")] string action,
        [Description("ID of the skill to override")] string skillId,
        [Description("Project identifier (e.g. job number)")] string projectId,
        [Description("create only: human-readable project name")] string? projectName = null,
        [Description("create/update only: JSON string of override data (tasks + settings)")] string? changesJson = null,
        [Description("create/update only: optional note describing the override")] string? note = null,
        CancellationToken cancellationToken = default)
    {
        var a = action?.Trim().ToLowerInvariant();
        string toolName;
        Dictionary<string, object?> args;
        switch (a)
        {
            case "create":
                toolName = "revit_create_project_skill_override";
                args = new Dictionary<string, object?>
                {
                    ["skillId"] = skillId,
                    ["projectId"] = projectId,
                    ["projectName"] = projectName ?? string.Empty,
                    ["changesJson"] = changesJson ?? "{}",
                    ["note"] = note ?? string.Empty
                };
                break;
            case "update":
                toolName = "revit_update_project_skill_override";
                args = new Dictionary<string, object?>
                {
                    ["skillId"] = skillId,
                    ["projectId"] = projectId,
                    ["changesJson"] = changesJson ?? "{}",
                    ["note"] = note ?? string.Empty
                };
                break;
            case "reset":
                toolName = "revit_reset_project_skill_override";
                args = new Dictionary<string, object?> { ["skillId"] = skillId, ["projectId"] = projectId };
                break;
            default:
                return FormatBridgeError($"Invalid action '{action}'. Expected: create, update, or reset.");
        }

        var result = await pipeClient.SendAsync(toolName, args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_configure_sheet_naming_skill"),
     Description("Convenience tool to configure the sheet naming skill override for a project. " +
                 "Creates or updates the project skill override for 'company.lehed.nimetamise-kontroll', enabling Excel comparison and report export tasks. " +
                 "Args: projectId (required), projectName, excelFilePath, enableExcelComparison, enableExcelReport, enableJsonReport, allowedDisciplines, allowedStages.")]
    public async Task<string> ConfigureSheetNamingSkill(
        [Description("Project identifier (required)")] string projectId,
        [Description("Human-readable project name")] string? projectName = null,
        [Description("Path to the Excel document register used by the sheet naming skill")] string? excelFilePath = null,
        [Description("Enable Excel register comparison task")] bool enableExcelComparison = false,
        [Description("Enable Excel report export task")] bool enableExcelReport = false,
        [Description("Enable JSON report export task")] bool enableJsonReport = false,
        [Description("Allowed discipline codes, e.g. EL, EN, EA")] string[]? allowedDisciplines = null,
        [Description("Allowed stage codes, e.g. EP, TP, PP")] string[]? allowedStages = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["projectId"] = projectId,
            ["projectName"] = projectName ?? projectId,
            ["excelFilePath"] = excelFilePath ?? string.Empty,
            ["enableExcelComparison"] = enableExcelComparison,
            ["enableExcelReport"] = enableExcelReport,
            ["enableJsonReport"] = enableJsonReport,
            ["allowedDisciplines"] = allowedDisciplines ?? [],
            ["allowedStages"] = allowedStages ?? []
        };
        var result = await pipeClient.SendAsync("revit_configure_sheet_naming_skill", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Delivery Tools ────────────────────────────────────────────────────────

    [McpServerTool(Name = "delivery_scan_folder", ReadOnly = true),
     Description("Scans a delivery folder and returns a structured file inventory with parsed EULE drawing file names. " +
                 "Args: folderPath (required), recursive (bool, default true), includeExtensions (string[], default [pdf,dwg,ifc,xlsx]), maxResults (default 5000). " +
                 "Optional policy checks: checkTempFiles, checkOldRevisions, checkSuspiciousExtensions, checkRequiredFolders, " +
                 "requiredFolders, allowedExtraExtensions, requiredProjectFileExtensions, ignoredPatterns. " +
                 "Pass includeExtensions=[\"*\"] to scan all file types.")]
    public async Task<string> DeliveryScanFolder(
        [Description("Path to the delivery folder to scan")] string folderPath,
        [Description("Recurse into subdirectories")] bool recursive = true,
        [Description("File extensions to include, e.g. pdf, dwg, ifc. Defaults to [pdf,dwg,ifc,xlsx]. Pass [\"*\"] to include all files.")] string[]? includeExtensions = null,
        [Description("Maximum file results to return")] int maxResults = 5000,
        [Description("Check for temp/lock/backup files (e.g. ~$*, *.bak)")] bool checkTempFiles = false,
        [Description("Check for multiple revisions of the same sheet")] bool checkOldRevisions = false,
        [Description("Check for files with suspicious (unexpected) extensions")] bool checkSuspiciousExtensions = false,
        [Description("Check that required sub-folders exist in the delivery folder")] bool checkRequiredFolders = false,
        [Description("Sub-folder names that must exist when checkRequiredFolders=true")] string[]? requiredFolders = null,
        [Description("Extra file extensions allowed beyond requiredExtensions (for suspicious-extension check)")] string[]? allowedExtraExtensions = null,
        [Description("At least one file with each of these extensions must be present (e.g. ifc, nwc)")] string[]? requiredProjectFileExtensions = null,
        [Description("File name patterns to ignore during policy checks (e.g. thumbs.db)")] string[]? ignoredPatterns = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["folderPath"] = folderPath,
            ["recursive"] = recursive,
            ["includeExtensions"] = includeExtensions ?? ["pdf", "dwg", "ifc", "xlsx"],
            ["maxResults"] = maxResults,
            ["checkTempFiles"] = checkTempFiles,
            ["checkOldRevisions"] = checkOldRevisions,
            ["checkSuspiciousExtensions"] = checkSuspiciousExtensions,
            ["checkRequiredFolders"] = checkRequiredFolders,
            ["requiredFolders"] = requiredFolders ?? [],
            ["allowedExtraExtensions"] = allowedExtraExtensions ?? [],
            ["requiredProjectFileExtensions"] = requiredProjectFileExtensions ?? [],
            ["ignoredPatterns"] = ignoredPatterns ?? []
        };
        var result = await pipeClient.SendAsync("delivery_scan_folder", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "delivery_check_against_revit_sheets", ReadOnly = true),
     Description("Compares exported files in a delivery folder against Revit sheets. " +
                 "Returns an IssueReportDto with missing files, orphan files, stage/discipline mismatches, and duplicate exports. " +
                 "Args: folderPath (required), requiredExtensions (default [pdf,dwg]), stageFilter, disciplineFilter, sheetNumberFilter, recursive.")]
    public async Task<string> DeliveryCheckAgainstRevitSheets(
        [Description("Path to the delivery folder")] string folderPath,
        [Description("Extensions that must exist per sheet, e.g. pdf, dwg")] string[]? requiredExtensions = null,
        [Description("Filter by stage codes, e.g. TP, EP")] string[]? stageFilter = null,
        [Description("Filter by discipline codes, e.g. EL, EN")] string[]? disciplineFilter = null,
        [Description("Optional substring filter for sheet numbers")] string? sheetNumberFilter = null,
        [Description("Recurse into subdirectories")] bool recursive = true,
        [Description("Maximum file results to return")] int maxResults = 5000,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["folderPath"] = folderPath,
            ["requiredExtensions"] = requiredExtensions ?? [],
            ["stageFilter"] = stageFilter ?? [],
            ["disciplineFilter"] = disciplineFilter ?? [],
            ["sheetNumberFilter"] = sheetNumberFilter ?? string.Empty,
            ["recursive"] = recursive,
            ["maxResults"] = maxResults
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("delivery_check_against_revit_sheets", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "delivery_check_against_excel_register", ReadOnly = true),
     Description("Compares files in a delivery folder against an Excel document register. " +
                 "Returns issues for missing files, missing register rows, and duplicate document numbers. " +
                 "Args: folderPath (required), excelFilePath (required), worksheetName, requiredExtensions, recursive.")]
    public async Task<string> DeliveryCheckAgainstExcelRegister(
        [Description("Path to the delivery folder")] string folderPath,
        [Description("Path to the Excel document register (.xlsx or .xlsm)")] string excelFilePath,
        [Description("Worksheet name; leave empty to use the first visible sheet")] string? worksheetName = null,
        [Description("Extensions to check per register row, e.g. pdf, dwg")] string[]? requiredExtensions = null,
        [Description("Recurse into subdirectories")] bool recursive = true,
        [Description("Maximum file results to return")] int maxResults = 5000,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["folderPath"] = folderPath,
            ["excelFilePath"] = excelFilePath,
            ["worksheetName"] = worksheetName ?? string.Empty,
            ["requiredExtensions"] = requiredExtensions ?? [],
            ["recursive"] = recursive,
            ["maxResults"] = maxResults
        };
        var result = await pipeClient.SendAsync("delivery_check_against_excel_register", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "delivery_run_full_check", ReadOnly = true),
     Description("Runs the full delivery QA workflow: folder scan, Revit sheet comparison, optional Excel register comparison, and optional report export. " +
                 "Args: folderPath (required), excelFilePath (optional), requiredExtensions, stageFilter, disciplineFilter, " +
                 "exportExcelReport (bool), exportMarkdownReport (bool). " +
                 "Optional policy checks: checkTempFiles, checkOldRevisions, checkSuspiciousExtensions, checkRequiredFolders, " +
                 "requiredFolders, allowedExtraExtensions, requiredProjectFileExtensions, ignoredPatterns.")]
    public async Task<string> DeliveryRunFullCheck(
        [Description("Path to the delivery folder")] string folderPath,
        [Description("Path to the Excel document register (optional)")] string? excelFilePath = null,
        [Description("Worksheet name in the Excel register")] string? worksheetName = null,
        [Description("Extensions that must exist per sheet, e.g. pdf, dwg")] string[]? requiredExtensions = null,
        [Description("Filter by stage codes")] string[]? stageFilter = null,
        [Description("Filter by discipline codes")] string[]? disciplineFilter = null,
        [Description("Export an Excel issue report to the delivery folder")] bool exportExcelReport = false,
        [Description("Export a Markdown issue report to the delivery folder")] bool exportMarkdownReport = false,
        [Description("Recurse into subdirectories")] bool recursive = true,
        [Description("Maximum file results to return")] int maxResults = 5000,
        [Description("Check for temp/lock/backup files (e.g. ~$*, *.bak)")] bool checkTempFiles = false,
        [Description("Check for multiple revisions of the same sheet")] bool checkOldRevisions = false,
        [Description("Check for files with suspicious (unexpected) extensions")] bool checkSuspiciousExtensions = false,
        [Description("Check that required sub-folders exist in the delivery folder")] bool checkRequiredFolders = false,
        [Description("Sub-folder names that must exist when checkRequiredFolders=true")] string[]? requiredFolders = null,
        [Description("Extra file extensions allowed beyond requiredExtensions (for suspicious-extension check)")] string[]? allowedExtraExtensions = null,
        [Description("At least one file with each of these extensions must be present (e.g. ifc, nwc)")] string[]? requiredProjectFileExtensions = null,
        [Description("File name patterns to ignore during policy checks (e.g. thumbs.db)")] string[]? ignoredPatterns = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["folderPath"] = folderPath,
            ["excelFilePath"] = excelFilePath ?? string.Empty,
            ["worksheetName"] = worksheetName ?? string.Empty,
            ["requiredExtensions"] = requiredExtensions ?? [],
            ["stageFilter"] = stageFilter ?? [],
            ["disciplineFilter"] = disciplineFilter ?? [],
            ["exportExcelReport"] = exportExcelReport,
            ["exportMarkdownReport"] = exportMarkdownReport,
            ["recursive"] = recursive,
            ["maxResults"] = maxResults,
            ["checkTempFiles"] = checkTempFiles,
            ["checkOldRevisions"] = checkOldRevisions,
            ["checkSuspiciousExtensions"] = checkSuspiciousExtensions,
            ["checkRequiredFolders"] = checkRequiredFolders,
            ["requiredFolders"] = requiredFolders ?? [],
            ["allowedExtraExtensions"] = allowedExtraExtensions ?? [],
            ["requiredProjectFileExtensions"] = requiredProjectFileExtensions ?? [],
            ["ignoredPatterns"] = ignoredPatterns ?? []
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("delivery_run_full_check", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Parameter QA Rule Sets ─────────────────────────────────────────────────

    [McpServerTool(Name = "revit_list_parameter_qa_rule_sets", ReadOnly = true),
     Description("Lists all available parameter QA rule sets. Each rule set defines which parameters must be filled for specific Revit categories. " +
                 "No args required.")]
    public async Task<string> ListParameterQaRuleSets(
        CancellationToken cancellationToken = default)
    {
        var result = await pipeClient.SendAsync("revit_list_parameter_qa_rule_sets", new Dictionary<string, object?>(), cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_run_parameter_qa_rule_set", ReadOnly = true),
     Description("Runs a named parameter QA rule set against the active model. Checks that required parameters are filled for elements in each rule's category. " +
                 "Use revit_list_parameter_qa_rule_sets to discover available rule sets. " +
                 "Args: ruleSetName (required), limitPerRule, returnIssueReport.")]
    public async Task<string> RunParameterQaRuleSet(
        [Description("Name of the rule set to run (see revit_list_parameter_qa_rule_sets)")] string ruleSetName,
        [Description("Maximum elements to check per rule")] int limitPerRule = 5000,
        [Description("Include a full IssueReportDto in the response")] bool returnIssueReport = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["ruleSetName"]      = ruleSetName,
            ["limitPerRule"]     = limitPerRule,
            ["returnIssueReport"] = returnIssueReport
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_run_parameter_qa_rule_set", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Configuration / State Tools ───────────────────────────────────────────

    [McpServerTool(Name = "config_read", ReadOnly = true),
     Description("Reads a JSON configuration file for a given scope (company, user, project, tool-state). Read-only: a missing file is reported, never created (config_update createIfMissing=true creates one). Returns the config as a JSON object.")]
    public async Task<string> ConfigRead(
        [Description("Configuration scope: company | user | project | tool-state")] string scope,
        [Description("Project root directory — required when scope=project.")] string projectRoot = "",
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["scope"] = scope,
            ["projectRoot"] = projectRoot
        };
        var result = await pipeClient.SendAsync("config_read", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "config_write"),
     Description("Replaces the entire content of a JSON config file for a given scope. Requires user approval. Creates a timestamped backup by default.")]
    public async Task<string> ConfigWrite(
        [Description("Configuration scope: company | user | project | tool-state")] string scope,
        [Description("Complete JSON object to write (replaces all existing content).")] string jsonContent,
        [Description("Project root directory — required when scope=project.")] string projectRoot = "",
        [Description("If true, create a timestamped backup before overwriting. Default true.")] bool backupBeforeOverwrite = true,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["scope"] = scope,
            ["jsonContent"] = jsonContent,
            ["projectRoot"] = projectRoot,
            ["backupBeforeOverwrite"] = backupBeforeOverwrite
        };
        var result = await pipeClient.SendAsync("config_write", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "config_update"),
     Description("Updates specific properties in a JSON config file using dot-path keys (e.g. '$.excel.defaultBackupBeforeSave'). Requires user approval. Missing intermediate objects are created automatically.")]
    public async Task<string> ConfigUpdate(
        [Description("Configuration scope: company | user | project | tool-state")] string scope,
        [Description("Object mapping dot-path keys to new values, e.g. {\"$.excel.defaultBackupBeforeSave\": \"true\"}")] object updates,
        [Description("Project root directory — required when scope=project.")] string projectRoot = "",
        [Description("If true, create a timestamped backup before saving. Default true.")] bool backupBeforeOverwrite = true,
        [Description("If true, create the file if it does not yet exist. Default false.")] bool createIfMissing = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["scope"] = scope,
            ["updates"] = ToJToken(updates),
            ["projectRoot"] = projectRoot,
            ["backupBeforeOverwrite"] = backupBeforeOverwrite,
            ["createIfMissing"] = createIfMissing
        };
        var result = await pipeClient.SendAsync("config_update", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "config_get_project_config", ReadOnly = true),
     Description("Reads the project-scoped MCP config file (.rktools/mcp.project.config.json) inside the specified project root. Read-only: a missing file is reported, never created (config_set_project_config writes one).")]
    public async Task<string> ConfigGetProjectConfig(
        [Description("Project root directory (folder that contains the .rktools subfolder).")] string projectRoot,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["projectRoot"] = projectRoot
        };
        var result = await pipeClient.SendAsync("config_get_project_config", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "config_set_project_config"),
     Description("Writes or replaces the project-scoped MCP config file (.rktools/mcp.project.config.json). Requires user approval. Creates a timestamped backup by default.")]
    public async Task<string> ConfigSetProjectConfig(
        [Description("Project root directory (folder that contains or will contain the .rktools subfolder).")] string projectRoot,
        [Description("Complete JSON object to write (replaces all existing content).")] string jsonContent,
        [Description("If true, create a timestamped backup before overwriting. Default true.")] bool backupBeforeOverwrite = true,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["projectRoot"] = projectRoot,
            ["jsonContent"] = jsonContent,
            ["backupBeforeOverwrite"] = backupBeforeOverwrite
        };
        var result = await pipeClient.SendAsync("config_set_project_config", args, cancellationToken);
        return FormatResult(result);
    }

    // ── IFC Space to Room — Phase 1 (read-only) ───────────────────────────────

    [McpServerTool(Name = "ifc_list_links", ReadOnly = true),
     Description(
         "Lists the Revit links that are likely derived from an IFC model (name/path heuristics); includeAllRevitLinks=true " +
         "lists every link, each still flagged isLikelyIfc. " +
         "Returns linkInstanceId values that can be passed to ifc_preview_spaces. " +
         "Phase 1: read-only.")]
    public async Task<string> IfcListLinks(
        [Description("If true, include all Revit links regardless of IFC heuristics. Default false.")]
        bool includeAllRevitLinks = false,
        [Description("If true, include links that are currently unloaded. Default false.")]
        bool includeUnloaded = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["includeAllRevitLinks"] = includeAllRevitLinks,
            ["includeUnloaded"]      = includeUnloaded
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("ifc_list_links", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "ifc_preview_spaces", ReadOnly = true),
     Description(
         "Inspects a linked IFC model and returns all detected IFC Space candidates with metadata " +
         "(GUID, number, name, building storey), the nearest host Level match by elevation, an optional " +
         "comparison against existing Rooms in the host document (using Level + Number + Name only — " +
         "no shared parameters), and a per-space conversion readiness status. " +
         "By default only elements with a confirmed IfcSpace type parameter are returned; " +
         "set includeProbable=true to also include elements with only generic IFC-origin markers " +
         "(IfcGUID, IfcName, etc.) — these are flagged detectionConfidence='Probable' and " +
         "canConvertLater=false. " +
         "Call ifc_list_links first to get a valid linkInstanceId. " +
         "Phase 1: strictly read-only — does not create rooms, room separation lines, shared parameters, " +
         "or any other model elements.")]
    public async Task<string> IfcPreviewSpaces(
        [Description("Element id of the RevitLinkInstance to inspect (integer). Obtain from ifc_list_links.")]
        long linkInstanceId,
        [Description("If true, compare each candidate against existing Rooms using Level + Number + Name. Default true.")]
        bool includeExistingRoomCheck = true,
        [Description("Maximum acceptable vertical offset between a space bottom elevation and the matched Level, in millimetres. Default 300.")]
        double levelMatchToleranceMm = 300.0,
        [Description("Maximum number of space candidates to return. Default 1000.")]
        int maxResults = 1000,
        [Description("If true, also include elements with only generic IFC-origin markers as probable IFC Space candidates. They are flagged detectionConfidence='Probable' and canConvertLater=false. Default false.")]
        bool includeProbable = false,
        [Description("Highest-priority Room Name parameter. Effective project default: AR_Ruum.100_Nimi.")] string? roomNameParameter = null,
        [Description("Highest-priority Room Number parameter. Effective project default: AR_Ruum.105_Number.")] string? roomNumberParameter = null,
        [Description("Highest-priority storey parameter. Effective project default: IfcDecomposes.")] string? storeyParameter = null,
        [Description("Highest-priority validation area parameter. Effective project default: AR_Ruum.120_Pindala.")] string? areaParameter = null,
        [Description("Enable AR_Ruum project defaults before legacy fallbacks. Default true.")] bool enableArRuumDefaults = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["linkInstanceId"]           = linkInstanceId,
            ["includeExistingRoomCheck"] = includeExistingRoomCheck,
            ["levelMatchToleranceMm"]    = levelMatchToleranceMm,
            ["maxResults"]               = maxResults,
            ["includeProbable"]          = includeProbable,
            ["roomNameParameter"]        = roomNameParameter,
            ["roomNumberParameter"]      = roomNumberParameter,
            ["storeyParameter"]          = storeyParameter,
            ["areaParameter"]            = areaParameter,
            ["enableArRuumDefaults"]     = enableArRuumDefaults
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("ifc_preview_spaces", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "ifc_preview_space_geometry", ReadOnly = true),
     Description(
         "Extracts geometry from linked IFC Space elements (Generic Models / DirectShapes) and " +
         "returns per-space geometry readiness results: solid detection, bottom horizontal face " +
         "selection, footprint CurveLoop extraction, approximate area in m², and an interior " +
         "placement point for later Room placement. " +
         "If linkedElementIds is omitted, all IFC Space candidates in the link are processed. " +
         "Set includeLoopCoordinates=true to receive tessellated XY coordinates for each loop " +
         "(increases response size). " +
         "Only items with status=GeometryReady are eligible for Phase 3 room creation. " +
         "Phase 2: strictly read-only — does not create rooms, room separation lines, " +
         "shared parameters, or any other model elements.")]
    public async Task<string> IfcPreviewSpaceGeometry(
        [Description("Element id of the RevitLinkInstance to inspect (integer). Obtain from ifc_list_links.")]
        long linkInstanceId,
        [Description("Optional list of linked element IDs to process. If empty, all IFC Space candidates in the link are processed.")]
        long[]? linkedElementIds = null,
        [Description("If true, include tessellated loop coordinates in the response. Increases response size. Default false.")]
        bool includeLoopCoordinates = false,
        [Description("Maximum number of XY coordinate points returned per loop when includeLoopCoordinates is true. Default 250.")]
        int maxCoordinatePoints = 250,
        [Description("Endpoint gap below this threshold (mm) is snapped during loop cleanup. Default 3 mm.")]
        double endpointSnapToleranceMm = 3.0,
        [Description("Segments shorter than this threshold (mm) are removed during loop cleanup. Default 1 mm.")]
        double tinySegmentToleranceMm = 1.0,
        [Description("Maximum angle in degrees from vertical for a face normal to be classified as horizontal. Default 2 degrees.")]
        double horizontalFaceToleranceDegrees = 2.0,
        [Description("Maximum vertical offset (mm) between a space bottom elevation and the matched Level. Default 300 mm.")]
        double levelMatchToleranceMm = 300.0,
        [Description("Maximum number of space candidates to return. Default 1000.")]
        int maxResults = 1000,
        [Description("Highest-priority Room Name parameter.")] string? roomNameParameter = null,
        [Description("Highest-priority Room Number parameter.")] string? roomNumberParameter = null,
        [Description("Highest-priority storey parameter.")] string? storeyParameter = null,
        [Description("Highest-priority validation area parameter.")] string? areaParameter = null,
        [Description("Enable AR_Ruum project defaults. Default true.")] bool enableArRuumDefaults = true,
        [Description("Footprints smaller than this (m²) are invalid loops. Default 0.1.")] double minimumAreaM2 = 0.1,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["linkInstanceId"]                = linkInstanceId,
            ["linkedElementIds"]              = linkedElementIds ?? [],
            ["includeLoopCoordinates"]        = includeLoopCoordinates,
            ["maxCoordinatePoints"]           = maxCoordinatePoints,
            ["endpointSnapToleranceMm"]       = endpointSnapToleranceMm,
            ["tinySegmentToleranceMm"]        = tinySegmentToleranceMm,
            ["horizontalFaceToleranceDegrees"] = horizontalFaceToleranceDegrees,
            ["levelMatchToleranceMm"]         = levelMatchToleranceMm,
            ["maxResults"]                    = maxResults,
            ["minimumAreaM2"]                 = minimumAreaM2,
            ["roomNameParameter"]             = roomNameParameter,
            ["roomNumberParameter"]           = roomNumberParameter,
            ["storeyParameter"]               = storeyParameter,
            ["areaParameter"]                 = areaParameter,
            ["enableArRuumDefaults"]          = enableArRuumDefaults
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("ifc_preview_space_geometry", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "convert_ifc_spaces_to_rooms"),
     Description(
         "Phase 3 — Converts linked IFC Space elements into native Revit Rooms. " +
         "For each IFC Space: extracts the floor-plan footprint (solid → bottom face → CurveLoop), " +
         "matches to a host Level by elevation, creates Room Separation Lines from the boundary, " +
         "and places a Room at an interior placement point. " +
         "Number and Name are written from IFC metadata using built-in Room fields only " +
         "(no shared parameters, no IFC GUIDs, no Comments, no Extensible Storage). " +
         "Existing Rooms (matched by Number + Name + Level) are never overwritten. " +
         "One failed space never aborts the whole batch — each space has its own transaction. " +
         "Set dryRun=true to validate all spaces without making any model changes. " +
         "duplicateMode: 'skip_existing' (default) skips exact Number+Name+Level matches AND " +
         "Number+Level conflicts (different Name); 'skip_conflicts' is an alias for skip_existing; " +
         "'allow_conflicts' only skips exact matches, permitting creation when Number+Level conflict but Name differs. " +
         "By default, auto-collected elements must have a confirmed IfcSpace type; set " +
         "allowProbableConversion=true to also process probable candidates (with advisory warnings). " +
         "By default, floor-plan views are NOT created automatically; set " +
         "allowCreateMissingBoundaryViews=true to create minimal views when none exist for a Level. " +
         "Recommended workflow: ifc_list_links → ifc_preview_spaces → ifc_preview_space_geometry " +
         "(to identify GeometryReady spaces) → convert_ifc_spaces_to_rooms with dryRun=true " +
         "to confirm → convert_ifc_spaces_to_rooms with dryRun=false to commit.")]
    public async Task<string> ConvertIfcSpacesToRooms(
        [Description("Element id of the RevitLinkInstance to convert from (integer). Obtain from ifc_list_links.")]
        long linkInstanceId,
        [Description("Optional list of linked element IDs to convert. If empty, all IFC Space candidates in the link are processed. Obtain from ifc_preview_space_geometry (status=GeometryReady).")]
        long[]? linkedElementIds = null,
        [Description("Conflict handling: 'skip_existing' (default) skips exact Number+Name+Level matches AND Number+Level conflicts; 'skip_conflicts' is an alias; 'allow_conflicts' only skips exact matches.")]
        string duplicateMode = "skip_existing",
        [Description("Maximum vertical offset (mm) between a space bottom elevation and the matched Level. Default 300 mm.")]
        double levelMatchToleranceMm = 300.0,
        [Description("Endpoint gap below this threshold (mm) is snapped during loop cleanup. Default 3 mm.")]
        double endpointSnapToleranceMm = 3.0,
        [Description("Segments shorter than this threshold (mm) are removed during loop cleanup. Default 1 mm.")]
        double tinySegmentToleranceMm = 1.0,
        [Description("If true, write Room Number and Name from IFC metadata using built-in Room fields only. Default true.")]
        bool setRoomNameAndNumber = true,
        [Description("If true, create Room Separation Lines from the IFC Space footprint before placing the Room. Recommended. Default true.")]
        bool createRoomSeparationLines = true,
        [Description("If true, create Rooms for IFC Spaces with no Name. Default false.")]
        bool allowCreateWithoutName = false,
        [Description("If true, create Rooms for IFC Spaces with no Number. Default false.")]
        bool allowCreateWithoutNumber = false,
        [Description("If true, automatically create a minimal floor-plan view for Levels that have none. Default false — spaces on levels without a view are skipped with status SkippedNoView.")]
        bool allowCreateMissingBoundaryViews = false,
        [Description("If true, also process auto-collected elements that are probable (not confirmed) IFC Spaces. Applies only when linkedElementIds is empty. Default false.")]
        bool allowProbableConversion = false,
        [Description("If true, perform full validation but make no model modifications. Items that pass all checks are returned with status DryRunReady. Default false.")]
        bool dryRun = false,
        [Description("Highest-priority Room Name parameter.")] string? roomNameParameter = null,
        [Description("Highest-priority Room Number parameter.")] string? roomNumberParameter = null,
        [Description("Highest-priority storey parameter.")] string? storeyParameter = null,
        [Description("Highest-priority validation area parameter.")] string? areaParameter = null,
        [Description("Enable AR_Ruum project defaults. Default true.")] bool enableArRuumDefaults = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["linkInstanceId"]                  = linkInstanceId,
            ["linkedElementIds"]                = linkedElementIds ?? [],
            ["duplicateMode"]                   = duplicateMode,
            ["levelMatchToleranceMm"]           = levelMatchToleranceMm,
            ["endpointSnapToleranceMm"]         = endpointSnapToleranceMm,
            ["tinySegmentToleranceMm"]          = tinySegmentToleranceMm,
            ["setRoomNameAndNumber"]            = setRoomNameAndNumber,
            ["createRoomSeparationLines"]       = createRoomSeparationLines,
            ["allowCreateWithoutName"]          = allowCreateWithoutName,
            ["allowCreateWithoutNumber"]        = allowCreateWithoutNumber,
            ["allowCreateMissingBoundaryViews"] = allowCreateMissingBoundaryViews,
            ["allowProbableConversion"]         = allowProbableConversion,
            ["dryRun"]                          = dryRun,
            ["roomNameParameter"]               = roomNameParameter,
            ["roomNumberParameter"]             = roomNumberParameter,
            ["storeyParameter"]                 = storeyParameter,
            ["areaParameter"]                   = areaParameter,
            ["enableArRuumDefaults"]            = enableArRuumDefaults
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("convert_ifc_spaces_to_rooms", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "validate_ifc_space_room_conversion", ReadOnly = true),
     Description(
         "Phase 4 — Compares linked IFC Space elements against existing native Revit Rooms " +
         "using built-in fields only (Level, Number, Name, Location, Area). " +
         "Returns per-space match confidence (High/Medium/Low/Ambiguous/None), " +
         "location and area deltas (mm / %), detected possible renames, geometry changes, " +
         "and missing Rooms. " +
         "Read-only — makes no model changes. " +
         "Confidence levels: High = same Level+Number+Name; " +
         "Medium = same Level + one of Number/Name + location/area within tolerance; " +
         "Low = same Level + location/area only; " +
         "Ambiguous = multiple plausible matches; None = MissingRoom. " +
         "Recommended workflow: run this after convert_ifc_spaces_to_rooms to verify results, " +
         "or to identify stale data after IFC model updates. " +
         "Then use sync_ifc_space_room_data to apply controlled updates.")]
    public async Task<string> ValidateIfcSpaceRoomConversion(
        [Description("Element id of the RevitLinkInstance to validate against (integer). Obtain from ifc_list_links.")]
        long linkInstanceId,
        [Description("Optional list of linked element IDs to validate. If empty, all IFC Space candidates in the link are processed.")]
        long[]? linkedElementIds = null,
        [Description("Maximum vertical offset (mm) for Level matching. Default 300 mm.")]
        double levelMatchToleranceMm = 300.0,
        [Description("Maximum 2D distance (mm) between IFC placement point and Room location for co-location scoring. Default 1000 mm.")]
        double locationToleranceMm = 1000.0,
        [Description("Maximum relative area difference (%) between IFC Space area and Room area for area scoring. Default 10%.")]
        double areaTolerancePercent = 10.0,
        [Description("If true (default), run Phase 2 geometry extraction for precise location/area comparison. If false, use bounding-box approximations.")]
        bool includeGeometryComparison = true,
        [Description("Endpoint snap tolerance for geometry extraction (mm). Default 3 mm.")]
        double endpointSnapToleranceMm = 3.0,
        [Description("Tiny segment removal threshold for geometry extraction (mm). Default 1 mm.")]
        double tinySegmentToleranceMm = 1.0,
        [Description("Maximum number of validation items to return. Default 1000.")]
        int maxResults = 1000,
        [Description("Highest-priority Room Name parameter.")] string? roomNameParameter = null,
        [Description("Highest-priority Room Number parameter.")] string? roomNumberParameter = null,
        [Description("Highest-priority storey parameter.")] string? storeyParameter = null,
        [Description("Highest-priority validation area parameter.")] string? areaParameter = null,
        [Description("Enable AR_Ruum project defaults. Default true.")] bool enableArRuumDefaults = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["linkInstanceId"]            = linkInstanceId,
            ["linkedElementIds"]          = linkedElementIds ?? [],
            ["levelMatchToleranceMm"]     = levelMatchToleranceMm,
            ["locationToleranceMm"]       = locationToleranceMm,
            ["areaTolerancePercent"]      = areaTolerancePercent,
            ["includeGeometryComparison"] = includeGeometryComparison,
            ["endpointSnapToleranceMm"]   = endpointSnapToleranceMm,
            ["tinySegmentToleranceMm"]    = tinySegmentToleranceMm,
            ["maxResults"]                = maxResults,
            ["roomNameParameter"]         = roomNameParameter,
            ["roomNumberParameter"]       = roomNumberParameter,
            ["storeyParameter"]           = storeyParameter,
            ["areaParameter"]             = areaParameter,
            ["enableArRuumDefaults"]      = enableArRuumDefaults
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("validate_ifc_space_room_conversion", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "sync_ifc_space_room_data"),
     Description(
         "Phase 4 — Updates built-in Room Number and/or Name for selected Rooms to match " +
         "their corresponding IFC Space's current metadata. " +
         "Only Room.Number and Room.Name (built-in fields) are written — " +
         "no shared parameters, no IFC GUIDs, no Comments, no Extensible Storage. " +
         "Defaults to dryRun=true. Set dryRun=false only after previewing planned changes. " +
         "Ambiguous matches are always blocked. " +
         "Medium-confidence updates require allowMediumConfidenceUpdates=true. " +
         "Low-confidence updates require allowLowConfidenceUpdates=true (strongly discouraged). " +
         "Each item is updated in its own transaction — one failure never aborts the batch. " +
         "items format: [{linkedElementId, roomId, updateName, updateNumber}]. " +
         "Recommended workflow: validate_ifc_space_room_conversion → " +
         "sync_ifc_space_room_data dryRun=true → sync_ifc_space_room_data dryRun=false.")]
    public async Task<string> SyncIfcSpaceRoomData(
        [Description("Element id of the RevitLinkInstance (integer). Obtain from ifc_list_links.")]
        long linkInstanceId,
        [Description("Array of sync items. Each item: {linkedElementId: long, roomId: long, updateName: bool, updateNumber: bool}. Obtain linkedElementId and roomId from validate_ifc_space_room_conversion results.")]
        object[] items,
        [Description("If true (default), report planned changes without modifying the model. Set false to commit updates.")]
        bool dryRun = true,
        [Description("If true, allow updates for Medium-confidence matches. Default false.")]
        bool allowMediumConfidenceUpdates = false,
        [Description("If true, allow updates for Low-confidence matches. Default false. Strongly discouraged.")]
        bool allowLowConfidenceUpdates = false,
        [Description("Highest-priority Room Name parameter.")] string? roomNameParameter = null,
        [Description("Highest-priority Room Number parameter.")] string? roomNumberParameter = null,
        [Description("Highest-priority storey parameter.")] string? storeyParameter = null,
        [Description("Highest-priority validation area parameter.")] string? areaParameter = null,
        [Description("Enable AR_Ruum project defaults. Default true.")] bool enableArRuumDefaults = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["linkInstanceId"]               = linkInstanceId,
            ["items"]                        = ToJToken(items),
            ["dryRun"]                       = dryRun,
            ["allowMediumConfidenceUpdates"] = allowMediumConfidenceUpdates,
            ["allowLowConfidenceUpdates"]    = allowLowConfidenceUpdates,
            ["roomNameParameter"]            = roomNameParameter,
            ["roomNumberParameter"]          = roomNumberParameter,
            ["storeyParameter"]              = storeyParameter,
            ["areaParameter"]                = areaParameter,
            ["enableArRuumDefaults"]         = enableArRuumDefaults
        };
        args["document"] = document ?? string.Empty;
        var result = await pipeClient.SendAsync("sync_ifc_space_room_data", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Model Graph (routing layer) ───────────────────────────────────────────

    [McpServerTool(Name = "revit_graph_build", ReadOnly = true),
     Description("Builds the model knowledge graph for the open document into a per-model SQLite file. " +
                 "Nodes: element, type, panel, circuit, space, level, workset, sheet, view, link. " +
                 "Edges: fed_by, located_in, hosted_on, type_of, tagged_in, on_sheet, in_workset, on_level, in_link. " +
                 "Loaded linked models are indexed too (ids link:<linkInstanceId>:<elementId>). " +
                 "Writes only the graph file (never the model). Reports node/edge counts and elapsed time. " +
                 "The graph is a routing layer: use it to find ids, then fetch live values by id.")]
    public async Task<string> GraphBuild(
        [Description("Default false (full rebuild). true = re-extract only elements added/changed/deleted since the last build in this Revit session; falls back to a full rebuild when that is not safe and reports why in incremental.fallbackReason.")] bool incremental = false,
        [Description("Maximum model elements to index (safety cap). Default 250000.")] int elementLimit = 250000,
        [Description("Also index elements and rooms of loaded linked models (ids link:<linkInstanceId>:<elementId>). Default true.")] bool includeLinks = true,
        [Description("Maximum linked-model elements to index across all links. Default 100000.")] int linkElementLimit = 100000,
        [Description("Optional shared folder root overriding the graph.sharedFolder config for this call.")] string? sharedFolder = null,
        [Description("Optional explicit database file path overriding folder resolution entirely.")] string? dbPath = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["incremental"]  = incremental,
            ["elementLimit"] = elementLimit,
            ["includeLinks"] = includeLinks,
            ["linkElementLimit"] = linkElementLimit,
            ["sharedFolder"] = sharedFolder ?? string.Empty,
            ["dbPath"]       = dbPath ?? string.Empty
        };
        var result = await pipeClient.SendAsync("revit_graph_build", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_graph_status", ReadOnly = true),
     Description("Reports whether a model graph exists for the open document, where it is stored, built_at, central_version, " +
                 "the current document version, and stale (true/false) with a human-readable reason. " +
                 "Call at session start; when stale is true, rebuild with revit_graph_build or re-verify ids against the live model.")]
    public async Task<string> GraphStatus(
        [Description("Optional shared folder root overriding the graph.sharedFolder config for this call.")] string? sharedFolder = null,
        [Description("Optional explicit database file path overriding folder resolution entirely.")] string? dbPath = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["sharedFolder"] = sharedFolder ?? string.Empty,
            ["dbPath"]       = dbPath ?? string.Empty
        };
        var result = await pipeClient.SendAsync("revit_graph_status", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_graph_query", ReadOnly = true),
     Description("Structured queries against the model graph (no SQL). operation=neighbors (id, rel?, direction? in|out|both, limit?) | " +
                 "find (kind?, category?, level?, workset?, nameContains?, phase?, option?, page?, pageSize?) → ids + names, paginated, hard-capped | " +
                 "path (fromId, toId, maxHops?) → shortest undirected path | " +
                 "subtree (id, rel, depth?, direction? in|out, maxNodes?) e.g. everything fed_by a panel. " +
                 "Kinds: element, type, panel, circuit, space, level, workset, sheet, view. " +
                 "Rels: fed_by, located_in, hosted_on, type_of, tagged_in, on_sheet, in_workset, on_level. " +
                 "Every response carries built_at, central_version, stale and a routing-only note — never quote graph values as facts. " +
                 "read=[parameter names] adds the live values of those parameters for the host elements found (live.values by element id): one call instead of a query plus a live read.")]
    public async Task<string> GraphQuery(
        [Description("neighbors | find | path | subtree")] string operation,
        [Description("Node id for neighbors/subtree (Revit element id as string; worksets use ws:<id>).")] string? id = null,
        [Description("Relationship filter: fed_by, located_in, hosted_on, type_of, tagged_in, on_sheet, in_workset, on_level, in_link. Required for subtree.")] string? rel = null,
        [Description("Edge direction relative to the node: in | out | both. Default both for neighbors, in for subtree.")] string? direction = null,
        [Description("neighbors only: maximum neighbours to return (1-500). Default 100.")] int limit = 100,
        [Description("find only: node kind filter.")] string? kind = null,
        [Description("find only: Revit category name filter (exact, case-insensitive).")] string? category = null,
        [Description("find only: level name filter (exact, case-insensitive).")] string? level = null,
        [Description("find only: workset name filter (exact, case-insensitive).")] string? workset = null,
        [Description("find only: substring of the node name (case-insensitive for ASCII).")] string? nameContains = null,
        [Description("find/neighbors: host (host model only — use before reading results live by id) | links (all linked models) | a link instance id | part of a link name.")] string? link = null,
        [Description("find only: routing parameter name (allowlisted in graph.routingParameters). Alone: nodes that have a value for it.")] string? param = null,
        [Description("find only: exact routing parameter value (case-insensitive); with param, of that parameter.")] string? paramValue = null,
        [Description("find only: substring of a routing parameter value (case-insensitive).")] string? paramContains = null,
        [Description("find only: created phase name (exact, case-insensitive); none = no phase.")] string? phase = null,
        [Description("find only: design option name (exact, case-insensitive); none = main model.")] string? option = null,
        [Description("find only: zero-based page index. Default 0.")] int page = 0,
        [Description("find only: page size (default 100, max 500).")] int pageSize = 100,
        [Description("path only: start node id.")] string? fromId = null,
        [Description("path only: end node id.")] string? toId = null,
        [Description("path only: maximum hops (1-10). Default 6.")] int maxHops = 6,
        [Description("subtree only: traversal depth (1-10). Default 3.")] int depth = 3,
        [Description("subtree only: maximum nodes returned (1-2000). Default 500.")] int maxNodes = 500,
        [Description("find/neighbors/subtree: parameter names (partial match) to read live for the host elements of the result, up to 500 elements. These values are live facts; the graph fields stay routing hints.")] string[]? read = null,
        [Description("Optional shared folder root overriding the graph.sharedFolder config for this call.")] string? sharedFolder = null,
        [Description("Optional explicit database file path overriding folder resolution entirely.")] string? dbPath = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["operation"]    = operation,
            ["id"]           = id ?? string.Empty,
            ["rel"]          = rel ?? string.Empty,
            ["direction"]    = direction ?? string.Empty,
            ["limit"]        = limit,
            ["kind"]         = kind ?? string.Empty,
            ["category"]     = category ?? string.Empty,
            ["level"]        = level ?? string.Empty,
            ["workset"]      = workset ?? string.Empty,
            ["nameContains"] = nameContains ?? string.Empty,
            ["link"]         = link ?? string.Empty,
            ["param"]        = param ?? string.Empty,
            ["paramValue"]   = paramValue ?? string.Empty,
            ["paramContains"] = paramContains ?? string.Empty,
            ["phase"]        = phase ?? string.Empty,
            ["option"]       = option ?? string.Empty,
            ["page"]         = page,
            ["pageSize"]     = pageSize,
            ["fromId"]       = fromId ?? string.Empty,
            ["toId"]         = toId ?? string.Empty,
            ["maxHops"]      = maxHops,
            ["depth"]        = depth,
            ["maxNodes"]     = maxNodes,
            ["read"]         = read ?? [],
            ["sharedFolder"] = sharedFolder ?? string.Empty,
            ["dbPath"]       = dbPath ?? string.Empty
        };
        var result = await pipeClient.SendAsync("revit_graph_query", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_graph_route", ReadOnly = true),
     Description("Start here for element discovery. Give an intent in plain words (\"devices in room 1.12\", \"everything fed by panel JK-1\", \"fire alarm devices on 2. korrus\"); returns the cheapest call plan: graph steps that narrow ids, then a live read by id, plus the graph's freshness (when missing or stale the plan starts with revit_graph_build) and, when enabled, a memory block of the project's matching decisions. Read-only; graph data and memory are hints, never facts.")]
    public async Task<string> GraphRoute(
        [Description("What you want to find, in plain words.")] string intent,
        [Description("Optional category (overrides detection), e.g. 'Fire Alarm Devices'.")] string? category = null,
        [Description("Optional level name (overrides detection).")] string? level = null,
        [Description("Optional room number / panel name / other name to look for.")] string? name = null,
        [Description("Include matching shared-memory entries (when memory.hints is on). Default true.")] bool memoryHint = true,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["intent"] = intent,
            ["category"] = category ?? string.Empty,
            ["level"] = level ?? string.Empty,
            ["name"] = name ?? string.Empty,
            ["memoryHint"] = memoryHint
        };
        var result = await pipeClient.SendAsync("revit_graph_route", args, cancellationToken);
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_graph_summary", ReadOnly = true),
     Description("Summarises the model graph for cheap orientation at session start: node counts per kind, element counts per " +
                 "category/level/workset (count = host model, linked = in linked models), panels with circuit and fed-element " +
                 "counts, orphan circuits (no panel / no elements), and elements with no located_in edge. Includes built_at, central_version, stale and the routing-only note.")]
    public async Task<string> GraphSummary(
        [Description("Maximum rows per count list (1-200). Default 25.")] int topN = 25,
        [Description("Sample ids listed for orphan circuits and unlocated elements (0-200). Default 25.")] int sampleSize = 25,
        [Description("Optional shared folder root overriding the graph.sharedFolder config for this call.")] string? sharedFolder = null,
        [Description("Optional explicit database file path overriding folder resolution entirely.")] string? dbPath = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["topN"]         = topN,
            ["sampleSize"]   = sampleSize,
            ["sharedFolder"] = sharedFolder ?? string.Empty,
            ["dbPath"]       = dbPath ?? string.Empty
        };
        var result = await pipeClient.SendAsync("revit_graph_summary", args, cancellationToken);
        return FormatResult(result);
    }

    // ── Multi-document and link management (#90) ─────────────────────────────────────────────

    // Repeated in ~160 tool schemas: kept short on purpose (each word costs tokens in every tools/list).
    private const string DocumentArgDescription = "Document title or path (revit_list_open_documents); empty = active.";
    private const string ReturnIssueReportDescription =
        "Also return the results as an issue report (data.issueReport) for revit_export_issues and revit_merge_issue_reports. Default false.";

    private const string LinksToReloadDescription =
        "Files to reload from, e.g. [{\"path\":\"C:\\\\in\\\\ARH.ifc\"},{\"path\":\"C:\\\\in\\\\plan.dwg\",\"link\":\"old_plan.dwg\"}]. " +
        "path: full path to a .dwg, .ifc or .rvt file. link (optional): existing link name or type id; without it the file " +
        "is paired with a link of the same type by name.";

    [McpServerTool(Name = "revit_list_open_documents", ReadOnly = true),
     Description("Lists the open Revit project documents (no linked or family documents): title, path, active flag, worksharing state, modified/read-only flags and, with includeLinks=true (default), their DWG/IFC/RVT links (type id, name, path, load status, instance ids). Pass a title or path as 'document' to the document-aware tools to work on a non-active project.")]
    public async Task<string> ListOpenDocuments(
        [Description("Include each document's DWG/IFC/RVT links. Default true.")] bool includeLinks = true,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["includeLinks"] = includeLinks };
        return FormatResult(await pipeClient.SendAsync("revit_list_open_documents", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_activate_document"),
     Description("Makes an open project document the active one in the Revit UI. Only needed for UI-bound tools (selection, active view, revit_select_*); the document-aware tools take 'document' and work without switching.")]
    public async Task<string> ActivateDocument(
        [Description("Document title or full path (required).")] string document,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["document"] = document };
        return FormatResult(await pipeClient.SendAsync("revit_activate_document", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_reload_links_from", ReadOnly = true),
     Description("Previews reloading DWG/IFC/RVT links of a document from files the user gave, WITHOUT changing anything. Returns each file's pairing with an existing link (status matched/ambiguous/unmatched/invalid) and the action. When a pair is ambiguous, show the proposed pairing to the user and call again with 'link' set for each file.")]
    public async Task<string> PreviewReloadLinksFrom(
        [Description(LinksToReloadDescription)] object[] links,
        [Description(DocumentArgDescription)] string? document = null,
        [Description("IFC: auto (default: update in place when the file is the same, otherwise replace), update (in place only), replace (always link the new IFC and delete the old link).")] string ifcMethod = "auto",
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["links"] = ToJToken(links),
            ["document"] = document ?? string.Empty,
            ["ifcMethod"] = ifcMethod
        };
        return FormatResult(await pipeClient.SendAsync("revit_preview_reload_links_from", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_reload_links_from", Destructive = true),
     Description("Reloads DWG/IFC/RVT links of a document (active or not) from new files. Requires approval unless Direct Edit is on (then it runs unattended); run revit_preview_reload_links_from first. Does nothing unless every file pairs unambiguously with a link. DWG/RVT reload in place. IFC from the same file: updated in place. IFC from a new file: a new link is placed like the old one (position, workset, pin, per-view hidden state, overrides) and the old link is deleted, so its ids change. Clears the document's undo history. Save afterwards with revit_save_document.")]
    public async Task<string> ReloadLinksFrom(
        [Description(LinksToReloadDescription)] object[] links,
        [Description(DocumentArgDescription)] string? document = null,
        [Description("IFC: auto (default), update or replace.")] string ifcMethod = "auto",
        [Description("Where a replacing IFC link is placed: matchExisting (default, same position and rotation as the old instances), origin, shared.")] string placement = "matchExisting",
        [Description("Convert the IFC again even when an .ifc.RVT cache newer than the IFC exists. Default false.")] bool regenerateIfcCache = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["links"] = ToJToken(links),
            ["document"] = document ?? string.Empty,
            ["ifcMethod"] = ifcMethod,
            ["placement"] = placement,
            ["regenerateIfcCache"] = regenerateIfcCache
        };
        return FormatResult(await pipeClient.SendAsync("revit_reload_links_from", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_remove_links", ReadOnly = true),
     Description("Previews removing DWG/IFC/RVT links from a document WITHOUT changing anything: each link's type, path, instance ids and the views where an instance is not hidden.")]
    public async Task<string> PreviewRemoveLinks(
        [Description("Link names or type ids (from revit_list_open_documents).")] string[] links,
        [Description(DocumentArgDescription)] string? document = null,
        [Description("Report whether an IFC link's .ifc.RVT cache file would be deleted too. Default false.")] bool deleteIfcCacheFile = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["links"] = links,
            ["document"] = document ?? string.Empty,
            ["deleteIfcCacheFile"] = deleteIfcCacheFile
        };
        return FormatResult(await pipeClient.SendAsync("revit_preview_remove_links", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_remove_links", Destructive = true),
     Description("DESTRUCTIVE: removes DWG/IFC/RVT links (the link type and all its instances) from a document, active or not. Requires approval unless Direct Edit is on (then it runs unattended). Run revit_preview_remove_links first.")]
    public async Task<string> RemoveLinks(
        [Description("Link names or type ids (from revit_list_open_documents).")] string[] links,
        [Description(DocumentArgDescription)] string? document = null,
        [Description("Also delete an IFC link's .ifc.RVT cache file after removal. Default false.")] bool deleteIfcCacheFile = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["links"] = links,
            ["document"] = document ?? string.Empty,
            ["deleteIfcCacheFile"] = deleteIfcCacheFile
        };
        return FormatResult(await pipeClient.SendAsync("revit_remove_links", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_set_link_visibility", ReadOnly = true),
     Description("Previews turning DWG/IFC/RVT links on or off in Visibility/Graphics WITHOUT changing anything. Per view: owner (view or template), before → after, or skipped with the reason (e.g. controlled by a view template).")]
    public async Task<string> PreviewSetLinkVisibility(
        [Description("Link names or type ids.")] string[] links,
        [Description("true = turn on, false = turn off.")] bool visible,
        [Description(DocumentArgDescription)] string? document = null,
        [Description("Views to change.")] long[]? viewIds = null,
        [Description("Change every plan, section, elevation, 3D, detail and drafting view.")] bool allViews = false,
        [Description("View templates to change directly (DWG links only).")] long[]? viewTemplateIds = null,
        [Description("When a view's imported-category visibility is controlled by its view template, change the template (affects every view using it). Default false = skip such views.")] bool applyToTemplates = false,
        CancellationToken cancellationToken = default)
    {
        return FormatResult(await pipeClient.SendAsync("revit_preview_set_link_visibility",
            LinkVisibilityArgs(links, visible, document, viewIds, allViews, viewTemplateIds, applyToTemplates), cancellationToken));
    }

    [McpServerTool(Name = "revit_set_link_visibility"),
     Description("Turns DWG/IFC/RVT links on or off in Visibility/Graphics without removing them, in a document (active or not). DWG: the link's Imported Categories entry per view, or the view template with applyToTemplates=true. IFC/RVT: hides/unhides the link instances per view. Requires approval; run revit_preview_set_link_visibility first.")]
    public async Task<string> SetLinkVisibility(
        [Description("Link names or type ids.")] string[] links,
        [Description("true = turn on, false = turn off.")] bool visible,
        [Description(DocumentArgDescription)] string? document = null,
        [Description("Views to change.")] long[]? viewIds = null,
        [Description("Change every plan, section, elevation, 3D, detail and drafting view.")] bool allViews = false,
        [Description("View templates to change directly (DWG links only).")] long[]? viewTemplateIds = null,
        [Description("When a view's imported-category visibility is controlled by its view template, change the template (affects every view using it). Default false = skip such views.")] bool applyToTemplates = false,
        CancellationToken cancellationToken = default)
    {
        return FormatResult(await pipeClient.SendAsync("revit_set_link_visibility",
            LinkVisibilityArgs(links, visible, document, viewIds, allViews, viewTemplateIds, applyToTemplates), cancellationToken));
    }

    private static Dictionary<string, object?> LinkVisibilityArgs(
        string[] links, bool visible, string? document, long[]? viewIds, bool allViews, long[]? viewTemplateIds, bool applyToTemplates) => new()
    {
        ["links"] = links,
        ["visible"] = visible,
        ["document"] = document ?? string.Empty,
        ["viewIds"] = viewIds ?? [],
        ["allViews"] = allViews,
        ["viewTemplateIds"] = viewTemplateIds ?? [],
        ["applyToTemplates"] = applyToTemplates
    };

    [McpServerTool(Name = "revit_save_document"),
     Description("Saves an open project document (active or not), or every open project document with all=true. A workshared local is saved locally only — use revit_sync_with_central to synchronize. Skips read-only, detached, never-saved and (with onlyModified=true, default) unchanged documents and reports why.")]
    public async Task<string> SaveDocument(
        [Description(DocumentArgDescription)] string? document = null,
        [Description("Save every open project document.")] bool all = false,
        [Description("Skip documents without unsaved changes. Default true.")] bool onlyModified = true,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["document"] = document ?? string.Empty,
            ["all"] = all,
            ["onlyModified"] = onlyModified
        };
        return FormatResult(await pipeClient.SendAsync("revit_save_document", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_sync_with_central", Destructive = true),
     Description("Synchronizes a workshared document (active or not), or every open workshared document with all=true, with central. Always requires manual approval — cannot be bypassed by Direct Edit.")]
    public async Task<string> SyncWithCentral(
        [Description(DocumentArgDescription)] string? document = null,
        [Description("Synchronize every open workshared document.")] bool all = false,
        [Description("Synchronize comment.")] string? comment = null,
        [Description("Relinquish all borrowed elements and worksets. Default true.")] bool relinquishAll = true,
        [Description("Save the local file before and after synchronizing. Default true.")] bool saveLocal = true,
        [Description("Compact the central model. Default false.")] bool compact = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["document"] = document ?? string.Empty,
            ["all"] = all,
            ["comment"] = comment ?? string.Empty,
            ["relinquishAll"] = relinquishAll,
            ["saveLocal"] = saveLocal,
            ["compact"] = compact
        };
        return FormatResult(await pipeClient.SendAsync("revit_sync_with_central", args, cancellationToken));
    }

    // ── Elements and their Rooms ──────────────────────────────────────────────────────────────────────────

    [McpServerTool(Name = "revit_get_element_rooms", ReadOnly = true),
     Description("Finds the Revit Room each element belongs to (host model), for grouping devices by room or apartment. Per element: room (FamilyInstance.Room for the phase) and roomAtOffset (the room at a point offsetMm in front of the element, along its facing direction, tested 1 ft above its level). When FamilyInstance.Room is empty the room comes from the element's own point on plan (method GetRoomAtPoint; devices above or below the room height), then from the offset point (GetRoomAtPoint+offset; wall-mounted devices on a boundary), then from the point behind it (opposite); roomBehind is the room at the same distance behind it. conflict=true when room and roomAtOffset are two different rooms; that is not an error by itself: families differ in which way they face, so compare roomAtOffset and roomBehind across a model first (where the back is always a room, devices face into their wall and room/roomBehind is the right one). Elements from elementIds, categories, useSelection, narrowed by level. Returns a summary (total, found, withoutRoom, conflicts) and paged elements.")]
    public async Task<string> GetElementRooms(
        [Description("Element ids to check.")] long[]? elementIds = null,
        [Description("Category names, e.g. ['Electrical Fixtures','Lighting Fixtures','Lighting Devices','Electrical Equipment'].")] string[]? categories = null,
        [Description("Only elements on this level (element id).")] long levelId = 0,
        [Description("Only elements on this level (name). Alternative to levelId.")] string? levelName = null,
        [Description("Also check the elements selected in Revit.")] bool useSelection = false,
        [Description("How far in front of the element the second point is tested, in mm. Default 200.")] double offsetMm = 200,
        [Description("Phase name. Default: the document's last phase.")] string? phaseName = null,
        [Description("Max elements to read. Default 5000.")] int limit = 5000,
        [Description("Page size, 1-500. Default 100.")] int pageSize = -1,
        [Description("Zero-based page index.")] int page = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["elementIds"] = elementIds ?? [],
            ["categories"] = categories ?? [],
            ["levelId"] = levelId,
            ["levelName"] = levelName ?? string.Empty,
            ["useSelection"] = useSelection,
            ["offsetMm"] = offsetMm,
            ["phaseName"] = phaseName ?? string.Empty,
            ["limit"] = limit,
            ["pageSize"] = pageSize,
            ["page"] = page
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_get_element_rooms", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_get_room_boundaries", ReadOnly = true),
     Description("Returns the real outline of host-model Rooms as boundary loops in mm (first loop = outer boundary, the rest = holes; arcs tessellated), with number, name, level, areaM2 and location point. Correct for L-shaped and rotated rooms, unlike a bounding box. boundaryLocation: Finish (default), Center, CoreBoundary or CoreCenter. Unplaced and unenclosed rooms come in a separate 'unplaced' list. Lighter than revit_get_room_geometry, which also reads doors, windows, ceilings and linked models.")]
    public async Task<string> GetRoomBoundaries(
        [Description("Room element ids. Empty = every room (of the level, when one is given).")] long[]? roomIds = null,
        [Description("Only rooms on this level (element id).")] long levelId = 0,
        [Description("Only rooms on this level (name). Alternative to levelId.")] string? levelName = null,
        [Description("Finish (default) | Center | CoreBoundary | CoreCenter.")] string boundaryLocation = "Finish",
        [Description("Include areaM2. Default true.")] bool includeArea = true,
        [Description("Max rooms to read. Default 1000.")] int limit = 1000,
        [Description("Page size, 1-500. Default 100.")] int pageSize = -1,
        [Description("Zero-based page index.")] int page = 0,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["roomIds"] = roomIds ?? [],
            ["levelId"] = levelId,
            ["levelName"] = levelName ?? string.Empty,
            ["boundaryLocation"] = boundaryLocation,
            ["includeArea"] = includeArea,
            ["limit"] = limit,
            ["pageSize"] = pageSize,
            ["page"] = page
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_get_room_boundaries", args, cancellationToken));
    }

    // ── Model pages: a generated HTML report the user can work from without the agent ─────────────────────

    [McpServerTool(Name = "revit_publish_page", ReadOnly = true),
     Description("Publishes HTML you generated from the active model (a report, check list, overview table) as a local page and opens it in the user's browser. On that page the user selects and zooms to elements in Revit, sees current parameter values and edits them — without you, so follow-up look-ups and small fixes cost no tokens. Use it whenever you hand the user a list of model elements they will want to go through. " +
                 "Markup: data-revit-id=\"<elementId>\" (or several ids separated by commas) on each row/card/item — a click selects and zooms to them; data-revit-param=\"<exact parameter name>\" on a cell inside such a row — its text is replaced by the element's current value on load and on Refresh, highlighted when it differs from what you wrote, and editable by double click when it is a writable instance parameter (the write needs the user's approval in Revit unless Direct Edit is on); data-revit-readonly on a cell, row or table switches editing off there; data-revit-select-all (optionally =\"<css selector>\") on a button — selects every visible element on the page or inside the selector. Your own scripts may call revit.select(ids, {zoom}), revit.values(ids, parameterNames), revit.set([{id, parameter, value}]) and revit.refresh() (after adding rows). " +
                 "Tables: a <table> with a header row whose body rows carry data-revit-id automatically gets a search box, per-column filters, sorting by header click, grouping by a column and 'select shown in Revit' — so put the elements in one plain table (one <tbody>, no rowspan/colspan, one fact per column) and do not write your own filter or sort scripts; data-sort=\"<value>\" on a cell gives the value to sort by, data-revit-tools=\"none\" on the table opts out. " +
                 "Look: a default theme (EULE style, light and black dark mode, with a top bar) is applied to plain HTML, so write semantic markup and no colours of your own: <main>, h1/h2, <table> with <thead>, <button> (class ghost for secondary), and the classes card, grid (of cards), stat (big number), toolbar, badge (+ ok | warn | bad), muted, num (right-aligned cell). Custom CSS should use the variables --text, --muted, --accent, --card, --stroke, --bg, --ok, --warn, --bad so it follows light/dark. " +
                 "The page must be self-contained: inline CSS and JS only, no CDN scripts, fonts or remote images (other origins are blocked). Set <html lang=\"et\"> for Estonian helper texts. The page is bound to the active model and works on this computer while Revit runs. Returns the url and pageId.")]
    public async Task<string> PublishPage(
        [Description("Page title, shown in the page list.")] string title,
        [Description("The full HTML document. Alternative to htmlPath.")] string? html = null,
        [Description("Path to an .html file you wrote on this computer (max 2 MB). Preferred for large pages. Alternative to html.")] string? htmlPath = null,
        [Description("Id of a page published earlier: replaces it and keeps its link. Empty = a new page.")] string? pageId = null,
        [Description("Open the page in the user's browser. Default true.")] bool open = true,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["title"] = title,
            ["html"] = html ?? string.Empty,
            ["htmlPath"] = htmlPath ?? string.Empty,
            ["pageId"] = pageId ?? string.Empty,
            ["open"] = open
        };
        return FormatResult(await pipeClient.SendAsync("revit_publish_page", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_list_pages", ReadOnly = true),
     Description("Lists the model pages published with revit_publish_page: pageId, title, model, whether it belongs to the active model, last update and url. revit_remove_page deletes one.")]
    public async Task<string> ListPages(CancellationToken cancellationToken = default)
        => FormatResult(await pipeClient.SendAsync("revit_list_pages", new Dictionary<string, object?>(), cancellationToken));

    [McpServerTool(Name = "revit_remove_page"),
     Description("Deletes one published model page; its link stops working. The model is not changed; no approval.")]
    public async Task<string> RemovePage(
        [Description("Page id from revit_list_pages.")] string pageId,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["pageId"] = pageId };
        return FormatResult(await pipeClient.SendAsync("revit_remove_page", args, cancellationToken));
    }

    // ── Shared memory: durable decisions and corrections every colleague's agent can recall ───────────────

    [McpServerTool(Name = "revit_memory_recall", ReadOnly = true),
     Description("Searches the project's shared memory and the user's personal memory for decisions, preferences and corrections relevant to a task (which tag type, height or naming rule this project uses, and why). Call it before a write. " +
                 "Returns ranked entries: key, value, reason, state, stale (written against an earlier model version). Hints only: verify live.")]
    public async Task<string> MemoryRecall(
        [Description("What you are about to do, e.g. \"detector tag type\".")] string query,
        [Description("all (default), project, company or personal.")] string scope = "all",
        [Description("Only entries carrying all of these tags.")] string[]? tags = null,
        [Description("Maximum entries, default 5, max 20.")] int limit = 5,
        [Description("Also return retired (superseded) entries.")] bool includeRetired = false,
        [Description("Project root. Optional: found above the model file.")] string? projectRoot = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["query"] = query,
            ["scope"] = scope,
            ["tags"] = tags ?? [],
            ["limit"] = limit,
            ["includeRetired"] = includeRetired,
            ["projectRoot"] = projectRoot ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_memory_recall", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_memory_remember"),
     Description("Stores one durable note at task end: a user correction, a decision and its reason, or an exception to a rule — never a session summary or model data (ids, counts, values). " +
                 "scope=project (default) shares it with the project after the user's approval in Revit; personal = this user only; company = a proposal for an administrator. Same key: same value reaffirms, a new value replaces (old kept as history). Max 400 characters each.")]
    public async Task<string> MemoryRemember(
        [Description("Topic path, e.g. \"tags/detector-tag-type\"; tier and project are added.")] string key,
        [Description("The decision or correction itself.")] string value,
        [Description("Why: the requirement, standard or user statement behind it.")] string reason,
        [Description("project (default, approval), personal or company (proposal).")] string scope = "project",
        [Description("Up to 8 short tags.")] string[]? tags = null,
        [Description("EP, PP, TP or TJ. Empty = all stages.")] string? stage = null,
        [Description("agent (default) or human (the user said it).")] string source = "agent",
        [Description("Personal scope only: applies in every project, not just this one.")] bool anyProject = false,
        [Description("Ids of recalled entries this note relied on (counts them as useful).")] string[]? basedOn = null,
        [Description("Project root. Optional: found above the model file.")] string? projectRoot = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["key"] = key,
            ["value"] = value,
            ["reason"] = reason,
            ["scope"] = scope,
            ["tags"] = tags ?? [],
            ["stage"] = stage ?? string.Empty,
            ["source"] = source,
            ["anyProject"] = anyProject,
            ["basedOn"] = basedOn ?? [],
            ["projectRoot"] = projectRoot ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_memory_remember", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_memory_list", ReadOnly = true),
     Description("Lists the open project's memory entries, the company's and the user's personal ones, newest first, with state (and why: lifecycle), source (observed = learned from usage), author, counters, flags (flip-flop = people disagree) and staleness, plus where each tier is stored. Use it to review memory; use revit_memory_recall to search it.")]
    public async Task<string> MemoryList(
        [Description("all (default), project, company or personal.")] string scope = "all",
        [Description("candidate, confirmed, dormant, retired or all. Default: everything except retired.")] string? state = null,
        [Description("Only entries carrying all of these tags.")] string[]? tags = null,
        [Description("Entries to skip, for paging.")] int offset = 0,
        [Description("Maximum entries, default 25, max 100.")] int limit = 25,
        [Description("Project root. Optional: found above the model file.")] string? projectRoot = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["scope"] = scope,
            ["state"] = state ?? string.Empty,
            ["tags"] = tags ?? [],
            ["offset"] = offset,
            ["limit"] = limit,
            ["projectRoot"] = projectRoot ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_memory_list", args, cancellationToken));
    }

    // ── Circuit arcs: detail arcs between a circuit's devices, instead of Revit wires ─────────────────────

    [McpServerTool(Name = "revit_preview_draw_circuit_arcs", ReadOnly = true),
     Description("Previews drawing the links between the devices of electrical circuits in a plan view (a stand-in for Revit wires) WITHOUT changing anything. Per circuit: devices on the circuit, devices visible in the view, the arcs that would join them (from, to, length) and earlier arcs that would be replaced.")]
    public async Task<string> PreviewDrawCircuitArcs(
        [Description("Circuit element ids.")] long[]? circuitIds = null,
        [Description("Draw every circuit of this panel (element id or name). Can be combined with circuitIds.")] string? panel = null,
        [Description("Plan view element id. 0 = the active view.")] long viewId = 0,
        [Description("chain (default): each device to the nearest one not joined yet, starting nearest the panel. tree: shortest total length, with branches.")] string mode = "chain",
        [Description("Arc height as a fraction of the distance between the two devices. Default 0.2.")] double bulge = 0.2,
        [Description("Which side the arcs bulge to, looking from one device to the next: left (default), right or alternate.")] string side = "left",
        [Description("Line style name for the arcs. Default style when empty.")] string? lineStyle = null,
        [Description("Also join the panel to the first device when the panel is visible in the view. Default false.")] bool connectToPanel = false,
        [Description("Devices closer together than this (stacked symbols) get no arc between them. Default 100 mm.")] double minDistanceMm = 100,
        [Description("Delete the arcs drawn earlier for the same circuit in this view. Default true.")] bool replaceExisting = true,
        [Description("Also draw a home run: a short open-ended arc from the device nearest the panel, pointing at the panel. Circuits with a single device in the view get only this. Default false.")] bool homeRun = false,
        [Description("Length of the home run in mm (never more than 80 % of the way to the panel). Default 900.")] double homeRunLengthMm = 900,
        [Description("Which side the home run bulges to, looking from the device to the panel: right (default) or left.")] string homeRunSide = "right",
        [Description("What to draw: auto (default: Revit wires for lighting circuits, three-point splines for sockets and everything else), spline, arc or wire.")] string curve = "auto",
        [Description("Wire type name for Revit wires. Default: the circuit's own wire type, else the project's first.")] string? wireType = null,
        [Description("Shape of Revit wires: arc (default) or chamfer.")] string wiring = "arc",
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildCircuitArcArgs(circuitIds, panel, viewId, mode, bulge, side, lineStyle, connectToPanel, minDistanceMm, replaceExisting);
        args["homeRun"] = homeRun;
        args["homeRunLengthMm"] = homeRunLengthMm;
        args["homeRunSide"] = homeRunSide;
        args["curve"] = curve;
        args["wireType"] = wireType ?? string.Empty;
        args["wiring"] = wiring;
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_preview_draw_circuit_arcs", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_draw_circuit_arcs"),
     Description("Draws the links between the devices of electrical circuits in a plan view: by default Revit wires on lighting circuits and three-point detail splines on sockets and other devices (curve = auto | spline | arc | wire). Requires approval; one transaction, reversible with Undo. Only devices visible in the view are joined. Each arc is marked with its circuit, so drawing a circuit again replaces its arcs in that view. Run revit_preview_draw_circuit_arcs first.")]
    public async Task<string> DrawCircuitArcs(
        [Description("Circuit element ids.")] long[]? circuitIds = null,
        [Description("Draw every circuit of this panel (element id or name). Can be combined with circuitIds.")] string? panel = null,
        [Description("Plan view element id. 0 = the active view.")] long viewId = 0,
        [Description("chain (default): each device to the nearest one not joined yet, starting nearest the panel. tree: shortest total length, with branches.")] string mode = "chain",
        [Description("Arc height as a fraction of the distance between the two devices. Default 0.2.")] double bulge = 0.2,
        [Description("Which side the arcs bulge to, looking from one device to the next: left (default), right or alternate.")] string side = "left",
        [Description("Line style name for the arcs. Default style when empty.")] string? lineStyle = null,
        [Description("Also join the panel to the first device when the panel is visible in the view. Default false.")] bool connectToPanel = false,
        [Description("Devices closer together than this (stacked symbols) get no arc between them. Default 100 mm.")] double minDistanceMm = 100,
        [Description("Delete the arcs drawn earlier for the same circuit in this view. Default true.")] bool replaceExisting = true,
        [Description("Also draw a home run: a short open-ended arc from the device nearest the panel, pointing at the panel. Circuits with a single device in the view get only this. Default false.")] bool homeRun = false,
        [Description("Length of the home run in mm (never more than 80 % of the way to the panel). Default 900.")] double homeRunLengthMm = 900,
        [Description("Which side the home run bulges to, looking from the device to the panel: right (default) or left.")] string homeRunSide = "right",
        [Description("What to draw: auto (default: Revit wires for lighting circuits, three-point splines for sockets and everything else), spline, arc or wire.")] string curve = "auto",
        [Description("Wire type name for Revit wires. Default: the circuit's own wire type, else the project's first.")] string? wireType = null,
        [Description("Shape of Revit wires: arc (default) or chamfer.")] string wiring = "arc",
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildCircuitArcArgs(circuitIds, panel, viewId, mode, bulge, side, lineStyle, connectToPanel, minDistanceMm, replaceExisting);
        args["homeRun"] = homeRun;
        args["homeRunLengthMm"] = homeRunLengthMm;
        args["homeRunSide"] = homeRunSide;
        args["curve"] = curve;
        args["wireType"] = wireType ?? string.Empty;
        args["wiring"] = wiring;
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_draw_circuit_arcs", args, cancellationToken));
    }

    private static Dictionary<string, object?> BuildCircuitArcArgs(long[]? circuitIds, string? panel, long viewId, string mode, double bulge,
        string side, string? lineStyle, bool connectToPanel, double minDistanceMm, bool replaceExisting) =>
        new()
        {
            ["circuitIds"] = circuitIds ?? [],
            ["panel"] = panel ?? string.Empty,
            ["viewId"] = viewId,
            ["mode"] = mode,
            ["bulge"] = bulge,
            ["side"] = side,
            ["lineStyle"] = lineStyle ?? string.Empty,
            ["connectToPanel"] = connectToPanel,
            ["minDistanceMm"] = minDistanceMm,
            ["replaceExisting"] = replaceExisting
        };

    // ── PanelSchematics plugin data (rows, empty rows, Extensible Storage) ────────────────────────────────

    private const string PanelArgDescription = "The panel: element id or exact name of the electrical equipment.";

    private const string StateTokenDescription =
        "stateToken from the preview. When given, the write is refused if the stored data changed since the preview.";

    private const string EmptyRowOperationsDescription =
        "Operations, applied in order, e.g. [{\"action\":\"add\",\"reaNr\":12,\"insert\":true,\"values\":{\"GroupNr\":\"F12\",\"GroupName\":\"Reserv\",\"CircuitBreaker\":\"C16\",\"CircuitPhase\":\"1\"}}," +
        "{\"action\":\"update\",\"uniqueId\":\"<row UniqueId>\",\"values\":{\"Symbol\":\"Kaitselüliti\"}},{\"action\":\"remove\",\"uniqueId\":\"<row UniqueId>\"}]. " +
        "action: add, update or remove. uniqueId (or reaNr) selects the row for update/remove. add: reaNr is where the row goes (omitted = end of the table); " +
        "insert=true moves the rows from that number on down by one when it is taken. values: row fields (ReaNr, GroupNr, GroupName, KlemmiNr, " +
        "Symbol, WireTypeName, CircuitBreaker, CircuitPhase, Samm, Rikkevooluga, ApparentLoad, LisaKW, IsChecked; see revit_panelschematics_guide).";

    private const string CircuitRowsDescription =
        "Circuit rows, e.g. [{\"circuitId\":123456,\"values\":{\"GroupNr\":\"F3\",\"GroupName\":\"Valgustus\",\"CircuitBreaker\":\"B10\",\"Rikkevooluga\":\"Jah\"}}]. " +
        "values: row fields a circuit has (ReaNr, GroupNr, GroupName, KlemmiNr, Symbol, WireTypeName, CircuitBreaker, CircuitPhase, Samm, Rikkevooluga, " +
        "ApparentLoad, LisaKW). Only the given fields are written.";

    private const string PanelDataDescription =
        "Per-panel values, e.g. [{\"panel\":\"JK-1\",\"metadata\":{\"EA_2\":\"IP 44\",\"ET_2\":\"63\"},\"uheaegsustegur\":0.8,\"pingelang\":1.5," +
        "\"cableLengthOverrideM\":42,\"horizontal\":true,\"colorLabelId\":\"ab12cd34\",\"schematicViewId\":987654}]. Each entry needs 'panel' (id or name) and any of: " +
        "metadata (keys ET_1..ET_7, EA_1..EA_8, KT_1..KT_3, TT_1..TT_2; empty value removes), uheaegsustegur (0..1), pingelang (%), cableLengthOverrideM, " +
        "cableLengthOriginalM, clearCableLengthOverride, horizontal, colorLabelId (empty clears), infoDetailItemId, clearInfoLink, schematicViewId (a plan view).";

    private const string RowGroupsDescription =
        "The complete wanted list of groups, e.g. [{\"parent\":\"C:<circuit UniqueId>\",\"dependents\":[\"E:<empty row UniqueId>\",\"123456\"]}]; [] removes all. " +
        "id: an existing group's id (omit for a new group). parent and dependents: a row identity from revit_panelschematics_get_panel_table, a circuit's " +
        "element id or an empty row's uniqueId. links (optional): element ids or UniqueIds of 2D elements that move with the parent's symbol.";

    [McpServerTool(Name = "revit_panelschematics_guide", ReadOnly = true),
     Description("How the PanelSchematics plugin (Kilbiskeemid, panel schematics) stores its data: the row fields, which circuit / connected-element / detail-item parameter each field is written to, its Extensible Storage stores, the panel metadata keys and the rules for changing them. Read this before any other revit_panelschematics_* tool.")]
    public async Task<string> PanelSchematicsGuide(
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_guide",
            new Dictionary<string, object?> { ["document"] = document ?? string.Empty }, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_get_panel_table", ReadOnly = true),
     Description("A panel's PanelSchematics table: its circuits and its empty rows merged in Rea nr order, each with its values, identity (for row groups), row id and detail-item count. Without 'panel' it lists the panels that have rows. Circuit values are live parameters; empty-row values come from the panel's Extensible Storage.")]
    public async Task<string> PanelSchematicsGetPanelTable(
        [Description(PanelArgDescription + " Empty = list the panels that have rows.")] string? panel = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["panel"] = panel ?? string.Empty };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_get_panel_table", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_get_data", ReadOnly = true),
     Description("Everything the PanelSchematics plugin stores in Extensible Storage besides the rows. Per panel: title-page metadata, Üheaegsustegur, Pingelang, cable-length override, orientation, colour label, info detail item, schematic view record and row groups. For the project: main panel, colour labels and the cable/symbol picker histories.")]
    public async Task<string> PanelSchematicsGetData(
        [Description(PanelArgDescription + " Empty = every panel that has data.")] string? panel = null,
        [Description("Also list panels that have no stored data. Default false when no panel is given.")] bool includePanelsWithoutData = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["panel"] = panel ?? string.Empty };
        if (includePanelsWithoutData) args["includePanelsWithoutData"] = true;
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_get_data", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_read_drawing", ReadOnly = true),
     Description("Reads the panel-schematic symbols drawn in one or more views (drafting views or plans): every detail item the view owns with its family, type, position in mm, the symbol names that family and type stand for, and the row values on it (Rea Nr, Group Nr, Group Name, Sümbol, Circuit Breaker, kW, ...). Use it to copy the layout of an existing schematic into a panel's table with the empty-row and circuit-row tools.")]
    public async Task<string> PanelSchematicsReadDrawing(
        [Description("View names or element ids, e.g. [\"EL-7-JK-C1\",\"EL-7-JK-C2\"].")] string[] views,
        [Description("Also return detail items that are not row symbols (frames, headers, title pages). Default false.")] bool includeNonRowItems = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["views"] = views, ["includeNonRowItems"] = includeNonRowItems };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_read_drawing", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_preview_edit_empty_rows", ReadOnly = true),
     Description("Previews adding, changing or removing PanelSchematics empty rows (rows without a Revit circuit) of a panel WITHOUT changing anything. Returns every row's fields before and after, circuits renumbered by an insert, detail-item parameters that would follow and a stateToken for the write.")]
    public async Task<string> PanelSchematicsPreviewEditEmptyRows(
        [Description(PanelArgDescription)] string panel,
        [Description(EmptyRowOperationsDescription)] object[] operations,
        [Description("Also update the schematic detail items of changed rows. Default true.")] bool updateDetailItems = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panel"] = panel,
            ["operations"] = ToJToken(operations),
            ["updateDetailItems"] = updateDetailItems
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_preview_edit_empty_rows", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_edit_empty_rows", Destructive = true),
     Description("Adds, changes or removes PanelSchematics empty rows of a panel in its Extensible Storage. Requires approval. The stored JSON is edited in place (other rows and unknown fields are kept), Rea nr stays unique across circuits and empty rows, a backup is written first, and the result is read back. Refused while the plugin's Kilbiskeemid window is open. Run revit_panelschematics_preview_edit_empty_rows first.")]
    public async Task<string> PanelSchematicsEditEmptyRows(
        [Description(PanelArgDescription)] string panel,
        [Description(EmptyRowOperationsDescription)] object[] operations,
        [Description("Also update the schematic detail items of changed rows. Default true.")] bool updateDetailItems = true,
        [Description(StateTokenDescription)] string? expectedStateToken = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panel"] = panel,
            ["operations"] = ToJToken(operations),
            ["updateDetailItems"] = updateDetailItems,
            ["expectedStateToken"] = expectedStateToken ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_edit_empty_rows", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_preview_set_circuit_rows", ReadOnly = true),
     Description("Previews writing PanelSchematics row values to electrical circuits WITHOUT changing anything. Per row field: the parameter on the circuit, on its connected elements and on its schematic detail items, with before/after and status (set, unchanged, missing, readOnly, invalid), and the drawn rows that then need Kirjuta + Joonista (needsRedraw). Returns a stateToken for the write.")]
    public async Task<string> PanelSchematicsPreviewSetCircuitRows(
        [Description(CircuitRowsDescription)] object[] rows,
        [Description("Mirror Rea Nr, Group Name, Group Nr, Circuit Breaker and Kaabel to the elements on the circuit. Default true.")] bool updateConnectedElements = true,
        [Description("Update the row's schematic detail items (matched by the 'id' parameter). Default true.")] bool updateDetailItems = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["rows"] = ToJToken(rows),
            ["updateConnectedElements"] = updateConnectedElements,
            ["updateDetailItems"] = updateDetailItems
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_preview_set_circuit_rows", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_set_circuit_rows", Destructive = true),
     Description("Writes PanelSchematics row values to electrical circuits the way the plugin's Kirjuta does. Requires approval. Each field goes to the plugin's parameter on the circuit and is mirrored to the connected elements and the row's schematic detail items (not Rea Nr or Sümbol: the plugin redraws from them); only the given fields are touched, Rea nr stays unique in the panel, a backup is written first. To reorder rows use revit_panelschematics_move_rows. Refused while the plugin's Kilbiskeemid window is open. Run revit_panelschematics_preview_set_circuit_rows first.")]
    public async Task<string> PanelSchematicsSetCircuitRows(
        [Description(CircuitRowsDescription)] object[] rows,
        [Description("Mirror Rea Nr, Group Name, Group Nr, Circuit Breaker and Kaabel to the elements on the circuit. Default true.")] bool updateConnectedElements = true,
        [Description("Update the row's schematic detail items (matched by the 'id' parameter). Default true.")] bool updateDetailItems = true,
        [Description(StateTokenDescription)] string? expectedStateToken = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["rows"] = ToJToken(rows),
            ["updateConnectedElements"] = updateConnectedElements,
            ["updateDetailItems"] = updateDetailItems,
            ["expectedStateToken"] = expectedStateToken ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_set_circuit_rows", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_preview_set_panel_data", ReadOnly = true),
     Description("Previews changing the PanelSchematics data kept per panel and for the project WITHOUT changing anything: title-page metadata, Üheaegsustegur, Pingelang, cable-length override, orientation, colour label, info detail item, schematic view, main panel and colour labels. Returns every value before and after and a stateToken for the write.")]
    public async Task<string> PanelSchematicsPreviewSetPanelData(
        [Description(PanelDataDescription)] object[]? panels = null,
        [Description("The project's main panel: element id or name; 'none' clears it. Empty = unchanged.")] string? mainPanel = null,
        [Description("Colour labels to add or change, e.g. [{\"hex\":\"#4CAF50\",\"label\":\"Korrus 1\"},{\"id\":\"ab12cd34\",\"label\":\"Uus nimi\"}]. Without id a new label is made.")] object[]? colorLabels = null,
        [Description("Ids of colour labels to remove; they are also cleared from the panels that use them.")] string[]? removeColorLabelIds = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panels"] = ToJToken(panels),
            ["mainPanel"] = mainPanel ?? string.Empty,
            ["colorLabels"] = ToJToken(colorLabels),
            ["removeColorLabelIds"] = removeColorLabelIds ?? []
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_preview_set_panel_data", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_set_panel_data", Destructive = true),
     Description("Writes the PanelSchematics data kept per panel and for the project to Extensible Storage. Requires approval. Only the given values change and everything else in each store is kept; a backup is written first and the result is read back. Refused while the plugin's Kilbiskeemid window is open. Run revit_panelschematics_preview_set_panel_data first.")]
    public async Task<string> PanelSchematicsSetPanelData(
        [Description(PanelDataDescription)] object[]? panels = null,
        [Description("The project's main panel: element id or name; 'none' clears it. Empty = unchanged.")] string? mainPanel = null,
        [Description("Colour labels to add or change, e.g. [{\"hex\":\"#4CAF50\",\"label\":\"Korrus 1\"},{\"id\":\"ab12cd34\",\"label\":\"Uus nimi\"}]. Without id a new label is made.")] object[]? colorLabels = null,
        [Description("Ids of colour labels to remove; they are also cleared from the panels that use them.")] string[]? removeColorLabelIds = null,
        [Description(StateTokenDescription)] string? expectedStateToken = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panels"] = ToJToken(panels),
            ["mainPanel"] = mainPanel ?? string.Empty,
            ["colorLabels"] = ToJToken(colorLabels),
            ["removeColorLabelIds"] = removeColorLabelIds ?? [],
            ["expectedStateToken"] = expectedStateToken ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_set_panel_data", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_preview_set_row_groups", ReadOnly = true),
     Description("Previews replacing the PanelSchematics row groups of a panel (a parent row with dependent rows that move together) WITHOUT changing anything. Returns the groups stored now, the groups that would be stored and a stateToken for the write.")]
    public async Task<string> PanelSchematicsPreviewSetRowGroups(
        [Description(PanelArgDescription)] string panel,
        [Description(RowGroupsDescription)] object[] groups,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["panel"] = panel, ["groups"] = ToJToken(groups) };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_preview_set_row_groups", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_set_row_groups", Destructive = true),
     Description("Replaces the PanelSchematics row groups of a panel in its Extensible Storage. Requires approval. 'groups' is the complete wanted list ([] removes all). Refused when the stored groups cannot be read or the plugin's Kilbiskeemid window is open; a backup is written first. Run revit_panelschematics_preview_set_row_groups first.")]
    public async Task<string> PanelSchematicsSetRowGroups(
        [Description(PanelArgDescription)] string panel,
        [Description(RowGroupsDescription)] object[] groups,
        [Description(StateTokenDescription)] string? expectedStateToken = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panel"] = panel,
            ["groups"] = ToJToken(groups),
            ["expectedStateToken"] = expectedStateToken ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_set_row_groups", args, cancellationToken));
    }

    private const string MoveRowsDescription =
        "Moves applied in order, e.g. [{\"rows\":[\"123456\",\"#14\"],\"before\":\"#3\"},{\"rows\":[\"E:<empty row UniqueId>\"],\"to\":\"end\"}]. " +
        "rows: the rows to move (a group member brings its whole group). Exactly one of before / after (a row) or to (start / end). A row is its identity " +
        "from revit_panelschematics_get_panel_table, a circuit's element id, an empty row's uniqueId or #<Rea Nr>. Empty or omitted: only renumber 1..n.";

    [McpServerTool(Name = "revit_panelschematics_preview_move_rows", ReadOnly = true),
     Description("Previews moving or renumbering PanelSchematics rows of a panel WITHOUT changing anything, like dragging rows in the plugin: row groups move as one block, then every row gets Rea Nr 1..n in table order. Returns the new order, each Rea Nr change, the drawn rows that then need Kirjuta + Joonista (needsRedraw) and a stateToken for the write.")]
    public async Task<string> PanelSchematicsPreviewMoveRows(
        [Description(PanelArgDescription)] string panel,
        [Description(MoveRowsDescription)] object[]? moves = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["panel"] = panel, ["moves"] = ToJToken(moves) };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_preview_move_rows", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_move_rows", Destructive = true),
     Description("Moves or renumbers PanelSchematics rows of a panel. Requires approval. Row groups stay together and every row gets Rea Nr 1..n in the new order. Only Rea Nr is written: to the circuits and their connected elements, and to the panel's stored empty rows; the drawing follows when the user runs Kirjuta + Joonista. A backup is written first; refused while the plugin's Kilbiskeemid window is open. Run revit_panelschematics_preview_move_rows first.")]
    public async Task<string> PanelSchematicsMoveRows(
        [Description(PanelArgDescription)] string panel,
        [Description(MoveRowsDescription)] object[]? moves = null,
        [Description(StateTokenDescription)] string? expectedStateToken = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panel"] = panel,
            ["moves"] = ToJToken(moves),
            ["expectedStateToken"] = expectedStateToken ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_move_rows", args, cancellationToken));
    }

    private const string RequireDocumentDescription =
        "Optional guard (plugin automation API 2): a part of the active document's title or path, at least 3 characters. The plugin " +
        "refuses and does nothing when the active document does not contain it. Omit for the version-1 behaviour.";

    private const string DrawOperationDescription =
        "draw (default) = the plugin's Kirjuta + Joonista: write the rows to the circuits, then place or update their symbols. " +
        "updateValues = Uuenda väärtused: write and update the drawn rows' values, booleans left as drawn.";
    private const string DrawRowsDescription =
        "The rows: identities from revit_panelschematics_get_panel_table (C:… / E:…), circuit element ids or #<Rea Nr>. Omitted or \"all\" = " +
        "every row of the panel; the plugin then takes the rows its button would (draw: rows with Group Nr or Group Name, or already drawn).";
    private const string DrawConflictDescription =
        "stop (default): when the drawing shows another value than the row (Samm, Phase, Group Nr, Group Name, breaker, kW, Lisa kW, wire " +
        "type, Klemmi Nr; changed by hand), write nothing and return the conflicts (result.conflictTable). useTable: overwrite them with " +
        "the rows' values; only after the user chose that, never on your own.";
    private const string OverwriteFieldsDescription =
        "With onDrawingConflict=useTable: the conflict fields the USER chose to overwrite, e.g. [\"circuitBreaker\",\"wireType\"]. Conflicts " +
        "in circuitBreaker, kW, lisaKW or wireType that it does not name refuse the call (status drawing_conflicts, nothing written).";

    [McpServerTool(Name = "revit_panelschematics_preview_draw", ReadOnly = true),
     Description("Previews the PanelSchematics plugin's Kirjuta + Joonista or Uuenda väärtused on a panel's rows WITHOUT changing anything. The plugin itself (it must be loaded; the document must be active) says which rows it would write and draw, and lists drawing conflicts: values changed by hand on the drawing that differ from the rows. Use it after data writes that list needsRedraw.")]
    public async Task<string> PanelSchematicsPreviewDraw(
        [Description(PanelArgDescription)] string panel,
        [Description(DrawOperationDescription)] string? operation = null,
        [Description(DrawRowsDescription)] object? rows = null,
        [Description(DrawConflictDescription)] string? onDrawingConflict = null,
        [Description(RequireDocumentDescription)] string? requireDocument = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panel"] = panel,
            ["operation"] = operation ?? string.Empty,
            ["rows"] = ToJToken(rows),
            ["onDrawingConflict"] = onDrawingConflict ?? string.Empty,
            ["requireDocument"] = requireDocument ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_preview_draw", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_draw", Destructive = true),
     Description("Runs the PanelSchematics plugin's Kirjuta + Joonista (operation=draw) or Uuenda väärtused (operation=updateValues) on a panel's rows. Requires approval. The plugin writes the rows' values to the circuits and places or updates the schematic's symbols, exactly as its buttons do, as one Undo step. Stops on drawing conflicts (values edited by hand on the drawing) unless onDrawingConflict=useTable, which the user must choose; useTable over breaker, kW, Lisa kW or wire type conflicts also needs overwriteFields. Needs the plugin loaded and the document active; refused while the plugin's Kilbiskeemid window is open. Run revit_panelschematics_preview_draw first.")]
    public async Task<string> PanelSchematicsDraw(
        [Description(PanelArgDescription)] string panel,
        [Description(DrawOperationDescription)] string? operation = null,
        [Description(DrawRowsDescription)] object? rows = null,
        [Description(DrawConflictDescription)] string? onDrawingConflict = null,
        [Description(OverwriteFieldsDescription)] object? overwriteFields = null,
        [Description(RequireDocumentDescription)] string? requireDocument = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["panel"] = panel,
            ["operation"] = operation ?? string.Empty,
            ["rows"] = ToJToken(rows),
            ["onDrawingConflict"] = onDrawingConflict ?? string.Empty,
            ["overwriteFields"] = ToJToken(overwriteFields),
            ["requireDocument"] = requireDocument ?? string.Empty
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_draw", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_preview_create_pages", ReadOnly = true),
     Description("Previews the PanelSchematics plugin's Loo puuduvad (Kilbiskeemide haldus) for one panel WITHOUT changing anything: the pages its rows need (21 rows per page) and which page views and sheets are missing. Needs the plugin loaded and the document active.")]
    public async Task<string> PanelSchematicsPreviewCreatePages(
        [Description(PanelArgDescription)] string panel,
        [Description(RequireDocumentDescription)] string? requireDocument = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["panel"] = panel, ["requireDocument"] = requireDocument ?? string.Empty };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_preview_create_pages", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_create_pages", Destructive = true),
     Description("Creates the missing schematic page views and sheets of one panel through the PanelSchematics plugin, like Kilbiskeemide haldus → Loo puuduvad. Requires approval; the project must be calibrated in the plugin. One Undo step. Refused while the plugin's Kilbiskeemid window is open. Run revit_panelschematics_preview_create_pages first.")]
    public async Task<string> PanelSchematicsCreatePages(
        [Description(PanelArgDescription)] string panel,
        [Description(RequireDocumentDescription)] string? requireDocument = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["panel"] = panel, ["requireDocument"] = requireDocument ?? string.Empty };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_create_pages", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_snapshot", ReadOnly = true),
     Description("Takes the PanelSchematics plugin's data snapshot (Seaded → Andmed → Andmete koopia) of the active document WITHOUT changing the model or any file: every plugin Extensible Storage schema and entity, schemaCount, entityCount and problems (data the plugin cannot read), returned in the result only. Needs the plugin loaded with automation API version 2 and the document active.")]
    public async Task<string> PanelSchematicsSnapshot(
        [Description("Optional guard: a part of the active document's title or path (at least 3 characters, e.g. _AITEST). The plugin refuses when the active document does not contain it.")] string? requireDocument = null,
        [Description("Return the snapshot body in the result. Default true; false returns only the counts and problems.")] bool includeSnapshot = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["requireDocument"] = requireDocument ?? string.Empty,
            ["includeSnapshot"] = includeSnapshot
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_snapshot", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_panelschematics_self_test"),
     Description("Runs the PanelSchematics plugin's selfTest ONLY on a copy of the test project, never on a live project. Requires approval. Each Extensible Storage service writes a test entry through its own save method and reads it back inside one TransactionGroup that is always rolled back; a before/after snapshot then proves nothing persisted. It changes nothing that persists, but runs real transactions that are rolled back. requireDocument is mandatory. Refused for read-only, workshared (unless allowWorkshared) or busy projects and while the plugin's Kilbiskeemid window is open. If result.rollBack is not rolledBack or result.persisted.unchanged is false, tell the user to close the project WITHOUT saving. Needs the plugin's automation API version 2. See the plugin's docs/automated-testing.md.")]
    public async Task<string> PanelSchematicsSelfTest(
        [Description("Required: a part of the test copy's file name or title (at least 3 characters, e.g. _AITEST). The plugin refuses when the active document does not contain it.")] string requireDocument,
        [Description("Optional panel for the per-panel services: element id or name. Default: the plugin takes the lowest-id panel.")] string? panel = null,
        [Description("Allow a workshared project: only for a detached copy that keeps its worksets. Default false.")] bool allowWorkshared = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["requireDocument"] = requireDocument,
            ["panel"] = panel ?? string.Empty,
            ["allowWorkshared"] = allowWorkshared
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_panelschematics_self_test", args, cancellationToken));
    }

    // ── Checkpoints: Revit warnings, change diff and rollback (#98) ──────────────────────────

    private const string CheckpointIdDescription = "Checkpoint id (\"cp-\" + 6 hex) from revit_checkpoint_create or revit_checkpoint_list.";

    [McpServerTool(Name = "revit_get_warnings", ReadOnly = true),
     Description("Lists Revit's own model warnings and errors (Review Warnings) with their element ids, grouped by description (groupBy=none lists each one). Filters: severity, containsText, elementIds, categories, sinceCheckpointId (only warnings new since that checkpoint — what a batch of writes made Revit complain about). Publish long lists with revit_publish_page.")]
    public async Task<string> GetWarnings(
        [Description("all (default) | warning | error (errors include document corruption).")] string severity = "all",
        [Description("Only warnings whose text contains this (case-insensitive).")] string? containsText = null,
        [Description("Only warnings touching any of these element ids.")] long[]? elementIds = null,
        [Description("Only warnings touching an element of these categories.")] string[]? categories = null,
        [Description("Only warnings that were not present when this checkpoint was created.")] string? sinceCheckpointId = null,
        [Description("description (default: one row per warning text with counts and ids) | none (one row per warning).")] string groupBy = "description",
        [Description("Page number, 1-based.")] int page = 1,
        [Description("Rows per page (default 100, max 500).")] int? pageSize = null,
        [Description("Add element names to the rows. Default false.")] bool includeElementNames = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["severity"] = severity,
            ["containsText"] = containsText ?? string.Empty,
            ["elementIds"] = elementIds ?? [],
            ["categories"] = categories ?? [],
            ["sinceCheckpointId"] = sinceCheckpointId ?? string.Empty,
            ["groupBy"] = groupBy,
            ["page"] = page,
            ["pageSize"] = pageSize ?? 0,
            ["includeElementNames"] = includeElementNames,
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_get_warnings", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_checkpoint_create", ReadOnly = true),
     Description("Before a batch of writes: creates a checkpoint that remembers the model's state — its Revit warnings and, for a scope (elementIds, categories, viewId or useSelection), a snapshot of parameter values and locations. Afterwards revit_checkpoint_diff shows what changed since and who changed it, and revit_checkpoint_rollback can undo it. Without a scope only change ids and warnings are tracked (fast, unbounded). Does not change the model.")]
    public async Task<string> CheckpointCreate(
        [Description("Title shown in lists and the rollback approval. Default: client and time.")] string? title = null,
        [Description("Snapshot these elements.")] long[]? elementIds = null,
        [Description("Snapshot every instance of these categories.")] string[]? categories = null,
        [Description("Snapshot the elements visible in this view.")] long? viewId = null,
        [Description("Snapshot the current selection (active document only).")] bool useSelection = false,
        [Description("Parameter names to snapshot. Default: every instance parameter with a value (capped per element).")] string[]? parameters = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["title"] = title ?? string.Empty,
            ["elementIds"] = elementIds ?? [],
            ["categories"] = categories ?? [],
            ["viewId"] = viewId ?? 0,
            ["useSelection"] = useSelection,
            ["parameters"] = parameters ?? [],
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_checkpoint_create", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_checkpoint_diff", ReadOnly = true),
     Description("What changed in the model since a checkpoint: added / modified / deleted element ids with who made each change (agent:<tool>, page or user), before/now parameter values and moves for snapshotted elements, the transactions Revit recorded (its Undo names), new and resolved Revit warnings, and what a rollback could undo. Use it to verify your own writes or review an unattended session.")]
    public async Task<string> CheckpointDiff(
        [Description(CheckpointIdDescription)] string checkpointId,
        [Description("summary (default: counts, transactions, warnings) | elements (plus element lists, paged) | all (plus ids per transaction).")] string include = "summary",
        [Description("Only elements of these categories.")] string[]? categories = null,
        [Description("all (default) | agent | user | page | a tool name.")] string attribution = "all",
        [Description("Page number for the element lists, 1-based.")] int page = 1,
        [Description("Elements per list and page (default 100, max 500).")] int? pageSize = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["checkpointId"] = checkpointId,
            ["include"] = include,
            ["categories"] = categories ?? [],
            ["attribution"] = attribution,
            ["page"] = page,
            ["pageSize"] = pageSize ?? 0,
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_checkpoint_diff", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_checkpoint_list", ReadOnly = true),
     Description("Lists the checkpoints of the open documents (or of one with document): id, title, age, snapshot size, recorded transactions, whether change tracking is complete (false after a Revit restart), plan id. revit_checkpoint_remove deletes one.")]
    public async Task<string> CheckpointList(
        [Description(DocumentArgDescription + " Empty here = every open document.")] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_checkpoint_list", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_checkpoint_remove"),
     Description("Deletes one checkpoint record: it can no longer be diffed or rolled back. The model is not changed; no approval.")]
    public async Task<string> CheckpointRemove(
        [Description("Checkpoint id from revit_checkpoint_list.")] string checkpointId,
        [Description(DocumentArgDescription + " Empty here = every open document.")] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["checkpointId"] = checkpointId,
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_checkpoint_remove", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_checkpoint_rollback", ReadOnly = true),
     Description("Previews undoing the changes since a checkpoint WITHOUT changing anything: added elements that would be deleted, parameter values that would be restored, elements that would move back, and what cannot be undone (deleted elements, elements outside the snapshot, elements the user changed last unless force=true).")]
    public async Task<string> PreviewCheckpointRollback(
        [Description(CheckpointIdDescription)] string checkpointId,
        [Description("Subset of deleteAdded, restoreValues, restoreLocations. Default all three.")] string[]? what = null,
        [Description("Limit the rollback to these element ids.")] long[]? elementIds = null,
        [Description("Also roll back elements whose latest change was not an agent's. Default false.")] bool force = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RollbackArgs(checkpointId, what, elementIds, force, document);
        return FormatResult(await pipeClient.SendAsync("revit_preview_checkpoint_rollback", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_checkpoint_rollback", Destructive = true),
     Description("DESTRUCTIVE: undoes the changes since a checkpoint in one transaction (one Revit undo): deletes elements added since, restores snapshotted parameter values, moves elements back. Deleted elements are never recreated; elements the user changed last are skipped unless force=true. Always needs manual approval in Revit, even in Direct Edit. Run revit_preview_checkpoint_rollback first.")]
    public async Task<string> CheckpointRollback(
        [Description(CheckpointIdDescription)] string checkpointId,
        [Description("Subset of deleteAdded, restoreValues, restoreLocations. Default all three.")] string[]? what = null,
        [Description("Limit the rollback to these element ids.")] long[]? elementIds = null,
        [Description("Also roll back elements whose latest change was not an agent's. Default false.")] bool force = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = RollbackArgs(checkpointId, what, elementIds, force, document);
        return FormatResult(await pipeClient.SendAsync("revit_checkpoint_rollback", args, cancellationToken));
    }

    private static Dictionary<string, object?> RollbackArgs(string checkpointId, string[]? what, long[]? elementIds, bool force, string? document) => new()
    {
        ["checkpointId"] = checkpointId,
        ["what"] = what ?? [],
        ["elementIds"] = elementIds ?? [],
        ["force"] = force,
        ["document"] = document ?? string.Empty
    };

    // ── Plans: one approval per plan of write calls (#99) ────────────────────────────────────

    private const string PlanEnvelopeDescription =
        "What the plan may do without prompts: {\"tools\":[write tools it will call], \"elementIds\":[ids it may change], " +
        "\"categories\":[\"Electrical Fixtures\"], \"levelIds\":[], \"viewIds\":[views for tags/text], \"worksets\":[], " +
        "\"allowCreate\":true, \"allowModify\":true, \"maxElementsPerCall\":500, \"maxElementsTotal\":2000, \"maxCalls\":100, " +
        "\"expiresMinutes\":120, \"strict\":false}. Only tools is required. Destructive tools (deletes) are refused: call them on their own. " +
        "strict=false ignores side effects on tags, dimensions, circuits and wires.";

    [McpServerTool(Name = "revit_plan_submit"),
     Description("For several write steps: submits ONE plan instead of asking approval per call. The user approves it once in Revit; afterwards this session's write calls carry its planId automatically and run without prompts while they stay inside the envelope (tools, element ids, categories, limits), one Revit undo per call. A call outside it waits for its own approval with the reason in its warnings; a call whose changes break it is rolled back (plan_envelope_violated). Deletes are never covered. Activation creates a checkpoint (revit_checkpoint_diff to review). Returns approval_required: confirm with revit_get_approval_status, follow with revit_plan_status, end with revit_plan_close.")]
    public async Task<string> PlanSubmit(
        [Description("One line: what the plan does (shown in the approval).")] string title,
        [Description(PlanEnvelopeDescription)] object envelope,
        [Description("The steps you intend, one line each (shown to the user; informational).")] string[]? steps = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        // The id is chosen here so the following calls can carry it while the plan still waits for approval.
        var planId = "plan-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(3)).ToLowerInvariant();
        var args = new Dictionary<string, object?>
        {
            ["planId"] = planId,
            ["title"] = title,
            ["envelope"] = ToJToken(envelope),
            ["steps"] = steps ?? [],
            ["document"] = document ?? string.Empty
        };
        var result = await pipeClient.SendAsync("revit_plan_submit", args, cancellationToken);
        if (result.Success || result.Status == "approval_required")
        {
            pipeClient.ActivePlanId = planId;
            result.Warnings.Add($"planId {planId} is now attached to this session's write calls (revit_plan_use to change it).");
        }
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_plan_status", ReadOnly = true),
     Description("A plan's state (active, exhausted, expired, revoked, closed), counters, remaining calls and elements, calls it did not cover so far, and its checkpoint id. planId defaults to the session's active plan; with none, lists every plan of the Revit session.")]
    public async Task<string> PlanStatus(
        [Description("Plan id; default: the plan this session attaches to its writes.")] string? planId = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["planId"] = planId ?? pipeClient.ActivePlanId ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_plan_status", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_plan_close"),
     Description("Ends a plan early (default: the session's active plan) and stops attaching it to writes. Returns the final counters and a summary of what changed since the plan's checkpoint. Does not change the model.")]
    public async Task<string> PlanClose(
        [Description("Plan id; default: the plan this session attaches to its writes.")] string? planId = null,
        CancellationToken cancellationToken = default)
    {
        var id = planId ?? pipeClient.ActivePlanId ?? string.Empty;
        var result = await pipeClient.SendAsync("revit_plan_close", new Dictionary<string, object?> { ["planId"] = id }, cancellationToken);
        if (string.Equals(pipeClient.ActivePlanId, id, StringComparison.Ordinal) && (result.Success || result.Status == "plan_not_found"))
            pipeClient.ActivePlanId = null;
        return FormatResult(result);
    }

    [McpServerTool(Name = "revit_plan_use"),
     Description("Sets the plan id this session attaches to every following write call, or clears it with an empty planId. revit_plan_submit sets it by itself; use this to switch between plans or to stop using one without closing it. Bridge-local: does not call Revit.")]
    public Task<string> PlanUse(
        [Description("Plan id to attach; empty clears it.")] string? planId = null)
    {
        var previous = pipeClient.ActivePlanId;
        pipeClient.ActivePlanId = planId;
        var now = pipeClient.ActivePlanId;
        return Task.FromResult(FormatResult(new McpToolResult
        {
            Success = true,
            Message = now == null
                ? "No plan is attached to this session's write calls now" + (previous != null ? $" (was {previous})." : ".")
                : $"Write calls of this session now carry planId {now}.",
            Data = new { planId = now, previous }
        }));
    }

    // ── Jobs: whole jobs run by the connector under one approval (#100) ──────────────────────

    private const string JobStepsDescription =
        "Ordered tool calls: [{\"tool\":\"revit_graph_query\", \"arguments\":{…}, \"bind\":{\"ids\":\"$.data.items[*].id\"}}, " +
        "{\"tool\":\"revit_set_parameter\", \"title\":\"Set Mark\", \"arguments\":{\"elementIds\":\"{{ids}}\", \"parameterName\":\"Mark\", \"value\":\"A\"}}]. " +
        "bind paths: .name, [n], [*], [:n], [?(@.key=='value')] into the result {success,status,message,data}; \"{{var}}\" as a whole " +
        "string keeps arrays. Per step: continueOnError, optional (a refusal skips it). Max 200 steps.";

    [McpServerTool(Name = "revit_job_submit"),
     Description("For a multi-step task the user need not watch: submits the whole job (steps with result binding). After ONE approval the connector runs the steps by itself, one per Revit idle slot, while the user keeps working; the approval activates a plan (envelope; its tools default to the job's write tools) and a checkpoint. It stops on a failure, a new Revit error (stop.stopOnNewWarnings) or time, journals itself to disk (a Revit restart leaves it suspended) and publishes a report page when it ends. Steps outside the envelope or destructive steps (allowDestructiveSteps=true) wait for their own approval. Follow it with revit_job_status jobId=… waitSeconds=25.")]
    public async Task<string> JobSubmit(
        [Description("One line: what the job does (shown in the approval and the report).")] string title,
        [Description(JobStepsDescription)] object[] steps,
        [Description("Optional plan envelope (see revit_plan_submit); tools default to the steps' approval-gated write tools.")] object? envelope = null,
        [Description("Optional {\"stopOnFailure\":true, \"stopOnNewWarnings\":\"error\"|\"any\"|\"none\", \"maxNewWarnings\":0, \"maxDurationMinutes\":120, \"maxConsecutiveBusy\":20}.")] object? stop = null,
        [Description("Include destructive steps (they still wait for a manual approval when they run). Default false.")] bool allowDestructiveSteps = false,
        [Description("auto (default: publish the report page when the job stops) | never.")] string report = "auto",
        [Description("Open the report in the browser when it is first published. Default true.")] bool openReport = true,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["title"] = title,
            ["steps"] = ToJToken(steps),
            ["envelope"] = ToJToken(envelope),
            ["stop"] = ToJToken(stop),
            ["allowDestructiveSteps"] = allowDestructiveSteps,
            ["report"] = report,
            ["openReport"] = openReport,
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_job_submit", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_job_status", ReadOnly = true),
     Description("A job's state (running, waitingApproval, paused, suspended, completed, failed, cancelled), stop reason, progress, each step's state and message, new Revit warnings and the report url. waitSeconds (0–25) blocks until the job changes, so you poll once per change instead of every second. include=results adds the last steps' full results.")]
    public async Task<string> JobStatus(
        [Description("Job id from revit_job_submit.")] string jobId,
        [Description("Wait up to this many seconds (max 25) for the job to change before answering.")] int waitSeconds = 0,
        [Description("results: add the stored results of the last steps.")] string? include = null,
        [Description("With include=results: how many steps (1–20, default 3).")] int results = 3,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["jobId"] = jobId,
            ["waitSeconds"] = waitSeconds,
            ["include"] = include ?? string.Empty,
            ["results"] = results
        };
        return FormatResult(await pipeClient.SendAsync("revit_job_status", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_job_list", ReadOnly = true),
     Description("Lists jobs of this Revit session and earlier ones from their journals (suspended by a restart, finished): state, progress, document, whether it can be resumed, report url. revit_job_remove deletes a finished job's journal.")]
    public async Task<string> JobList(CancellationToken cancellationToken = default)
        => FormatResult(await pipeClient.SendAsync("revit_job_list", new Dictionary<string, object?>(), cancellationToken));

    [McpServerTool(Name = "revit_job_remove"),
     Description("Deletes a finished job's journal (not while it runs: cancel it first). The model is not changed; no approval.")]
    public async Task<string> JobRemove(
        [Description("Job id from revit_job_list.")] string jobId,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["jobId"] = jobId };
        return FormatResult(await pipeClient.SendAsync("revit_job_remove", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_job_cancel"),
     Description("Cancels a job after its running step (a step waiting for approval stops at once, its approval rejected). Nothing is undone: review with revit_checkpoint_diff, undo with revit_checkpoint_rollback. Publishes the report page.")]
    public async Task<string> JobCancel(
        [Description("Job id.")] string jobId,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["jobId"] = jobId };
        return FormatResult(await pipeClient.SendAsync("revit_job_cancel", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_job_resume"),
     Description("Resumes a paused, suspended (e.g. after a Revit restart) or failed job from its first unfinished step, with the variables bound so far. Needs one approval, which also covers the new plan a suspended job gets; the warnings that made it pause are accepted.")]
    public async Task<string> JobResume(
        [Description("Job id.")] string jobId,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["jobId"] = jobId, ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_job_resume", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_job_report", ReadOnly = true),
     Description("Publishes (or re-publishes, same link) a job's handoff page: steps, changed elements with before → now values (live), added and deleted elements, new Revit warnings and how to undo; rows select elements in Revit. Works for a running job too (a snapshot).")]
    public async Task<string> JobReport(
        [Description("Job id.")] string jobId,
        [Description("Open the page in the browser. Default false.")] bool open = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["jobId"] = jobId, ["open"] = open };
        return FormatResult(await pipeClient.SendAsync("revit_job_report", args, cancellationToken));
    }

    // ── Worker document: the agent's own local, worksets and ownership (#101) ────────────────

    [McpServerTool(Name = "revit_open_document"),
     Description("Opens a model as the agent's own document WITHOUT activating it (the user keeps theirs): a workshared central becomes a new local copy <central>_<user>_mcp.rvt (mode=newLocal, default for centrals), or mode=detach / plain. Pass the returned title as document=… to every following call. Nothing in central changes until revit_sync_with_central. Requires approval.")]
    public async Task<string> OpenDocument(
        [Description("Full path of the central model or a plain .rvt file (a share needs AllowNetworkPaths in FileAccessPolicy.json).")] string path,
        [Description("newLocal (default for a central) | detach (worksets kept) | plain.")] string? mode = null,
        [Description("Worksets to open: all (default) | editable (not borrowed by others) | lastViewed | closeAll | a list of names.")] object? worksets = null,
        [Description("Folder for the new local. Default %LOCALAPPDATA%\\RevitMCP\\Locals.")] string? localFolder = null,
        [Description("Audit while opening. Default false.")] bool audit = false,
        [Description("Make it the active document (switches the user's view). Default false.")] bool activate = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["path"] = path,
            ["mode"] = mode ?? string.Empty,
            ["worksets"] = ToJToken(worksets),
            ["localFolder"] = localFolder ?? string.Empty,
            ["audit"] = audit,
            ["activate"] = activate
        };
        args["document"] = document ?? string.Empty;
        return FormatResult(await pipeClient.SendAsync("revit_open_document", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_close_document", Destructive = true),
     Description("DESTRUCTIVE: closes an open document that is not the active one; save=true saves it first (a local is saved locally — sync before). Unsaved changes are lost otherwise. Does not relinquish: call revit_relinquish first. Always needs manual approval.")]
    public async Task<string> CloseDocument(
        [Description("Title or path of the document to close (required; never the active one).")] string document,
        [Description("Save before closing. Default false.")] bool save = false,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["document"] = document, ["save"] = save };
        return FormatResult(await pipeClient.SendAsync("revit_close_document", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_list_worksets", ReadOnly = true),
     Description("Lists the user worksets of a workshared document: id, name, owner, open, editable (owned by you), default, visible by default, active. countElements=true adds element counts.")]
    public async Task<string> ListWorksets(
        [Description("Add the element count of each workset. Default false.")] bool countElements = false,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["countElements"] = countElements, ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_list_worksets", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_preview_set_workset", ReadOnly = true),
     Description("Previews revit_set_workset WITHOUT changing anything: elements that would move to the workset, those skipped (owned by others, changed in central, not changeable) and the active workset change.")]
    public async Task<string> PreviewSetWorkset(
        [Description("Workset to make active (name or id).")] string? activeWorkset = null,
        [Description("Elements to move.")] long[]? elementIds = null,
        [Description("Workset to move them to (name or id).")] string? workset = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = WorksetArgs(activeWorkset, elementIds, workset, document);
        return FormatResult(await pipeClient.SendAsync("revit_preview_set_workset", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_set_workset"),
     Description("Sets the active workset (new elements go there) and/or moves elements to a workset; elements owned by someone else are skipped with the owner's name. Requires approval; preview with revit_preview_set_workset.")]
    public async Task<string> SetWorkset(
        [Description("Workset to make active (name or id).")] string? activeWorkset = null,
        [Description("Elements to move.")] long[]? elementIds = null,
        [Description("Workset to move them to (name or id).")] string? workset = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = WorksetArgs(activeWorkset, elementIds, workset, document);
        return FormatResult(await pipeClient.SendAsync("revit_set_workset", args, cancellationToken));
    }

    private static Dictionary<string, object?> WorksetArgs(string? activeWorkset, long[]? elementIds, string? workset, string? document) => new()
    {
        ["activeWorkset"] = activeWorkset ?? string.Empty,
        ["elementIds"] = elementIds ?? [],
        ["workset"] = workset ?? string.Empty,
        ["document"] = document ?? string.Empty
    };

    [McpServerTool(Name = "revit_get_ownership", ReadOnly = true),
     Description("Who owns elements (elementIds) and worksets (worksets) in a workshared document: you, someone else (who) or nobody; creator and last changed by; whether central has a newer version or deleted it. Also the preview of revit_checkout_elements.")]
    public async Task<string> GetOwnership(
        [Description("Element ids (max 5000).")] long[]? elementIds = null,
        [Description("Workset names.")] string[]? worksets = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?>
        {
            ["elementIds"] = elementIds ?? [],
            ["worksets"] = worksets ?? [],
            ["document"] = document ?? string.Empty
        };
        return FormatResult(await pipeClient.SendAsync("revit_get_ownership", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_checkout_elements"),
     Description("Checks out (borrows) elements so this local can edit them: reports what was obtained, what you already owned and what others own (and who). Talks to central. Requires approval.")]
    public async Task<string> CheckoutElements(
        [Description("Element ids to borrow (max 5000).")] long[] elementIds,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["elementIds"] = elementIds ?? [], ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_checkout_elements", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_relinquish"),
     Description("Gives ownership back to central without syncing: what=[elements (every borrowed element), userWorksets, standardWorksets, familyWorksets, viewWorksets] or all (default). Talks to central. Requires approval.")]
    public async Task<string> Relinquish(
        [Description("What to relinquish; default all.")] string[]? what = null,
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["what"] = what ?? [], ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_relinquish", args, cancellationToken));
    }

    [McpServerTool(Name = "revit_reload_latest"),
     Description("Pulls the latest changes from central into a workshared local (Reload Latest) without syncing your own; says whether anything changed. Refresh the graph with revit_graph_build after. Requires approval.")]
    public async Task<string> ReloadLatest(
        [Description(DocumentArgDescription)] string? document = null,
        CancellationToken cancellationToken = default)
    {
        var args = new Dictionary<string, object?> { ["document"] = document ?? string.Empty };
        return FormatResult(await pipeClient.SendAsync("revit_reload_latest", args, cancellationToken));
    }
}
