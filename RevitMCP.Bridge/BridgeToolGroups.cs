namespace RevitMCP.Bridge;

/// <summary>
/// Explicit tool grouping for the MCP surface (#66). Every bridge tool belongs to exactly one group;
/// profiles are built from groups. Assignment is an exact-name table for tools whose name does not
/// say where they belong, then ordered name rules. Pure — unit tested in RevitMCP.Tests, including
/// "every tool has a group" and "the full profile loses nothing".
/// </summary>
public static class BridgeToolGroups
{
    public const string Core = "core";
    public const string Discovery = "discovery";
    public const string Graph = "graph";

    /// <summary>Group name → one-line description (also shown by revit_tools_search).</summary>
    public static readonly IReadOnlyDictionary<string, string> Descriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [Core] = "Connection, instance routing, selection, live reads by element id, memory recall and remember",
        [Discovery] = "Search, describe, load and call any connector tool",
        [Graph] = "Model graph: build, status, summary, query, route (cheap id-first discovery)",
        ["query"] = "Broad element queries, parameter filters, grouping, query presets, parameter QA, phases, design options, model health audit; geometry, boxes, ray casts",
        ["edit"] = "Generic model edits: parameters, move/align/rotate/elevation, pin/unpin and flip facing/hand, mirror/array, groups (list, create, ungroup, place), delete/duplicate/rename, family types, placement, families (list, load, reload, purge unused), project and shared parameters (list, create, bind categories), change the type of existing instances, element and view phases, model datums (list/create/edit levels, grids, reference planes)",
        ["familyeditor"] = "Family Editor authoring of loadable 3D families: create from a template, inspect, reference planes and constraints, solid and void forms, parameters and types, materials, MEP connectors, nested components and visibility, flex tests, forms from CAD profiles",
        ["devices"] = "Room geometry, device codes, room-based device placement and device/fire-alarm audits",
        ["electrical"] = "Circuits, panels, wires/cables, voltage drop, fire alarm circuits, patch panels, cable tray and conduit runs (containment)",
        ["panelschematics"] = "PanelSchematics plugin (Kilbiskeemid): panel tables, empty rows, circuit row parameters, its Extensible Storage data",
        ["lightcalcs"] = "LightCalcs plugin (lighting calculations): its state and areas, rooms, luminaire types and their light files, setting a light file, trying layouts without placing them, running a calculation and its results, escape routes and open areas for emergency lighting, the PDF report, drawing results in a plan view",
        ["ifc"] = "IFC links, IFC spaces to rooms, linked-model element queries",
        ["views"] = "Views, sheets, schedules (read definitions and rows, create, edit, place on sheets, export), title blocks, revisions, view templates, view filters",
        ["tags"] = "Tags, dimensions, text notes, detail lines, filled regions and their types, view alignment",
        ["coordination"] = "Clash detection, clash review, BCF files (read, match to the model, re-check), clash fix proposals and verified fixes, issue reports",
        ["cad"] = "DWG/CAD imports, overrides and placement from CAD",
        ["pages"] = "Model pages: publish a generated HTML report as a local page whose rows select elements in Revit, show live parameter values and can be edited",
        ["memory"] = "Shared memory: list, review page, forget, weekly consolidation (recall and remember are in core)",
        ["documents"] = "Open documents: open your own local copy, close, activate, worksets, ownership/checkout/relinquish, reload latest, link DWG files into views, reload/remove DWG/IFC/RVT links, link visibility, save and sync with central, copy views, types and elements from another open project or template",
        ["autonomy"] = "Checkpoints, Revit model warnings, what changed since a checkpoint (change diff) and rollback; plans (one approval for several write steps); jobs the connector runs by itself",
        ["skills"] = "Skill builder and skill runs",
        ["office"] = "Configuration, files, Excel, standards lookup, delivery checks, monthly usage report",
        ["output"] = "Export sheets and views to PDF/DWG/DXF (EliteSheets merge rule and file names), the model to IFC, export setups, export followed by the delivery check"
    };

    private static readonly Dictionary<string, string> Exact = Build(
        (Core, new[]
        {
            "revit_get_connection_status", "revit_list_instances", "revit_select_instance", "revit_get_selected_elements",
            "revit_inspect_selected_elements", "revit_get_elements_info", "revit_get_element_parameters", "revit_count_elements",
            "revit_get_approval_status", "revit_list_open_documents", "revit_memory_recall", "revit_memory_remember"
        }),
        (Discovery, new[] { "revit_tools_search", "revit_tools_describe", "revit_tools_call", "revit_tools_load" }),
        ("devices", new[]
        {
            "revit_list_levels", "revit_get_room_geometry", "revit_get_room_walls", "revit_get_device_codes", "revit_set_device_codes",
            "revit_preview_ensure_device_types", "revit_ensure_device_types", "revit_preview_place_at_wall", "revit_place_at_wall",
            "revit_preview_place_in_room", "revit_place_in_room", "revit_check_devices_per_room", "revit_check_device_alignment",
            "revit_check_coverage", "revit_check_fire_alarm", "revit_preview_assign_room_to_elements", "revit_assign_room_to_elements",
            "revit_get_linked_elements_in_room", "revit_export_view_image", "revit_get_element_rooms", "revit_get_room_boundaries"
        }),
        ("edit", new[]
        {
            "revit_preview_rotate_elements", "revit_rotate_elements", "revit_preview_set_elevation", "revit_set_elevation",
            "revit_preview_move_elements", "revit_move_elements", "revit_preview_copy_elements", "revit_copy_elements",
            "revit_preview_place_on_face", "revit_place_on_face",
            // Transforms and groups (#108)
            "revit_preview_mirror_elements", "revit_mirror_elements", "revit_preview_array_elements", "revit_array_elements",
            "revit_list_groups", "revit_preview_create_group", "revit_create_group", "revit_ungroup", "revit_ungroup_and_delete_type",
            "revit_preview_place_group_instances", "revit_place_group_instances",
            "revit_preview_align_elements", "revit_align_elements",
            "revit_preview_delete", "revit_delete", "revit_preview_duplicate", "revit_duplicate", "revit_preview_rename", "revit_rename",
            "revit_set_parameter", "revit_set_parameters_bulk", "revit_place_family_instances", "revit_preview_edit_family_types",
            "revit_edit_family_types", "revit_list_family_types", "revit_create_lines", "revit_list_extensible_storage_schemas",
            "revit_read_extensible_storage",
            // Families and parameters (#102)
            "revit_list_families", "revit_preview_load_family", "revit_load_family", "revit_reload_family",
            "revit_preview_purge_unused", "revit_purge_unused", "revit_list_project_parameters", "revit_list_shared_parameters",
            "revit_preview_create_parameters", "revit_create_parameters", "revit_bind_parameter_categories",
            "revit_preview_delete_parameters", "revit_delete_parameters",
            // One value per element (#165)
            "revit_preview_set_parameter_values", "revit_set_parameter_values",
            // Change the type of existing instances (#159)
            "revit_preview_change_element_type", "revit_change_element_type",
            // Pin and flip (#162)
            "revit_preview_set_pin_state", "revit_set_pin_state", "revit_preview_flip_family_instances", "revit_flip_family_instances",
            // Model datums (#164)
            "revit_list_datums", "revit_preview_create_datums", "revit_create_datums", "revit_preview_edit_datums", "revit_edit_datums",
            // Family creation (#147)
            "revit_preview_create_detail_family", "revit_create_detail_family", "revit_get_family_contents",
            "revit_preview_edit_detail_family", "revit_edit_detail_family",
            // Label families
            "revit_list_label_families", "revit_preview_create_label_family", "revit_create_label_family",
            // Model state (#109)
            "revit_preview_set_phase", "revit_set_phase", "revit_set_view_phase"
        }),
        ("query", new[]
        {
            "revit_find_elements_by_parameter", "revit_group_by_parameter", "revit_group_elements", "revit_get_available_parameters",
            "revit_list_query_presets", "revit_run_query_preset", "revit_select_elements", "revit_select_elements_by_query",
            "revit_check_parameter_completeness", "revit_list_parameter_qa_rule_sets", "revit_run_parameter_qa_rule_set",
            "revit_export_query_to_excel", "revit_export_list_to_excel",
            // Geometry queries (#107)
            "revit_get_element_geometry", "revit_find_elements_in_box", "revit_find_elements_near", "revit_find_nearest_surface",
            "revit_check_line_of_sight", "revit_measure_clearance",
            // Model state (#109)
            "revit_list_phases", "revit_list_design_options", "revit_audit_model"
        }),
        ("tags", new[]
        {
            "revit_create_text_notes", "revit_get_text_notes", "revit_preview_set_text_notes", "revit_set_text_notes", "revit_annotate_detail_lines", "revit_preview_align_in_view", "revit_align_in_view",
            // Lines and overlaps (#140, #141)
            "revit_set_line_geometry", "revit_create_rectangle", "revit_check_annotation_overlaps",
            // Arcs, circles and polylines (#161)
            "revit_preview_create_curves", "revit_create_curves",
            // #135: filled region names match no keyword, and "preview" contains "view".
            "revit_list_filled_regions", "revit_list_filled_region_types", "revit_preview_create_filled_regions", "revit_create_filled_regions",
            "revit_preview_edit_filled_regions", "revit_edit_filled_regions", "revit_preview_set_filled_region_types", "revit_set_filled_region_types",
            // Line styles of a project or a family document.
            "revit_list_line_styles", "revit_preview_set_line_styles", "revit_set_line_styles",
            // Line and fill patterns of a project or a family document.
            "revit_list_line_patterns", "revit_preview_set_line_patterns", "revit_set_line_patterns",
            "revit_list_fill_patterns", "revit_preview_set_fill_patterns", "revit_set_fill_patterns",
            // Text types and dimension types.
            "revit_list_text_types", "revit_preview_set_text_types", "revit_set_text_types",
            "revit_preview_set_dimension_types", "revit_set_dimension_types",
            // Room, space and area tags; text of existing dimensions.
            "revit_preview_place_room_tags", "revit_place_room_tags", "revit_preview_set_dimension_text", "revit_set_dimension_text",
            // Add/Remove Host: one tag on several elements.
            "revit_preview_set_tag_hosts", "revit_set_tag_hosts",
            // Object styles, and what uses a line style or filled region type before it is deleted.
            "revit_list_object_styles", "revit_preview_set_object_styles", "revit_set_object_styles",
            "revit_get_style_usage", "revit_preview_delete_styles", "revit_delete_styles",
            // Keynotes: the table behind keynote tags ("preview" contains "view").
            "revit_get_keynotes", "revit_preview_reload_keynote_table", "revit_reload_keynote_table"
        }),
        ("ifc", new[] { "revit_query_linked_elements", "revit_select_linked_elements" }),
        // #103: "schedulable" does not contain the "schedule" keyword.
        ("views", new[] { "revit_list_schedulable_fields", "revit_list_filterable_parameters" }),
        // Legends: "legend" matches no keyword.
        ("views", new[] { "revit_list_legends", "revit_preview_populate_legend", "revit_populate_legend" }),
        // Per-element hide and graphic overrides in one view (#160): "graphics" matches no keyword.
        ("views", new[] { "revit_get_element_graphics", "revit_preview_set_element_graphics", "revit_set_element_graphics" }),
        ("cad", new[] { "revit_create_panel_schematic_symbol_from_dwg" }),
        ("documents", new[]
        {
            "revit_activate_document", "revit_preview_reload_links_from", "revit_reload_links_from", "revit_preview_remove_links",
            "revit_remove_links", "revit_preview_set_link_visibility", "revit_set_link_visibility", "revit_save_document",
            "revit_preview_link_dwg", "revit_link_dwg",
            "revit_preview_link_models", "revit_link_models", "revit_link_operation_status", "revit_list_link_operations",
            "revit_request_link_cancel", "revit_reconcile_link_operation",
            "revit_sync_with_central",
            "revit_open_document", "revit_close_document", "revit_list_worksets", "revit_preview_set_workset", "revit_set_workset",
            "revit_preview_create_worksets", "revit_create_worksets", "revit_preview_rename_worksets", "revit_rename_worksets",
            "revit_preview_set_workset_visibility", "revit_set_workset_visibility",
            "revit_get_ownership", "revit_checkout_elements", "revit_relinquish", "revit_reload_latest"
        }),
        // Copy between open documents: "preview" contains "view".
        ("documents", new[] { "revit_preview_copy_from_document", "revit_copy_from_document" }),
        ("pages", new[] { "revit_publish_page", "revit_list_pages", "revit_remove_page" }),
        ("autonomy", new[]
        {
            "revit_get_warnings", "revit_checkpoint_create", "revit_checkpoint_diff", "revit_checkpoint_list", "revit_checkpoint_remove",
            "revit_preview_checkpoint_rollback", "revit_checkpoint_rollback",
            "revit_plan_submit", "revit_plan_status", "revit_plan_close", "revit_plan_use",
            "revit_job_submit", "revit_job_status", "revit_job_list", "revit_job_remove", "revit_job_cancel", "revit_job_resume", "revit_job_report"
        }),
        ("memory", new[] { "revit_memory_list", "revit_memory_page", "revit_memory_forget", "revit_memory_consolidate" }),
        // MEP routing (#106): "preview" contains "view", and conduit/mep names match no electrical keyword.
        ("electrical", new[]
        {
            "revit_list_mep_curve_types", "revit_preview_create_mep_run", "revit_create_mep_run", "revit_connect_mep_curves",
            "revit_get_mep_run_summary"
        }),
        ("office", new[] { "revit_usage_report" }),
        // #105: "preview" contains "view" and the export names match no other keyword.
        ("output", new[] { "revit_list_export_setups", "revit_preview_export", "revit_export", "revit_export_and_check" }),
        ("coordination", new[] { "revit_export_issues", "revit_merge_issue_reports", "revit_bcf_read", "revit_bcf_check" }));

    /// <summary>Ordered rules for everything not in the exact table: the first keyword found in the name wins.</summary>
    private static readonly (string Keyword, string Group)[] Rules =
    {
        ("revit_graph_", Graph),
        // #168: before every other rule, since these names contain "preview", "dimension" and "connector".
        ("model_family", "familyeditor"),
        // Before the electrical rules: these names contain "panel" and "circuit".
        ("revit_panelschematics_", "panelschematics"),
        ("revit_lightcalcs_", "lightcalcs"),
        ("config_", "office"), ("file_", "office"), ("excel_", "office"), ("standards_", "office"), ("delivery_", "office"),
        ("skill", "skills"),
        ("clash", "coordination"),
        ("ifc", "ifc"),
        ("cad", "cad"),
        // Electrical before tags: "voltage" contains "tag".
        ("circuit", "electrical"), ("panel", "electrical"), ("wire", "electrical"), ("cable", "electrical"),
        ("voltage", "electrical"), ("fire_alarm", "electrical"), ("electrical", "electrical"), ("data_device", "electrical"),
        ("tag", "tags"), ("dimension", "tags"),
        ("view", "views"), ("sheet", "views"), ("schedule", "views"), ("titleblock", "views"), ("revision", "views")
    };

    /// <summary>The group of a tool, or null when no rule covers it (the unit test forbids that).</summary>
    public static string? GroupOf(string toolName)
    {
        if (Exact.TryGetValue(toolName, out var g)) return g;
        foreach (var (keyword, group) in Rules)
            if (toolName.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0) return group;
        return null;
    }

    public static bool IsKnownGroup(string group) => Descriptions.ContainsKey(group);

    /// <summary>Groups always present in the core profile.</summary>
    public static readonly string[] CoreProfileGroups = [Core, Discovery, Graph];

    /// <summary>
    /// Tools of a group-based profile: the core groups plus <paramref name="extraGroups"/>.
    /// Unknown group names are returned in <paramref name="unknown"/>.
    /// </summary>
    public static List<string> SelectByGroups(IEnumerable<string> allTools, IEnumerable<string> extraGroups, out List<string> unknown)
    {
        var groups = new HashSet<string>(CoreProfileGroups, StringComparer.OrdinalIgnoreCase);
        unknown = [];
        foreach (var g in extraGroups.Select(x => x.Trim()).Where(x => x.Length > 0))
        {
            if (g.Equals("all", StringComparison.OrdinalIgnoreCase)) { groups.UnionWith(Descriptions.Keys); continue; }
            if (IsKnownGroup(g)) groups.Add(g); else unknown.Add(g);
        }
        return allTools.Where(t => GroupOf(t) is { } grp && groups.Contains(grp)).ToList();
    }

    private static Dictionary<string, string> Build(params (string Group, string[] Names)[] entries)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (group, names) in entries)
            foreach (var n in names)
                d[n] = group;
        return d;
    }
}
