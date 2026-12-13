using Newtonsoft.Json.Linq;
using RevitMCP.Addin.Annotation;
using RevitMCP.Addin.Electrical;
using RevitMCP.Addin.Families;
using RevitMCP.Addin.Placement;
using RevitMCP.Addin.Tools;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Approval;

/// <summary>
/// Generates human-readable summaries for pending approval requests.
/// These are shown in the MCP window's Pending tab so the user can
/// make an informed approve/reject decision.
/// </summary>
public static class ApprovalSummaryBuilder
{
    public static string Build(McpToolRequest request)
    {
        return request.ToolName switch
        {
            "revit_select_elements" => BuildSelectElements(request),
            "revit_select_elements_by_query" => BuildSelectByQuery(request),
            "revit_set_parameter" => BuildSetParameter(request),
            RevitMCP.Addin.Tools.ModelPages.PageSetValuesTool.ToolName => BuildPageSetValues(request),
            RevitMCP.Addin.Tools.Memory.MemoryRememberTool.ToolName => BuildMemoryRemember(request),
            RevitMCP.Addin.Tools.Memory.MemoryForgetTool.ToolName => BuildMemoryForget(request),
            RevitMCP.Addin.Tools.Memory.MemoryReviewTool.ToolName => BuildMemoryReview(request),
            "revit_set_circuit_parameter" => BuildSetCircuitParameter(request),
            "revit_create_electrical_circuit" => CircuitPreviewBuilder.BuildCreateCircuit(request),
            "revit_add_elements_to_circuit" => CircuitPreviewBuilder.BuildAddElements(request),
            "revit_move_elements_between_circuits" => CircuitPreviewBuilder.BuildMoveElements(request),
            "revit_reassign_circuit_panel" => CircuitPreviewBuilder.BuildReassignPanel(request),
            "revit_remove_elements_from_circuit" => CircuitPreviewBuilder.BuildRemoveElements(request),
            "revit_disconnect_circuit_panel" => CircuitPreviewBuilder.BuildDisconnectPanel(request),
            "revit_change_circuit_cable_or_wire_type" => CircuitPreviewBuilder.BuildChangeWireType(request),
            "revit_create_cable_type" => BuildCreateCableType(request),
            "revit_set_device_codes" => BuildSetDeviceCodes(request),
            "revit_ensure_device_types" => BuildEnsureDeviceTypes(request),
            "revit_place_at_wall" => BuildPlaceAtWall(request),
            "revit_place_in_room" => BuildPlaceInRoom(request),
            "revit_rotate_elements" => BuildAdjust(request, "rotations", "Rotate"),
            "revit_set_elevation" => BuildAdjust(request, "elevations", "Set the elevation of"),
            "revit_assign_room_to_elements" => BuildAssignRoom(request),
            "revit_select_circuit_elements" => BuildSelectCircuitElements(request),
            "revit_select_uncircuited_elements" => BuildSelectUncircuitedElements(request),
            "revit_apply_circuit_numbering" => BuildApplyCircuitNumbering(request),
            "revit_apply_circuit_load_names" => BuildApplyCircuitLoadNames(request),
            "revit_set_circuit_parameters_bulk" => BuildSetCircuitParametersBulk(request),
            // Documentation tools
            "revit_place_views_on_sheets"       => BuildPlaceViewsOnSheets(request),
            "revit_duplicate_sheets"            => BuildDuplicateSheets(request),
            "revit_create_revision"             => BuildCreateRevision(request),
            "revit_duplicate_views"             => BuildDuplicateViews(request),
            "revit_set_view_crop_regions"       => BuildSetViewCropRegions(request),
            "revit_apply_view_template"         => BuildApplyViewTemplate(request),
            "revit_rename_views"                => BuildRenameViews(request),
            "revit_rename_sheets"               => BuildRenameSheets(request),
            "revit_apply_sheet_naming"          => BuildApplySheetNaming(request),
            "revit_set_sheet_parameters_bulk"   => BuildSetSheetParametersBulk(request),
            "revit_set_view_parameters_bulk"    => BuildSetViewParametersBulk(request),
            "revit_create_sheets_from_table"    => BuildCreateSheetsFromTable(request),
            "revit_delete_views"                => BuildDeleteViews(request),
            "revit_delete_sheets"               => BuildDeleteSheets(request),
            "revit_delete_elements"             => BuildDeleteElements(request),
            // Normally built live by CheckpointRollbackTool (IApprovalSummaryTool); this is the fallback.
            "revit_checkpoint_rollback"         => BuildCheckpointRollback(request),
            // Worker document (#101)
            "revit_open_document"               => BuildOpenDocument(request),
            "revit_set_workset"                 => BuildSetWorkset(request),
            "revit_checkout_elements"           => $"Check out (borrow) {ToolArguments.GetLongArray(request.Arguments, "elementIds").Distinct().Count()} element(s){DocumentSuffix(request)} so this local can edit them. Talks to central.",
            "revit_relinquish"                  => $"Relinquish {(ToolArguments.GetStringArray(request.Arguments, "what") is { Length: > 0 } what ? string.Join(", ", what) : "everything you own")}{DocumentSuffix(request)} without syncing. Talks to central.",
            "revit_reload_latest"               => $"Reload the latest changes from central into{(DocumentSuffix(request) is { Length: > 0 } d ? d.Replace(" in ", " ") : " the active document")} without syncing your own.",
            // Element alignment and DWG-driven placement
            "revit_align_elements"              => BuildAlignElements(request),
            "revit_align_in_view"               => BuildAlignInView(request),
            "revit_move_elements"               => BuildMoveElements(request),
            "revit_copy_elements"               => BuildCopyElements(request),
            "revit_place_on_face"               => BuildPlaceOnFace(request),
            "revit_place_from_cad"              => BuildPlaceFromCad(request),
            // Text notes
            "revit_set_text_notes"              => BuildSetTextNotes(request),
            // Family types
            "revit_duplicate_family_types"      => BuildDuplicateFamilyTypes(request),
            "revit_edit_family_types"           => BuildEditFamilyTypes(request),
            // Skill builder
            "revit_create_skill"                => BuildCreateSkill(request),
            "revit_update_skill"                => BuildUpdateSkill(request),
            // Dimensions
            "revit_place_dimensions"            => BuildPlaceDimensions(request),
            "revit_apply_selected_tag_template" => BuildApplySelectedTagTemplate(request),
            // Coordination tools
            "revit_create_clash_review_view"    => BuildCreateClashReviewView(request),
            "revit_focus_clash"                 => BuildFocusClash(request),
            "revit_select_clash_elements"       => BuildSelectClashElements(request),
            // File System
            "file_write_text"           => BuildFileWriteText(request),
            // Excel Modifier
            "excel_update_cells"        => BuildExcelUpdateCells(request),
            "excel_insert_rows"         => BuildExcelInsertRows(request),
            "excel_append_table_rows"   => BuildExcelAppendTableRows(request),
            // PanelSchematics plugin data
            "revit_panelschematics_edit_empty_rows" => BuildPanelSchematicsEmptyRows(request),
            "revit_panelschematics_move_rows" =>
                $"PanelSchematics: move {CountItems(request, "moves")} block(s) of rows of panel '{ToolArguments.GetString(request.Arguments, "panel")}' and renumber its rows 1..n (circuits, their connected elements and empty rows).",
            "revit_panelschematics_draw" => BuildPanelSchematicsDraw(request),
            "revit_panelschematics_create_pages" =>
                $"PanelSchematics plugin: create the missing schematic page views and sheets of panel '{ToolArguments.GetString(request.Arguments, "panel")}' (Loo puuduvad). One Undo step.",
            "revit_panelschematics_self_test" =>
                $"PanelSchematics plugin selfTest on '{ToolArguments.GetString(request.Arguments, "requireDocument")}' (must be a copy of the test project): " +
                "writes a test entry through each Extensible Storage service and reads it back inside one transaction group that is always rolled back. Nothing persists.",
            "revit_panelschematics_set_circuit_rows" =>
                $"PanelSchematics: write row values to {CountItems(request, "rows")} circuit(s), their connected elements and schematic detail items (not Rea Nr or Sümbol).",
            "revit_panelschematics_set_panel_data" => BuildPanelSchematicsPanelData(request),
            "revit_panelschematics_set_row_groups" =>
                $"PanelSchematics: replace the row groups of panel '{ToolArguments.GetString(request.Arguments, "panel")}' with {CountItems(request, "groups")} group(s).",
            _ => BuildDomainSummary(request) ?? $"Execute {request.ToolName}"
        };
    }

