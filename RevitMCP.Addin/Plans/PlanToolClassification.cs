namespace RevitMCP.Addin.Plans;

public enum PlanToolKind
{
    /// <summary>Not classified: a plan treats it as creating elements (the cautious choice).</summary>
    Unknown,
    Creates,
    Modifies
}

/// <summary>
/// Which write tools create elements (refused up front when a plan has AllowCreate=false) and which element
/// categories a plan ignores as side effects unless Strict (#99). One static table, unit tested against every
/// write tool the bridge advertises. Pure.
/// </summary>
public static class PlanToolClassification
{
    // Checked first: a name matching both lists is creating.
    private static readonly string[] CreatingPrefixes =
    {
        "revit_place_", "revit_create_", "revit_duplicate", "revit_copy_elements", "revit_draw_", "revit_annotate_",
        "revit_retag", "revit_ensure_", "revit_run_skill", "revit_apply_selected_tag_template", "convert_ifc_spaces_to_rooms",
        // #106: joining two trays or conduits places an elbow, union or transition fitting.
        "revit_connect_mep_",
        // Transforms and groups (#108): mirror-copies and array copies are new elements.
        "revit_mirror_elements", "revit_array_elements",
        // Loading a family adds the family and its types (#102).
        "revit_load_family",
        // Linking a DWG adds a CAD link type and its instance.
        "revit_link_dwg",
        // Linking an IFC or RVT adds a link type and its instance (#163).
        "revit_link_models", "revit_link_operation_run",
        // Copying view filters creates the filters in the target (#134).
        "revit_copy_view_filters",
        // Copying from another document creates views, types and elements in the target.
        "revit_copy_from_document",
        // #135: a reshape creates a replacement region; a type spec can duplicate a type.
        "revit_edit_filled_regions", "revit_set_filled_region_types",
        // A style the document does not have is created.
        "revit_set_line_styles",
        // A pattern the document does not have is created.
        "revit_set_line_patterns", "revit_set_fill_patterns",
        // A text or dimension type the document does not have is created by duplicating.
        "revit_set_text_types", "revit_set_dimension_types",
        // A subcategory the category does not have is created.
        "revit_set_object_styles",
        // Copies legend components and adds text notes and detail items to a legend.
        "revit_populate_legend",
        // Editing a loaded family reloads it; new types and nested families appear in the project.
        "revit_edit_detail_family",
        // #168: a model-family edit creates forms, parameters and types, and a loaded family is loaded back.
        "revit_edit_model_family",
        // Draws a calculation's results as filled regions, lines and labels in a view.
        "revit_lightcalcs_draw"
    };

    private static readonly string[] ModifyingPrefixes =
    {
        "revit_set_", "revit_move_", "revit_rotate_", "revit_align_", "revit_rename", "revit_apply_", "revit_assign_",
        "revit_add_elements_", "revit_change_", "revit_reassign_", "revit_edit_", "revit_select_", "revit_panelschematics_",
        "revit_focus_", "revit_copy_cad_", "revit_activate_", "revit_save_", "revit_sync_", "revit_reload_", "revit_remove_",
        "revit_delete", "revit_checkpoint_", "revit_memory_", "revit_export", "revit_update_skill", "revit_plan_", "revit_job_",
        "revit_open_", "revit_close_", "revit_checkout_", "revit_relinquish", "revit_purge_", "revit_bind_parameter_", "revit_ungroup",
        "revit_page_", "revit_reconcile_link_", "revit_request_link_", "sync_ifc_", "config_", "file_", "excel_",
        // Change connector files or records, not the model (H1).
        "revit_flip_",
        // A calculation or a chosen light file is saved in the LightCalcs plugin, beside the model.
        // A report is a file.
        "revit_lightcalcs_",
        // Takes a circuit off its panel; the circuit and its elements stay.
        "revit_disconnect_circuit_",
        "standards_", "revit_usage_", "revit_propose_", "revit_manage_project_skill_", "revit_configure_"
        // "revit_export" (no underscore) also covers revit_export and revit_export_and_check (#105): they write files only.
    };

    public static PlanToolKind Classify(string toolName)
    {
        foreach (var prefix in CreatingPrefixes)
            if (toolName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return PlanToolKind.Creates;
        foreach (var prefix in ModifyingPrefixes)
            if (toolName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return PlanToolKind.Modifies;
        return PlanToolKind.Unknown;
    }

    /// <summary>Creates elements, or is not classified (and so treated as if it did).</summary>
    public static bool MayCreate(string toolName) => Classify(toolName) != PlanToolKind.Modifies;

    /// <summary>
    /// Built-in categories Revit changes as a side effect of the elements a call is about: annotation that follows
    /// its host (every OST_*Tags, dimensions, spot dimensions, view markers, viewports, revision clouds) and the
    /// electrical systems and wires a moved or re-parameterised device drags along.
    /// </summary>
    private static readonly HashSet<string> Incidental = new(StringComparer.OrdinalIgnoreCase)
    {
        "OST_Dimensions", "OST_SpotElevations", "OST_SpotCoordinates", "OST_SpotSlopes",
        "OST_Viewports", "OST_RevisionClouds", "OST_Elev", "OST_ElevationMarks", "OST_Sections", "OST_SectionHeads",
        "OST_Callouts", "OST_CalloutHeads", "OST_ReferenceViewer", "OST_Wire", "OST_ElectricalCircuit",
        "OST_ElectricalInternalCircuits"
    };

    /// <summary>
    /// True for a side-effect category. An element with no category (sketches, internal bookkeeping) is incidental too.
    /// </summary>
    public static bool IsIncidental(string? builtInCategory)
    {
        if (string.IsNullOrEmpty(builtInCategory)) return true;
        return Incidental.Contains(builtInCategory!) || builtInCategory!.EndsWith("Tags", StringComparison.OrdinalIgnoreCase);
    }
}