    /// <summary>Approval summaries the domain areas (#102-#109) build for their own write tools.</summary>
    private static string? BuildDomainSummary(McpToolRequest request) =>
        FamiliesAndParametersApprovalSummaries.TryBuild(request)
        ?? SchedulesApprovalSummaries.TryBuild(request)
        ?? ViewCreationApprovalSummaries.TryBuild(request)
        ?? ViewFilterApprovalSummaries.TryBuild(request)
        ?? FilledRegionApprovalSummaries.TryBuild(request)
        ?? MepApprovalSummaries.TryBuild(request)
        ?? TransformsAndGroupsApprovalSummaries.TryBuild(request)
        ?? ModelStateApprovalSummaries.TryBuild(request)
        ?? ClashFixApprovalSummaries.TryBuild(request)
        ?? AnnotationApprovalSummaries.TryBuild(request)
        ?? RevisionApprovalSummaries.TryBuild(request)
        ?? ExportApprovalSummaries.TryBuild(request);

    private static int CountItems(McpToolRequest request, string key)
        => request.Arguments.TryGetValue(key, out var value) && value is Newtonsoft.Json.Linq.JArray array ? array.Count : 0;

    private static string BuildPanelSchematicsEmptyRows(McpToolRequest request)
    {
        var operations = request.Arguments.TryGetValue("operations", out var value) ? value as Newtonsoft.Json.Linq.JArray : null;
        int Count(string action) => operations?.Count(o => string.Equals((string?)o["action"], action, StringComparison.OrdinalIgnoreCase)) ?? 0;
        return $"PanelSchematics: change the empty rows of panel '{ToolArguments.GetString(request.Arguments, "panel")}' " +
               $"(add {Count("add")}, update {Count("update")}, remove {Count("remove")}). Stored in the panel's Extensible Storage; a backup is written first.";
    }

    private static string BuildPanelSchematicsDraw(McpToolRequest request)
    {
        var update = string.Equals(ToolArguments.GetString(request.Arguments, "operation"), "updateValues", StringComparison.OrdinalIgnoreCase);
        var rows = CountItems(request, "rows");
        var which = rows > 0 ? $"{rows} row(s)" : "all rows";
        var useTable = string.Equals(ToolArguments.GetString(request.Arguments, "onDrawingConflict"), "useTable", StringComparison.OrdinalIgnoreCase);
        return $"PanelSchematics plugin: {(update ? "Uuenda väärtused" : "Kirjuta + Joonista")} on {which} of panel " +
               $"'{ToolArguments.GetString(request.Arguments, "panel")}': writes the rows' values to the circuits and " +
               $"{(update ? "updates" : "places or updates")} the schematic's detail items" +
               (useTable ? ", overwriting values changed by hand on the drawing" : string.Empty) + ". One Undo step.";
    }

    private static string BuildPanelSchematicsPanelData(McpToolRequest request)
    {
        var parts = new List<string>();
        var panels = CountItems(request, "panels");
        if (panels > 0) parts.Add($"stored data of {panels} panel(s)");
        var main = ToolArguments.GetString(request.Arguments, "mainPanel");
        if (main.Length > 0) parts.Add($"main panel → {main}");
        if (CountItems(request, "colorLabels") > 0 || ToolArguments.GetStringArray(request.Arguments, "removeColorLabelIds").Length > 0)
            parts.Add("colour labels");
        return $"PanelSchematics: change {(parts.Count > 0 ? string.Join(", ", parts) : "stored data")} in Extensible Storage; a backup is written first.";
    }

    private static string BuildSelectElements(McpToolRequest request)
    {
        var ids = ToolArguments.GetLongArray(request.Arguments, "elementIds");
        var replace = ToolArguments.GetBool(request.Arguments, "replaceSelection", true);
        var zoom = ToolArguments.GetBool(request.Arguments, "zoomToSelection");
        return $"Select {ids.Length} element{(ids.Length == 1 ? "" : "s")} in Revit UI. " +
               $"Replace selection: {(replace ? "yes" : "no")}. Zoom: {(zoom ? "yes" : "no")}";
    }

    private static string BuildSelectByQuery(McpToolRequest request)
    {
        var category = ToolArguments.GetString(request.Arguments, "category");
        var filters = ToolArguments.GetFiltersWithWarnings(request.Arguments);
        var replace = ToolArguments.GetBool(request.Arguments, "replaceSelection", true);
        var zoom = ToolArguments.GetBool(request.Arguments, "zoomToSelection");
        var limit = ToolArguments.GetInt(request.Arguments, "limit", 500);

        var catDesc = !string.IsNullOrWhiteSpace(category) ? $"'{category}'" : "elements";
        var filterDesc = filters.Items.Count > 0
            ? $" with {filters.Items.Count} filter{(filters.Items.Count == 1 ? "" : "s")}"
            : string.Empty;
        return $"Select elements by query in category {catDesc}{filterDesc}. " +
               $"Replace: {(replace ? "yes" : "no")}. Zoom: {(zoom ? "yes" : "no")}. Limit: {limit}";
    }

    private static string BuildPageSetValues(McpToolRequest request)
    {
        var title = ToolArguments.GetString(request.Arguments, "pageTitle");
        request.Arguments.TryGetValue("changes", out var raw);
        var changes = raw == null ? null : RevitMCP.Addin.ModelPages.ModelPageEdits.Parse(raw as JToken ?? JToken.FromObject(raw), out _);
        return RevitMCP.Addin.ModelPages.ModelPageEdits.Summary(title, changes ?? new List<RevitMCP.Addin.ModelPages.ModelPageChange>());
    }

    private static string BuildSetParameter(McpToolRequest request)
    {
        var paramName = ToolArguments.GetString(request.Arguments, "parameterName");
        var value = ToolArguments.GetString(request.Arguments, "value");
        var useSelection = ToolArguments.GetBool(request.Arguments, "useSelection");
        var category = ToolArguments.GetString(request.Arguments, "category");
        var elementIds = ToolArguments.GetLongArray(request.Arguments, "elementIds");
        var limit = ToolArguments.GetInt(request.Arguments, "limit", 500);

        var target = useSelection ? "current selection"
            : elementIds.Length > 0 ? $"{elementIds.Length} explicit element{(elementIds.Length == 1 ? "" : "s")}"
            : !string.IsNullOrWhiteSpace(category) ? $"category '{category}'"
            : "specified elements";

        var builtIn = ToolArguments.GetString(request.Arguments, "builtInParameter");
        var guid = ToolArguments.GetString(request.Arguments, "parameterGuid");
        var parameter = !string.IsNullOrWhiteSpace(guid) ? $"GUID {guid}"
            : !string.IsNullOrWhiteSpace(builtIn) ? $"built-in {builtIn}"
            : ToolArguments.GetBool(request.Arguments, "exactMatch") ? $"'{paramName}' (exact)"
            : $"'{paramName}'";

        var displayValue = value.Length > 30 ? value[..27] + "..." : value;
        return $"Set parameter {parameter} to \"{displayValue}\" on {target}. Limit: {limit}";
    }

    private static string BuildSetCircuitParameter(McpToolRequest request)
    {
        var paramName = ToolArguments.GetString(request.Arguments, "parameterName");
        var value = ToolArguments.GetString(request.Arguments, "value");
        var circuitIds = ToolArguments.GetLongArray(request.Arguments, "circuitIds");

        var displayValue = value.Length > 30 ? value[..27] + "..." : value;
        var circuitDesc = circuitIds.Length == 1 ? "1 circuit" : $"{circuitIds.Length} circuits";
        return $"Set circuit parameter '{paramName}' to \"{displayValue}\" on {circuitDesc}";
    }

    private static string BuildSelectCircuitElements(McpToolRequest request)
    {
        var circuitId = ToolArguments.GetLong(request.Arguments, "circuitId");
        var replace = ToolArguments.GetBool(request.Arguments, "replaceSelection", true);
        var zoom = ToolArguments.GetBool(request.Arguments, "zoomToSelection");
        return $"Select all elements on circuit ID:{circuitId} in Revit UI. " +
               $"Replace selection: {(replace ? "yes" : "no")}. Zoom: {(zoom ? "yes" : "no")}";
    }

    private static string BuildSelectUncircuitedElements(McpToolRequest request)
    {
        var categories = ToolArguments.GetStringArray(request.Arguments, "categories");
        var replace = ToolArguments.GetBool(request.Arguments, "replaceSelection", true);
        var zoom = ToolArguments.GetBool(request.Arguments, "zoomToSelection");
        var limit = ToolArguments.GetInt(request.Arguments, "limit", 500);
        var catDesc = categories.Length > 0 ? string.Join(", ", categories) : "all electrical categories";
        return $"Select uncircuited elements in {catDesc}. " +
               $"Replace: {(replace ? "yes" : "no")}. Zoom: {(zoom ? "yes" : "no")}. Limit: {limit}";
    }

    private static string BuildApplyCircuitNumbering(McpToolRequest request)
    {
        var changes = ToolArguments.GetString(request.Arguments, "changes");
        int count = 0;
        try { count = Newtonsoft.Json.Linq.JArray.Parse(changes).Count; } catch (Exception swallowed) { Swallowed.Note(swallowed); }
        return $"Apply circuit number changes to {count} circuit{(count == 1 ? "" : "s")}. Runs in transaction, supports Undo.";
    }

    private static string BuildApplyCircuitLoadNames(McpToolRequest request)
    {
        var changes = ToolArguments.GetString(request.Arguments, "changes");
        int count = 0;
        try { count = Newtonsoft.Json.Linq.JArray.Parse(changes).Count; } catch (Exception swallowed) { Swallowed.Note(swallowed); }
        return $"Apply load name changes to {count} circuit{(count == 1 ? "" : "s")}. Runs in transaction, supports Undo.";
    }

    private static string BuildSetCircuitParametersBulk(McpToolRequest request)
    {
        var circuitIds = ToolArguments.GetLongArray(request.Arguments, "circuitIds");
        var panelName = ToolArguments.GetString(request.Arguments, "panelName");
        var parameters = ToolArguments.GetString(request.Arguments, "parameters");
        int paramCount = 0;
        try { paramCount = Newtonsoft.Json.Linq.JArray.Parse(parameters).Count; } catch (Exception swallowed) { Swallowed.Note(swallowed); }
        var target = circuitIds.Length > 0
            ? $"{circuitIds.Length} circuit{(circuitIds.Length == 1 ? "" : "s")}"
            : !string.IsNullOrWhiteSpace(panelName) ? $"all circuits on panel '{panelName}'"
            : "specified circuits";
        return $"Set {paramCount} parameter{(paramCount == 1 ? "" : "s")} on {target}. Runs in transaction, supports Undo.";
    }

    // ── Documentation summaries ────────────────────────────────────────────

    private static string BuildPlaceViewsOnSheets(McpToolRequest request)
    {
        var viewIds = ToolArguments.GetLongArray(request.Arguments, "viewIds");
        var targetSheetId = ToolArguments.GetLong(request.Arguments, "targetSheetId", 0L);
        var matchMode = ToolArguments.GetString(request.Arguments, "matchMode", "Contains");
        if (targetSheetId > 0)
            return $"Place {viewIds.Length} view{(viewIds.Length == 1 ? "" : "s")} directly on sheet ID:{targetSheetId}.";
        return $"Place {viewIds.Length} view{(viewIds.Length == 1 ? "" : "s")} on matched sheets. Match mode: {matchMode}.";
    }

    private static string BuildDuplicateSheets(McpToolRequest request)
    {
        var sourceIds  = ToolArguments.GetLongArray(request.Arguments, "sourceSheetIds");
        var sourceNums = ToolArguments.GetStringArray(request.Arguments, "sourceSheetNumbers");
        var numSuffix  = ToolArguments.GetString(request.Arguments, "newNumberSuffix", "_COPY");
        var copies = ToolArguments.GetInt(request.Arguments, "numberOfCopies", 1);
        var mode = ToolArguments.GetString(request.Arguments, "duplicateMode", "EmptySheet");
        var count = sourceIds.Length > 0 ? sourceIds.Length : sourceNums.Length;
        var total = count * copies;
        var desc  = sourceNums.Length > 0 ? string.Join(", ", sourceNums) : $"{count} source sheet{(count == 1 ? "" : "s")}";
        return $"Create {total} duplicate sheet{(total == 1 ? "" : "s")} from {desc} using mode '{mode}' and suffix '{numSuffix}'.";
    }

    private static string BuildApplySelectedTagTemplate(McpToolRequest request)
    {
        var sourceTagId = ToolArguments.GetLong(
            request.Arguments,
            "sourceTagId");
        var scope = ToolArguments.GetString(
            request.Arguments,
            "scope",
            "sameFamily");
        var explicitIds = ToolArguments.GetLongArray(
            request.Arguments,
            "explicitElementIds");
        var collision = ToolArguments.GetBool(
            request.Arguments,
            "enableCollisionDetection");
        var skipAlreadyTagged = ToolArguments.GetBool(
            request.Arguments,
            "skipAlreadyTagged",
            true);
        var source = sourceTagId > 0
            ? $"source tag ID:{sourceTagId}"
            : "the selected example tag";
        var scopeDescription = string.Equals(
            scope,
            "explicitElementIds",
            StringComparison.OrdinalIgnoreCase)
            ? $"{explicitIds.Length} explicit target element(s)"
            : $"scope '{scope}'";
        var targetViewId = ToolArguments.GetLong(
            request.Arguments,
            "targetViewId");
        var where = targetViewId > 0
            ? $" in target view ID:{targetViewId} (instead of the example tag's view)"
            : " in the example tag's view";
        return $"Tag {scopeDescription}{where} like {source}. " +
               $"Skip already tagged: {(skipAlreadyTagged ? "yes" : "no")}. " +
               $"Collision detection: {(collision ? "on" : "off")}. " +
               "Runs in one transaction and supports one-step Undo.";
    }

    private static string BuildCreateRevision(McpToolRequest request)
    {
        var description = ToolArguments.GetString(request.Arguments, "description");
        var sheetIds = ToolArguments.GetLongArray(request.Arguments, "sheetIds");
        var sheetNumbers = ToolArguments.GetStringArray(request.Arguments, "sheetNumbers");
        var sheetCount = sheetIds.Length > 0 ? sheetIds.Length : sheetNumbers.Length;
        var assignment = sheetCount > 0
            ? $" and assign it to {sheetCount} sheet{(sheetCount == 1 ? "" : "s")}"
            : string.Empty;
        return $"Create revision '{description}'{assignment}.";
    }

    private static string BuildDuplicateViews(McpToolRequest request)
    {
        var viewIds = ToolArguments.GetLongArray(request.Arguments, "viewIds");
        var option  = ToolArguments.GetString(request.Arguments, "duplicateOption", "DuplicateWithDetailing");
        var copies = ToolArguments.GetInt(request.Arguments, "numberOfCopies", 1);
        var total = viewIds.Length * copies;
        return $"Create {total} duplicate view{(total == 1 ? "" : "s")} from {viewIds.Length} source view{(viewIds.Length == 1 ? "" : "s")} with option '{option}'.";
    }

    private static string BuildAlignElements(McpToolRequest request)
    {
        var surface = ToolArguments.GetString(request.Arguments, "surface", "nearest");
        var elementIds = ToolArguments.GetLongArray(request.Arguments, "elementIds");
        var useSelection = ToolArguments.GetBool(request.Arguments, "useSelection");
        var gapMm = ToolArguments.GetDouble(request.Arguments, "gapMm");
        var radiusMm = ToolArguments.GetDouble(request.Arguments, "searchRadiusMm", 3000);
        var rotate = ToolArguments.GetBool(request.Arguments, "rotateToSurface");
        var scope = ToolArguments.GetString(request.Arguments, "scope", "both");

        var target = useSelection
            ? "the current selection"
            : $"{elementIds.Length} element{(elementIds.Length == 1 ? "" : "s")}";
        var gapDesc = Math.Abs(gapMm) > 1e-6 ? $" Leaving a {gapMm:F0} mm gap." : string.Empty;
        var rotateDesc = rotate ? " Elements are also turned square to the surface." : string.Empty;

        return $"Move {target} against the nearest '{surface}' surface within {radiusMm:F0} mm " +
               $"(searching {scope}).{gapDesc}{rotateDesc}";
    }

    private static string BuildSetTextNotes(McpToolRequest request)
    {
        var args = request.Arguments;
        var elementIds = ToolArguments.GetLongArray(args, "elementIds");
        var viewId = ToolArguments.GetLong(args, "viewId", -1L);
        var textFilter = ToolArguments.GetString(args, "textFilter");
        var mode = TextNoteEditPlanner.NormalizeMode(ToolArguments.GetString(args, "mode"));

        var target = elementIds.Length > 0 ? $"{elementIds.Length} text note{(elementIds.Length == 1 ? "" : "s")}"
            : ToolArguments.GetBool(args, "useSelection") ? "the selected text notes"
            : viewId == 0 ? "text notes in all views"
            : viewId > 0 ? $"text notes in view {viewId}"
            : "text notes in the active view";
        if (!string.IsNullOrEmpty(textFilter))
            target += $" containing \"{Clip(textFilter)}\"";

        string action;
        switch (mode)
        {
            case TextNoteEditMode.Set:
                action = $"Set the text of {target} to \"{Clip(ToolArguments.GetString(args, "text"))}\"";
                break;
            case TextNoteEditMode.FindReplace:
                var flags = new List<string>();
                if (ToolArguments.GetBool(args, "matchCase")) flags.Add("match case");
                if (ToolArguments.GetBool(args, "wholeWord")) flags.Add("whole word");
                action = $"Replace \"{Clip(ToolArguments.GetString(args, "find"))}\" with " +
                         $"\"{Clip(ToolArguments.GetString(args, "replace"))}\" in {target}" +
                         (flags.Count > 0 ? $" ({string.Join(", ", flags)})" : string.Empty);
                break;
            case TextNoteEditMode.Append:
                action = $"Append \"{Clip(ToolArguments.GetString(args, "suffix"))}\" to {target}";
                break;
            case TextNoteEditMode.Prepend:
                action = $"Prepend \"{Clip(ToolArguments.GetString(args, "prefix"))}\" to {target}";
                break;
            case TextNoteEditMode.Map:
                args.TryGetValue("map", out var rawMap);
                var map = TextNoteEditPlanner.ParseMap(rawMap, ToolArguments.GetBool(args, "matchCase"), out _);
                action = $"Translate {target} using a map of {map?.Count ?? 0} text value(s)";
                break;
            default:
                action = $"Change the width of {target}";
                break;
        }

        var widthMm = ToolArguments.GetDouble(args, "widthMm");
        var width = widthMm > 0 ? $" Width set to {widthMm:F1} mm."
            : ToolArguments.GetBool(args, "autoWidth") ? " Width widened to fit the longest line (estimate)."
            : string.Empty;
        return $"{action}.{width} Element ids are kept; one transaction, reversible via Undo.";

        static string Clip(string value)
        {
            value = value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
            return value.Length > 40 ? value.Substring(0, 37) + "..." : value;
        }
    }

    private static string BuildAlignInView(McpToolRequest request)
    {
        var rawMode = ToolArguments.GetString(request.Arguments, "mode");
        var mode = ViewAlignmentMath.NormalizeMode(rawMode) ?? rawMode;
        var elementIds = ToolArguments.GetLongArray(request.Arguments, "elementIds");
        var useSelection = ToolArguments.GetBool(request.Arguments, "useSelection");
        var referenceId = ToolArguments.GetLong(request.Arguments, "referenceElementId");
        var alignTo = ToolArguments.GetString(request.Arguments, "alignTo", "extreme");
        var spacingMm = ToolArguments.GetDouble(request.Arguments, "spacingMm");
        var spread = ToolArguments.GetString(request.Arguments, "spread", "centers");
        var viewId = ToolArguments.GetLong(request.Arguments, "viewId");

        var target = useSelection
            ? "the current selection"
            : $"{elementIds.Length} element{(elementIds.Length == 1 ? "" : "s")}";

        var action = ViewAlignmentMath.IsDistribute(ViewAlignmentMath.NormalizeMode(rawMode) ?? string.Empty)
            ? $"Spread {target} evenly ({mode}, by {spread}" +
              $"{(Math.Abs(spacingMm) > 1e-9 ? $" at {spacingMm:F0} mm" : string.Empty)})"
            : $"Align {target} to '{mode}'" +
              (referenceId > 0 ? $", using element {referenceId} as the reference" : $", alignTo '{alignTo}'");

        var where = viewId > 0 ? $" in view {viewId}" : " in the active view";
        return $"{action}{where}. Elements move in the plane of that view only.";
    }

    private static string BuildPlaceOnFace(McpToolRequest request)
    {
        request.Arguments.TryGetValue("placements", out var rawPlacements);
        var defaultMountOn = ToolArguments.GetString(request.Arguments, "mountOn");
        var placements = FacePlacementMath.Parse(rawPlacements, defaultMountOn, out _);
        if (placements == null)
            return "Place a face-based family (the request could not be read — it will be rejected).";

        var typeId = ToolArguments.GetLong(request.Arguments, "typeId");
        var family = ToolArguments.GetString(request.Arguments, "familyName");
        var type = ToolArguments.GetString(request.Arguments, "typeName");
        var what = typeId > 0
            ? $"family type {typeId}"
            : string.Join(" : ", new[] { family, type }.Where(part => !string.IsNullOrWhiteSpace(part)));

        var surfaces = placements
            .GroupBy(placement => placement.Direction.HasValue ? "a given direction" : placement.MountOn)
            .Select(group => $"{group.Count()} on {group.Key}")
            .ToList();

        var includeLinks = ToolArguments.GetBool(request.Arguments, "includeLinks", true);
        var includeHost = ToolArguments.GetBool(request.Arguments, "includeHost", true);
        var where = includeHost && includeLinks ? "this model or its links" : includeLinks ? "linked models only" : "this model only";
        var atomic = ToolArguments.GetBool(request.Arguments, "atomic", true);

        return $"Place {placements.Count} instance{(placements.Count == 1 ? "" : "s")} of {what}, hosted on faces found from the " +
               $"given points ({string.Join(", ", surfaces)}) in {where}." +
               $" {(atomic ? "Atomic: any refusal undoes the whole batch." : "Non-atomic: failures are reported and the rest are placed.")}";
    }

    private static string BuildCopyElements(McpToolRequest request)
    {
        var copy = CopyElementsMath.Parse(request.Arguments, out _);
        if (copy == null)
            return "Copy elements (the request could not be read — it will be rejected).";

        var what = copy.UseSelection
            ? "the current selection"
            : $"{copy.ElementIds.Count} element{(copy.ElementIds.Count == 1 ? "" : "s")}";

        var where = copy.TargetViewId > 0 ? $" into view {copy.TargetViewId}" : string.Empty;

        if (copy.Translations.Count > 0)
        {
            var copies = copy.UseSelection ? "" : $" ({copy.ElementIds.Count * copy.Translations.Count} copies)";
            return $"Copy {what}{where} to {copy.Translations.Count} places{copies}, one copy per translation, in one transaction." +
                   $" {(copy.Atomic ? "Atomic: any refusal undoes every copy." : "Non-atomic: element by element, keeping what succeeds.")}" +
                   " The originals are not changed.";
        }

        var by = copy.HasViewDelta
            ? $"right {copy.DeltaRightMm ?? 0:0.###} mm, up {copy.DeltaUpMm ?? 0:0.###} mm along the view's axes"
            : $"X {copy.DeltaXMm ?? 0:0.###}, Y {copy.DeltaYMm ?? 0:0.###}, Z {copy.DeltaZMm ?? 0:0.###} mm";

        return $"Copy {what}{where}, shifted by {by}." +
               $" {(copy.Atomic ? "Atomic: any refusal undoes the whole copy." : "Non-atomic: element by element, keeping what succeeds.")}" +
               " The originals are not changed.";
    }

    private static string BuildMoveElements(McpToolRequest request)
    {
        request.Arguments.TryGetValue("moves", out var rawMoves);
        var moves = MoveElementsMath.ParseMoves(rawMoves, new List<string>(), out _);
        var count = moves?.Count ?? 0;

        var atomic = ToolArguments.GetBool(request.Arguments, "atomic", true);
        var skipPinned = ToolArguments.GetBool(request.Arguments, "skipPinned", true);
        var tolerance = MoveElementsMath.ClampTolerance(ToolArguments.GetDouble(
            request.Arguments, "positionToleranceMm", MoveElementsMath.DefaultPositionToleranceMm));

        // Whether elevations are touched is the thing most worth seeing before approving: a batch
        // that leaves every Z alone is a plan-position correction, and a much smaller commitment.
        var verticalMoves = moves?.Count(move => move.TargetZMm.HasValue || (move.DeltaZMm ?? 0) != 0) ?? 0;
        var viewAxisMoves = moves?.Count(move => move.HasViewDelta) ?? 0;
        var elevationDesc = viewAxisMoves > 0
            ? $" {viewAxisMoves} of them shift along a view's right/up axes."
            : verticalMoves == 0
                ? " Every elevation is preserved."
                : $" {verticalMoves} of them also change elevation.";

        var displaced = moves?.Count(move => move.HasDelta) ?? 0;
        var what = displaced == 0
            ? "to exact model coordinates"
            : displaced == count ? "by a displacement" : $"({displaced} by a displacement, {count - displaced} to exact coordinates)";

        var checkedCount = moves?.Count(move => move.HasExpected) ?? 0;
        var checkDesc = checkedCount > 0
            ? $" {checkedCount} carry expected coordinates and are skipped if they have drifted " +
              $"more than {tolerance:0.###} mm."
            : string.Empty;

        return $"Move {count} element{(count == 1 ? "" : "s")} {what}." +
               elevationDesc + checkDesc +
               $" {(atomic ? "Atomic: any failure undoes the whole batch." : "Non-atomic: failures are reported per element and the rest still move.")}" +
               $" Pinned elements are {(skipPinned ? "skipped" : "reported as failures")}." +
               " Nothing is deleted or recreated.";
    }

    private static string BuildPlaceFromCad(McpToolRequest request)
    {
        var layers = ToolArguments.GetStringArray(request.Arguments, "layers");
        var typeName = ToolArguments.GetString(request.Arguments, "typeName");
        var familyName = ToolArguments.GetString(request.Arguments, "familyName");
        var typeId = ToolArguments.GetLong(request.Arguments, "typeId");
        var mode = ToolArguments.GetString(request.Arguments, "elevationMode");
        var levelName = ToolArguments.GetString(request.Arguments, "levelName");
        var offsetMm = ToolArguments.GetDouble(request.Arguments, "offsetMm");
        var elevationMm = ToolArguments.GetDouble(request.Arguments, "elevationMm");
        var maxInstances = ToolArguments.GetInt(request.Arguments, "maxInstances", 500);
        var skipExisting = ToolArguments.GetBool(request.Arguments, "skipExisting", true);

        var family = typeId > 0
            ? $"type ID:{typeId}"
            : string.Join(" : ", new[] { familyName, typeName }.Where(s => s.Length > 0));
        if (string.IsNullOrEmpty(family)) family = "the matched family type";

        var elevation = mode switch
        {
            "level" => $"on level '{levelName}' + {offsetMm:F0} mm",
            "explicit" => $"at {elevationMm:F0} mm",
            "dwg" => "at the height from the drawing",
            _ => $"elevation mode '{mode}'"
        };

        return $"Place {family} at every location marked on CAD layer(s) {Summarize(layers.ToList())} " +
               $"{elevation}. Up to {maxInstances} instance(s); " +
               $"{(skipExisting ? "locations that already have one are skipped" : "existing instances are ignored")}.";
    }

    private static string BuildDuplicateFamilyTypes(McpToolRequest request)
    {
        var parsed = FamilyTypeDuplicationPlanner.ParseRequest(request.Arguments);
        var sourceCount = parsed.TypeIds.Length > 0
            ? parsed.TypeIds.Distinct().Count()
            : 1;
        var total = parsed.Variants.Count > 0
            ? parsed.Variants.Count
            : sourceCount * Math.Max(1, parsed.NumberOfCopies);

        var names = parsed.Variants.Count > 0
            ? parsed.Variants.Select(v => v.Name).ToList()
            : parsed.NewTypeNames.ToList();
        var nameDesc = names.Count > 0
            ? $" Named: {Summarize(names)}."
            : $" Named with prefix '{parsed.NamePrefix}' and suffix '{parsed.NameSuffix}'.";

        var parameterCount = parsed.Variants.Count > 0
            ? parsed.Variants.Sum(v => v.Parameters.Count)
            : parsed.ParameterOverrides.Count * total;
        var parameterDesc = parameterCount > 0
            ? $" Sets {parameterCount} type parameter value{(parameterCount == 1 ? "" : "s")}."
            : string.Empty;

        return $"Create {total} family type cop{(total == 1 ? "y" : "ies")} from " +
               $"{sourceCount} source type{(sourceCount == 1 ? "" : "s")}.{nameDesc}{parameterDesc}";
    }

    private static string BuildEditFamilyTypes(McpToolRequest request)
    {
        var newName = ToolArguments.GetString(request.Arguments, "newName").Trim();
        var parameters = ViewManagerToolSupport.GetStringDictionary(request.Arguments, "parameters");
        var typeIds = ToolArguments.GetLongArray(request.Arguments, "typeIds");

        var editsArray = request.Arguments.TryGetValue("edits", out var raw) && raw != null
            ? raw as JArray ?? ToolArguments.TryParseJArray(raw.ToString() ?? string.Empty)
            : null;

        if (editsArray != null && editsArray.Count > 0)
        {
            var renames = editsArray.Count(token =>
                !string.IsNullOrWhiteSpace(token["newName"]?.ToString()));
            var values = editsArray.Sum(token =>
                (token["parameters"] as JObject)?.Properties().Count() ?? 0);
            return $"Edit {editsArray.Count} family type{(editsArray.Count == 1 ? "" : "s")}: " +
                   $"{renames} rename{(renames == 1 ? "" : "s")}, " +
                   $"{values} parameter value{(values == 1 ? "" : "s")}.";
        }

        var target = typeIds.Length > 0
            ? $"{typeIds.Length} type{(typeIds.Length == 1 ? "" : "s")}"
            : "the matched type";
        var renameDesc = newName.Length > 0 ? $" Rename to '{newName}'." : string.Empty;
        var valueDesc = parameters.Count > 0
            ? $" Set {parameters.Count} parameter value{(parameters.Count == 1 ? "" : "s")}: {Summarize(parameters.Keys.ToList())}."
            : string.Empty;
        return $"Edit {target}.{renameDesc}{valueDesc}";
    }

    private static string BuildSetDeviceCodes(McpToolRequest request)
    {
        var codes = RoomDevices.DeviceCodeContext.InlineCodes(request.Arguments)?.Select(p => p.Key).ToList() ?? [];
        var remove = ToolArguments.GetStringArray(request.Arguments, "removeCodes");
        var mode = ToolArguments.GetBool(request.Arguments, "replace") ? "Replace" : "Merge";
        var removeDesc = remove.Length > 0 ? $" Remove: {Summarize(remove.ToList())}." : string.Empty;
        return $"{mode} {codes.Count} device code{(codes.Count == 1 ? "" : "s")} into the project config" +
               (codes.Count > 0 ? $": {Summarize(codes)}." : ".") + removeDesc;
    }

    private static string BuildEnsureDeviceTypes(McpToolRequest request)
    {
        var codes = ToolArguments.GetStringArray(request.Arguments, "codes");
        return codes.Length > 0
            ? $"Create missing family types for device codes {Summarize(codes.ToList())} by duplicating their sourceType."
            : "Create every missing family type of the device code map by duplicating its sourceType.";
    }

    private static string BuildPlaceAtWall(McpToolRequest request)
    {
        var items = RoomDevices.DevicePlacementService.ParseArray(request.Arguments, "placements");
        var codes = items.Select(i => ToolArguments.GetString(i, "deviceCode")).Distinct().ToList();
        var rooms = items.Select(i => ToolArguments.GetString(i, "roomNumber")).Distinct().ToList();
        return $"Place {items.Count} wall device placement{(items.Count == 1 ? "" : "s")} ({Summarize(codes)}) " +
               $"in room{(rooms.Count == 1 ? "" : "s")} {Summarize(rooms)}.";
    }

    private static string BuildPlaceInRoom(McpToolRequest request)
    {
        var code = ToolArguments.GetString(request.Arguments, "deviceCode");
        var strategy = ToolArguments.GetString(request.Arguments, "strategy", "center");
        var rooms = ToolArguments.GetStringArray(request.Arguments, "roomNumbers").ToList();
        var filter = ToolArguments.GetString(request.Arguments, "roomFilter");
        var target = rooms.Count > 0 ? $"room{(rooms.Count == 1 ? "" : "s")} {Summarize(rooms)}" : $"rooms matching '{filter}'";
        return $"Place '{code}' devices ({strategy}) in {target}. The preview lists the exact count.";
    }

    private static string BuildAdjust(McpToolRequest request, string arrayKey, string verb)
    {
        var count = RoomDevices.DevicePlacementService.ParseArray(request.Arguments, arrayKey).Count
                    + ToolArguments.GetLongArray(request.Arguments, "elementIds").Length;
        return $"{verb} {count} element{(count == 1 ? "" : "s")}. The preview lists every change.";
    }

    private static string BuildAssignRoom(McpToolRequest request)
    {
        var ids = ToolArguments.GetLongArray(request.Arguments, "elementIds");
        var codes = ToolArguments.GetStringArray(request.Arguments, "codes");
        var parameter = ToolArguments.GetString(request.Arguments, "roomParameter");
        var target = ids.Length > 0 ? $"{ids.Length} element{(ids.Length == 1 ? "" : "s")}"
            : codes.Length > 0 ? $"devices with codes {Summarize(codes.ToList())}" : "all devices of the device code map";
        var into = parameter.Length > 0 ? $"'{parameter}'" : "the configured room parameter";
        return $"Write room numbers into {into} for {target}.";
    }

    private static string BuildCreateCableType(McpToolRequest request)
    {
        var parsed = CableTypeDuplicator.ParseRequest(request.Arguments);
        var source = parsed.SourceTypeId != 0
            ? $"type ID:{parsed.SourceTypeId}"
            : $"'{(parsed.SourceTypeName.Length > 0 ? parsed.SourceTypeName : "(only cable type)")}'";
        var names = parsed.Items.Select(i => i.NewName).ToList();
        var parameterCount = parsed.Items.Sum(i => i.Parameters.Count);
        var parameterDesc = parameterCount > 0
            ? $" Sets {parameterCount} type parameter value{(parameterCount == 1 ? "" : "s")}."
            : string.Empty;
        return $"Create {names.Count} cable type{(names.Count == 1 ? "" : "s")} by duplicating {source}: " +
               $"{Summarize(names)}. Existing names: {parsed.IfExists}.{parameterDesc}";
    }

    /// <summary>Renders a short, bounded preview of a name list for the approval summary.</summary>
    private static string Summarize(List<string> values)
    {
        const int shown = 3;
        var head = string.Join(", ", values.Take(shown));
        return values.Count > shown ? $"{head} (+{values.Count - shown} more)" : head;
    }

    private static string BuildSetViewCropRegions(McpToolRequest request)
    {
        var referenceViewId = ToolArguments.GetLong(request.Arguments, "referenceViewId", 0L);
        var targetViewIds = ToolArguments.GetLongArray(request.Arguments, "targetViewIds");
        return $"Copy crop region from reference view ID:{referenceViewId} to " +
               $"{targetViewIds.Length} target view{(targetViewIds.Length == 1 ? "" : "s")}.";
    }

    private static string BuildApplyViewTemplate(McpToolRequest request)
    {
        var viewTemplateId = ToolArguments.GetLong(request.Arguments, "viewTemplateId", 0L);
        var viewIds        = ToolArguments.GetLongArray(request.Arguments, "viewIds");
        var viewTypes      = ToolArguments.GetStringArray(request.Arguments, "viewTypes");
        var nameFilter     = ToolArguments.GetString(request.Arguments, "nameFilter");
        var limit          = ToolArguments.GetInt(request.Arguments, "limit", 500);

        var templatePart = viewTemplateId > 0 ? $"template ID:{viewTemplateId}" : "view template";

        string targetPart;
        if (viewIds.Length > 0)
            targetPart = $"{viewIds.Length} view{(viewIds.Length == 1 ? "" : "s")}";
        else
        {
            var parts = new System.Collections.Generic.List<string>();
            if (viewTypes.Length > 0) parts.Add($"types [{string.Join(", ", viewTypes)}]");
            if (!string.IsNullOrWhiteSpace(nameFilter)) parts.Add($"name contains '{nameFilter}'");
            targetPart = parts.Count > 0
                ? $"views matching {string.Join(" + ", parts)} (limit {limit})"
                : $"all views (limit {limit})";
        }

        return $"Apply {templatePart} to {targetPart}.";
    }

    private static string BuildRenameViews(McpToolRequest request)
    {
        var viewIds = ToolArguments.GetLongArray(request.Arguments, "viewIds");
        var mode    = ToolArguments.GetString(request.Arguments, "mode");
        var target = ToolArguments.GetString(request.Arguments, "target", "Name");
        return $"Update {viewIds.Length} view{(viewIds.Length == 1 ? "" : "s")} target '{target}' using mode '{mode}'.";
    }

    private static string BuildRenameSheets(McpToolRequest request)
    {
        var sheetIds = ToolArguments.GetLongArray(request.Arguments, "sheetIds");
        var mode     = ToolArguments.GetString(request.Arguments, "mode");
        return $"Rename {sheetIds.Length} sheet{(sheetIds.Length == 1 ? "" : "s")} using mode '{mode}'.";
    }

    private static string BuildApplySheetNaming(McpToolRequest request)
    {
        var sheetIds = ToolArguments.GetLongArray(request.Arguments, "sheetIds");
        var sheetNumbers = ToolArguments.GetStringArray(request.Arguments, "sheetNumbers");
        var count = sheetIds.Length > 0 ? sheetIds.Length : sheetNumbers.Length;
        var target = ToolArguments.GetString(request.Arguments, "targetParameter");
        var scope = count > 0 ? $"{count} selected sheet{(count == 1 ? "" : "s")}" : "the filtered sheets";
        return $"Apply parameter-driven naming to {scope}; target '{target}'.";
    }

    private static string BuildSetSheetParametersBulk(McpToolRequest request)
    {
        var sheetIds  = ToolArguments.GetLongArray(request.Arguments, "sheetIds");
        var sheetNums = ToolArguments.GetStringArray(request.Arguments, "sheetNumbers");
        var count = sheetIds.Length > 0 ? sheetIds.Length : sheetNums.Length;
        var paramCount = CountDictionary(request.Arguments, "parameters");
        var paramPart = paramCount > 0 ? $", {paramCount} parameter{(paramCount == 1 ? "" : "s")}" : "";
        return $"Set parameters on {count} sheet{(count == 1 ? "" : "s")}{paramPart}.";
    }

    private static string BuildSetViewParametersBulk(McpToolRequest request)
    {
        var viewIds    = ToolArguments.GetLongArray(request.Arguments, "viewIds");
        var paramCount = CountDictionary(request.Arguments, "parameters");
        var paramPart  = paramCount > 0 ? $", {paramCount} parameter{(paramCount == 1 ? "" : "s")}" : "";
        return $"Set parameters on {viewIds.Length} view{(viewIds.Length == 1 ? "" : "s")}{paramPart}.";
    }

    private static string BuildCreateSheetsFromTable(McpToolRequest request)
    {
        var rowCount = CountRows(request.Arguments);
        var titleBlockId = ToolArguments.GetLong(request.Arguments, "titleBlockId");
        var titleBlockPart = titleBlockId > 0 ? $" (titleBlock ID:{titleBlockId})" : "";
        return $"Create {rowCount} sheet{(rowCount == 1 ? "" : "s")} from table{titleBlockPart}.";
    }
    // ── Private helpers ────────────────────────────────────────────────────

    /// <summary>Counts rows from the 'rows' argument — handles JArray, object[], and JSON string.</summary>
    private static int CountRows(Dictionary<string, object?> args)
    {
        if (!args.TryGetValue("rows", out var val)) return 0;
        if (val is Newtonsoft.Json.Linq.JArray ja) return ja.Count;
        if (val is string s) { try { return Newtonsoft.Json.Linq.JArray.Parse(s).Count; } catch { return 0; } }
        if (val is System.Collections.IEnumerable e) { try { return e.Cast<object>().Count(); } catch { return 0; } }
        return 0;
    }

    /// <summary>Counts entries in a named dictionary/object argument — handles JObject and IDictionary.</summary>
    private static int CountDictionary(Dictionary<string, object?> args, string key)
    {
        if (!args.TryGetValue(key, out var val)) return 0;
        if (val is Newtonsoft.Json.Linq.JObject jo) return jo.Count;
        if (val is System.Collections.IDictionary d) return d.Count;
        return 0;
    }

    /// <summary>Counts items in a named JArray argument (e.g. "updates", "rows").</summary>
    private static int CountArray(Dictionary<string, object?> args, string key)
    {
        if (!args.TryGetValue(key, out var val)) return 0;
        if (val is Newtonsoft.Json.Linq.JArray ja) return ja.Count;
        if (val is string s) { try { return Newtonsoft.Json.Linq.JArray.Parse(s).Count; } catch { return 0; } }
        if (val is System.Collections.IEnumerable e) { try { return e.Cast<object>().Count(); } catch { return 0; } }
        return 0;
    }

    // ── File System ───────────────────────────────────────────────────────────

    private static string BuildFileWriteText(McpToolRequest request)
    {
        var path = ToolArguments.GetString(request.Arguments, "filePath");
        var overwrite = ToolArguments.GetBool(request.Arguments, "overwrite");
        var content = ToolArguments.GetString(request.Arguments, "content");
        var preview = content.Length > 80 ? content[..80] + "…" : content;
        return $"Write file: {path} ({content.Length:N0} chars). Overwrite={overwrite}.\nPreview: {preview}";
    }

    // ── Excel Modifier ────────────────────────────────────────────────────────

    private static string BuildExcelUpdateCells(McpToolRequest request)
    {
        var path = ToolArguments.GetString(request.Arguments, "filePath");
        var sheet = ToolArguments.GetString(request.Arguments, "worksheetName");
        var count = CountArray(request.Arguments, "updates");
        return $"Update {count} cell(s) in sheet '{sheet}'\nFile: {path}";
    }

    private static string BuildExcelInsertRows(McpToolRequest request)
    {
        var path = ToolArguments.GetString(request.Arguments, "filePath");
        var sheet = ToolArguments.GetString(request.Arguments, "worksheetName");
        var insertAt = ToolArguments.GetInt(request.Arguments, "insertAtRow");
        var count = CountArray(request.Arguments, "rows");
        return $"Insert {count} row(s) at row {insertAt} in sheet '{sheet}'\nFile: {path}";
    }

    private static string BuildExcelAppendTableRows(McpToolRequest request)
    {
        var path = ToolArguments.GetString(request.Arguments, "filePath");
        var sheet = ToolArguments.GetString(request.Arguments, "worksheetName");
        var count = CountArray(request.Arguments, "rows");
        return $"Append {count} row(s) to sheet '{sheet}'\nFile: {path}";
    }

    private static string BuildDeleteViews(McpToolRequest request)
    {
        var viewIds = ToolArguments.GetLongArray(request.Arguments, "viewIds");
        return $"DESTRUCTIVE: Delete {viewIds.Length} view{(viewIds.Length == 1 ? "" : "s")}. Manual approval required.";
    }

    private static string BuildDeleteSheets(McpToolRequest request)
    {
        var sheetIds = ToolArguments.GetLongArray(request.Arguments, "sheetIds");
        return $"DESTRUCTIVE: Delete {sheetIds.Length} sheet{(sheetIds.Length == 1 ? "" : "s")}. Manual approval required.";
    }

    private static string BuildDeleteElements(McpToolRequest request)
    {
        var elementCount = ToolArguments.GetLongArray(request.Arguments, "elementIds").Distinct().Count();
        return $"DESTRUCTIVE: Delete {elementCount} element{(elementCount == 1 ? "" : "s")} plus dependent elements. Manual approval required.";
    }

    private static string DocumentSuffix(McpToolRequest request)
        => ToolArguments.GetString(request.Arguments, "document") is { Length: > 0 } doc ? $" in '{doc}'" : string.Empty;

    private static string BuildOpenDocument(McpToolRequest request)
    {
        var path = ToolArguments.GetString(request.Arguments, "path");
        var mode = ToolArguments.GetString(request.Arguments, "mode");
        var worksets = request.Arguments.TryGetValue("worksets", out var w) && w is JArray array
            ? string.Join(", ", array.Select(t => t.ToString()))
            : ToolArguments.GetString(request.Arguments, "worksets", "all");
        var how = mode.ToLowerInvariant() switch
        {
            "detach" => "detached from central (worksets kept)",
            "plain" => "as a plain file",
            _ => "as a new local copy of its central (or plainly when it is not workshared)"
        };
        var activate = ToolArguments.GetBool(request.Arguments, "activate") ? ", and activate it" : ", without activating it";
        return $"Open '{System.IO.Path.GetFileName(path)}' {how} (worksets: {worksets}){activate}. Nothing in central changes until revit_sync_with_central.";
    }

    private static string BuildSetWorkset(McpToolRequest request)
    {
        var parts = new List<string>();
        if (ToolArguments.GetString(request.Arguments, "activeWorkset") is { Length: > 0 } active) parts.Add($"make '{active}' the active workset");
        var ids = ToolArguments.GetLongArray(request.Arguments, "elementIds").Distinct().Count();
        if (ids > 0) parts.Add($"move {ids} element(s) to workset '{ToolArguments.GetString(request.Arguments, "workset")}'");
        return (parts.Count > 0 ? char.ToUpperInvariant(parts[0][0]) + string.Join(" and ", parts).Substring(1) : "Change worksets") + DocumentSuffix(request) + ".";
    }

    private static string BuildCheckpointRollback(McpToolRequest request)
    {
        var id = ToolArguments.GetString(request.Arguments, "checkpointId");
        var force = ToolArguments.GetBool(request.Arguments, "force") ? " including elements the user changed (force)" : string.Empty;
        return $"DESTRUCTIVE: Rollback to checkpoint {id}{force}: delete elements added since, restore snapshotted values and locations. " +
               "Deleted elements are NOT restored. Reversible with one Revit undo.";
    }

    private static string BuildMemoryRemember(McpToolRequest request)
    {
        var key = ToolArguments.GetString(request.Arguments, "key");
        var value = ClipTo(ToolArguments.GetString(request.Arguments, "value"), 160);
        var reason = ClipTo(ToolArguments.GetString(request.Arguments, "reason"), 160);
        return $"Remember in project memory (shared with everyone on the project) '{key}': {value} — because {reason}";
    }

    private static string BuildMemoryForget(McpToolRequest request)
    {
        var ids = ToolArguments.GetStringArray(request.Arguments, "ids");
        var reason = ToolArguments.GetString(request.Arguments, "reason");
        return $"Retire {ids.Length} memory entr{(ids.Length == 1 ? "y" : "ies")} (kept as history)" +
               (reason.Length > 0 ? " — because " + ClipTo(reason, 160) : ".");
    }

    private static string BuildMemoryReview(McpToolRequest request)
    {
        var action = ToolArguments.GetString(request.Arguments, "action");
        var ids = ToolArguments.GetStringArray(request.Arguments, "ids");
        var proposal = ToolArguments.GetString(request.Arguments, "proposal");
        var what = action switch
        {
            "accept" => $"accept consolidation proposal {proposal} (changes the project's shared memory)",
            "reject" => $"reject consolidation proposal {proposal}",
            "promote" => $"propose {ids.Length} entr{(ids.Length == 1 ? "y" : "ies")} for company memory",
            _ => $"{action} {ids.Length} entr{(ids.Length == 1 ? "y" : "ies")} of the project's shared memory"
        };
        var first = ids.Length > 0 ? " (" + string.Join(", ", ids.Take(3)) + (ids.Length > 3 ? ", …" : "") + ")" : string.Empty;
        return $"Requested from a model page: {what}{first}. Approve only if you clicked this on the memory review page.";
    }

    private static string ClipTo(string text, int max) => text.Length <= max ? text : text.Substring(0, max) + "…";

    private static string BuildCreateSkill(McpToolRequest request)
    {
        var skillId = ToolArguments.GetString(request.Arguments, "skillId");
        var name    = ToolArguments.GetString(request.Arguments, "name");
        var count   = CountArray(request.Arguments, "tasks");
        return $"Create skill '{name}' ({skillId}) with {count} task{(count == 1 ? "" : "s")} in the skill library. Writes a .skill.json file.";
    }

    private static string BuildPlaceDimensions(McpToolRequest request)
    {
        var kind = ToolArguments.GetString(request.Arguments, "kind", "aligned");
        var ids = ToolArguments.GetLongArray(request.Arguments, "elementIds");
        var viewId = ToolArguments.GetLong(request.Arguments, "viewId");
        var viewPart = viewId > 0 ? $" in view ID:{viewId}" : " in the active view";
        return $"Place {kind} dimension(s) referencing {ids.Length} element{(ids.Length == 1 ? "" : "s")}{viewPart}. Runs in transaction, supports Undo.";
    }

    private static string BuildUpdateSkill(McpToolRequest request)
    {
        var skillId = ToolArguments.GetString(request.Arguments, "skillId");
        var fields  = new List<string>();
        foreach (var key in new[] { "name", "description", "version", "author", "tasks", "stopOnCriticalFailure", "requiresUserConfirmationBeforeModelChanges" })
            if (request.Arguments.ContainsKey(key)) fields.Add(key);
        var fieldPart = fields.Count > 0 ? string.Join(", ", fields) : "no fields";
        return $"Update skill '{skillId}' ({fieldPart}). Rewrites its .skill.json file.";
    }

    private static string BuildCreateClashReviewView(McpToolRequest request)
    {
        var clashId = ToolArguments.GetString(request.Arguments, "clashId", "");
        var padding = request.Arguments.TryGetValue("sectionBoxPaddingMm", out var p) ? p?.ToString() ?? "1000" : "1000";
        return string.IsNullOrWhiteSpace(clashId)
            ? $"Create or reuse the 'MCP Clash Review' 3D view (no section box override)."
            : $"Create or reuse the 'MCP Clash Review' 3D view and scope section box to clash '{clashId}' with {padding}mm padding.";
    }

    private static string BuildFocusClash(McpToolRequest request)
    {
        var clashId = ToolArguments.GetString(request.Arguments, "clashId", "?");
        var padding = request.Arguments.TryGetValue("sectionBoxPaddingMm", out var p) ? p?.ToString() ?? "1000" : "1000";
        return $"Activate 'MCP Clash Review' view, frame section box around clash '{clashId}' ({padding}mm padding), and select the clash elements.";
    }

    private static string BuildSelectClashElements(McpToolRequest request)
    {
        var clashId = ToolArguments.GetString(request.Arguments, "clashId", "?");
        return $"Select the source and target elements of clash '{clashId}' in the Revit UI. Linked-model targets will select the link instance.";
    }
}
