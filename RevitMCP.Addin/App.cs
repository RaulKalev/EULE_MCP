using Autodesk.Revit.UI;
using Autodesk.Revit.DB.Events;
using RevitMCP.Addin.Approval;
using RevitMCP.Addin.Logging;
using RevitMCP.Addin.Services;
using RevitMCP.Addin.Tools;
using RevitMCP.Addin.Tools.Configuration;
using RevitMCP.Addin.Tools.Delivery;
using RevitMCP.Addin.Tools.Documents;
using RevitMCP.Addin.Tools.Excel;
using RevitMCP.Addin.Tools.FileSystem;
using RevitMCP.Addin.Tools.Graph;
#if !REVIT2024
using RevitMCP.Addin.Tools.IfcSpaceToRoom;
#endif
using RevitMCP.Addin.Tools.LightCalcs;
using RevitMCP.Addin.Tools.PanelSchematics;
using RevitMCP.Addin.Tools.ParameterQA;
using RevitMCP.Addin.Tools.Reports;
using RevitMCP.Addin.Tools.Standards;
using RevitMCP.Addin.UI.ViewModels;
using RevitMCP.Addin.Village.Hosting;
using RevitMCP.Core.Configuration;
using ricaun.Revit.UI;

namespace RevitMCP.Addin;

[AppLoader]
public class App : IExternalApplication
{
    private static McpWindowViewModel? _viewModel;
    public static McpWindowViewModel? GetViewModel() => _viewModel;
    private static ConnectorService? _connector;
    public static ConnectorService? GetConnector() => _connector;
    private static VillageService? _village;
    private static RevitMCP.Addin.ModelPages.Hosting.ModelPageService? _modelPages;
    private static RevitMCP.Addin.Memory.Hosting.MemoryService? _memory;
    public static VillageService? GetVillage() => _village;

    private static readonly string DiagLogPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RevitMCP_startup.log");

    private static void DiagLog(string msg)
    {
        try { System.IO.File.AppendAllText(DiagLogPath, $"[{DateTime.Now:HH:mm:ss.fff}] {msg}{Environment.NewLine}"); } catch (Exception swallowed) { Swallowed.Note(swallowed); }
    }

    public Result OnStartup(UIControlledApplication application)
    {
        try { System.IO.File.WriteAllText(DiagLogPath, $"=== RevitMCP OnStartup {DateTime.Now} ===\r\n"); } catch (Exception swallowed) { Swallowed.Note(swallowed); }
        DiagLog($"Assembly: {typeof(App).Assembly.Location}");
        try
        {
            application.ControlledApplication.DocumentChanged += OnDocumentChanged;
            DiagLog("Creating ActivityLogger");
            // Build services
            var logger = new ActivityLogger();
            Swallowed.LogDirectory = logger.LogDirectory;
            var handler = new ExternalEventHandler();
            handler.RegisterTool(new GetConnectionStatusTool());
            handler.RegisterTool(new GetSelectedElementsTool());
            handler.RegisterTool(new InspectSelectedElementsTool());
            handler.RegisterTool(new ListViewsTool());
            handler.RegisterTool(new ListCadImportsTool());
            handler.RegisterTool(new PreviewSetCadOverridesTool());
            handler.RegisterTool(new SetCadOverridesTool());
            handler.RegisterTool(new PreviewCopyCadOverridesTool());
            handler.RegisterTool(new CopyCadOverridesTool());
            // Multi-document and link management (#90)
            handler.RegisterTool(new ListOpenDocumentsTool());
            handler.RegisterTool(new ActivateDocumentTool());
            handler.RegisterTool(new PreviewReloadLinksTool());
            handler.RegisterTool(new ReloadLinksTool());
            handler.RegisterTool(new PreviewRemoveLinksTool());
            handler.RegisterTool(new RemoveLinksTool());
            handler.RegisterTool(new PreviewSetLinkVisibilityTool());
            handler.RegisterTool(new SetLinkVisibilityTool());
            handler.RegisterTool(new PreviewLinkDwgTool()); // link DWG files into views
            handler.RegisterTool(new LinkDwgTool());
            handler.RegisterTool(new PreviewLinkModelsTool()); // #163 IFC-first model linking
            handler.RegisterTool(new LinkModelsTool());
            handler.RegisterTool(new LinkOperationRunTool()); // internal: not advertised by the bridge
            handler.RegisterTool(new ReconcileLinkOperationTool());
            handler.RegisterTool(new SaveDocumentTool());
            handler.RegisterTool(new SyncWithCentralTool());
            // Worker document (#101): the agent's own local, worksets, ownership
            handler.RegisterTool(new OpenDocumentTool());
            handler.RegisterTool(new CloseDocumentTool());
            handler.RegisterTool(new ListWorksetsTool());
            handler.RegisterTool(new PreviewSetWorksetTool());
            handler.RegisterTool(new SetWorksetTool());
            handler.RegisterTool(new PreviewCreateWorksetsTool());
            handler.RegisterTool(new CreateWorksetsTool());
            handler.RegisterTool(new PreviewRenameWorksetsTool());
            handler.RegisterTool(new RenameWorksetsTool());
            handler.RegisterTool(new PreviewSetWorksetVisibilityTool());
            handler.RegisterTool(new SetWorksetVisibilityTool());
            handler.RegisterTool(new GetOwnershipTool());
            handler.RegisterTool(new CheckoutElementsTool());
            handler.RegisterTool(new RelinquishTool());
            handler.RegisterTool(new ReloadLatestTool());
            // PanelSchematics plugin data: rows, empty rows and its Extensible Storage stores
            handler.RegisterTool(new PanelSchematicsGuideTool());
            handler.RegisterTool(new PanelSchematicsGetPanelTableTool());
            handler.RegisterTool(new PanelSchematicsGetDataTool());
            handler.RegisterTool(new PanelSchematicsReadDrawingTool());
            handler.RegisterTool(new PanelSchematicsPreviewEditEmptyRowsTool());
            handler.RegisterTool(new PanelSchematicsEditEmptyRowsTool());
            handler.RegisterTool(new PanelSchematicsPreviewSetCircuitRowsTool());
            handler.RegisterTool(new PanelSchematicsSetCircuitRowsTool());
            handler.RegisterTool(new PanelSchematicsPreviewSetPanelDataTool());
            handler.RegisterTool(new PanelSchematicsSetPanelDataTool());
            handler.RegisterTool(new PanelSchematicsPreviewSetRowGroupsTool());
            handler.RegisterTool(new PanelSchematicsSetRowGroupsTool());
            handler.RegisterTool(new PanelSchematicsPreviewMoveRowsTool());
            handler.RegisterTool(new PanelSchematicsMoveRowsTool());
            handler.RegisterTool(new PanelSchematicsPreviewDrawTool());
            handler.RegisterTool(new PanelSchematicsDrawTool());
            handler.RegisterTool(new PanelSchematicsPreviewCreatePagesTool());
            handler.RegisterTool(new PanelSchematicsCreatePagesTool());
            handler.RegisterTool(new PanelSchematicsSnapshotTool());
            handler.RegisterTool(new PanelSchematicsSelfTestTool());
            // LightCalcs plugin: rooms, luminaires and light files, lighting calculations and their results
            handler.RegisterTool(new LightCalcsStatusTool());
            handler.RegisterTool(new LightCalcsListRoomsTool());
            handler.RegisterTool(new LightCalcsListLuminairesTool());
            handler.RegisterTool(new LightCalcsRunTool());
            handler.RegisterTool(new LightCalcsSetZonesTool());
            handler.RegisterTool(new LightCalcsTryLayoutTool());
            handler.RegisterTool(new LightCalcsJobTool());
            handler.RegisterTool(new LightCalcsGetResultsTool());
            handler.RegisterTool(new LightCalcsSetLightFileTool());
            handler.RegisterTool(new LightCalcsReportTool());
            handler.RegisterTool(new LightCalcsPreviewDrawTool());
            handler.RegisterTool(new LightCalcsDrawTool());
            handler.RegisterTool(new GetElementRoomsTool());
            handler.RegisterTool(new GetRoomBoundariesTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.ModelPages.PublishPageTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.ModelPages.ListPagesTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.ModelPages.RemovePageTool());
            // Not advertised by the bridge: sent by the model page listener when a user edits a value on a page.
            handler.RegisterTool(new RevitMCP.Addin.Tools.ModelPages.PageSetValuesTool());
            // Shared memory (Memory\, docs/shared-memory.md): durable notes every colleague's agent can recall.
            handler.RegisterTool(new RevitMCP.Addin.Tools.Memory.MemoryRememberTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Memory.MemoryRecallTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Memory.MemoryListTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Memory.MemoryForgetTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Memory.MemoryPageTool());
            // Not advertised by the bridge: sent by the model page listener from the memory review page.
            handler.RegisterTool(new RevitMCP.Addin.Tools.Memory.MemoryReviewTool());
            // Usage reporting (Usage\, docs/usage-reporting.md): the monthly report over the shared usage files.
            handler.RegisterTool(new RevitMCP.Addin.Tools.Usage.UsageReportTool());
            handler.RegisterTool(new PreviewDrawCircuitArcsTool());
            handler.RegisterTool(new DrawCircuitArcsTool());
            handler.RegisterTool(new ListSheetsTool());
            handler.RegisterTool(new ListSchedulesTool());
            handler.RegisterTool(new GetElementParametersTool());
            handler.RegisterTool(new ListExtensibleStorageSchemasTool());
            handler.RegisterTool(new ReadExtensibleStorageTool());
            handler.RegisterTool(new CountElementsTool());
            handler.RegisterTool(new GroupByParameterTool());
            handler.RegisterTool(new FindElementsByParameterTool());
            handler.RegisterTool(new GetElementsInfoTool());
            handler.RegisterTool(new GetTextNotesTool());
            handler.RegisterTool(new GroupElementsTool());
            handler.RegisterTool(new ExportQueryToExcelTool());
            handler.RegisterTool(new GetAvailableParametersTool());
            handler.RegisterTool(new ListQueryPresetsTool());
            handler.RegisterTool(new RunQueryPresetTool());
            handler.RegisterTool(new CheckParameterCompletenessTool());
            handler.RegisterTool(new ExportViewListToExcelTool());
            handler.RegisterTool(new ExportSheetListToExcelTool());
            handler.RegisterTool(new ExportScheduleListToExcelTool());
            handler.RegisterTool(new SelectElementsTool());
            handler.RegisterTool(new SelectElementsByQueryTool());
            handler.RegisterTool(new SetParameterTool());
            handler.RegisterTool(new GetElectricalCircuitsTool());
            handler.RegisterTool(new GetCircuitInfoTool());
            handler.RegisterTool(new GetAvailablePanelsTool());
            handler.RegisterTool(new GetAvailableCableTypesTool());
            handler.RegisterTool(new GetAvailableWireTypesTool());
            handler.RegisterTool(new PreviewCreateCableTypeTool());
            handler.RegisterTool(new CreateCableTypeTool());
            handler.RegisterTool(new GetCircuitCompatibleElementsTool());
            handler.RegisterTool(new CreateElectricalCircuitTool());
            handler.RegisterTool(new AddElementsToCircuitTool());
            handler.RegisterTool(new MoveElementsBetweenCircuitsTool());
            handler.RegisterTool(new ReassignCircuitPanelTool());
            handler.RegisterTool(new RemoveElementsFromCircuitTool());
            handler.RegisterTool(new DisconnectCircuitPanelTool());
            handler.RegisterTool(new ChangeCircuitCableOrWireTypeTool());
            handler.RegisterTool(new SetCircuitPathModeTool());
            handler.RegisterTool(new SetCircuitParameterTool());
            handler.RegisterTool(new FindUncircuitedElementsTool());
            handler.RegisterTool(new CheckCircuitHealthTool());
            handler.RegisterTool(new ExportPanelCircuitListToExcelTool());
            handler.RegisterTool(new FindCircuitsByElementParameterTool());
            handler.RegisterTool(new TraceCircuitTool());
            handler.RegisterTool(new CheckCircuitParameterCompletenessTool());
            handler.RegisterTool(new SelectCircuitElementsTool());
            handler.RegisterTool(new SelectElementsByPanelTool());
            handler.RegisterTool(new SelectUncircuitedElementsTool());
            handler.RegisterTool(new ExportCircuitHealthToExcelTool());
            handler.RegisterTool(new ExportUncircuitedElementsToExcelTool());
            handler.RegisterTool(new GetCircuitsForSelectedElementsTool());
            handler.RegisterTool(new FindElementsOnCircuitTool());
            handler.RegisterTool(new GetCircuitLoadSummaryTool());
            handler.RegisterTool(new CheckPanelUtilizationTool());
            handler.RegisterTool(new PreviewCircuitNumberingTool());
            handler.RegisterTool(new ApplyCircuitNumberingTool());
            handler.RegisterTool(new PreviewCircuitLoadNamesTool());
            handler.RegisterTool(new ApplyCircuitLoadNamesTool());
            handler.RegisterTool(new SetCircuitParametersBulkTool());
            handler.RegisterTool(new PreviewAssignDataDevicesToPatchPanelsTool());
            handler.RegisterTool(new AssignDataDevicesToPatchPanelsTool());

            // Electrical Dashboard (Group A)
            handler.RegisterTool(new GetElectricalDashboardSummaryTool());
            handler.RegisterTool(new GetPanelIssueSummaryTool());
            handler.RegisterTool(new ExportElectricalDashboardToExcelTool());

            // Voltage-Drop Preparation (Group B)
            handler.RegisterTool(new GetCircuitRouteAssumptionsTool());
            handler.RegisterTool(new EstimateCircuitLengthTool());
            handler.RegisterTool(new EstimateCircuitLengthsTool());
            handler.RegisterTool(new ExportVoltageDropInputToExcelTool());
            handler.RegisterTool(new GetVoltageDropPrecheckTool());

            // Fire Alarm / ATS Preset (Group C)
            handler.RegisterTool(new RunFireAlarmCircuitPresetTool());
            handler.RegisterTool(new ExportFireAlarmCircuitPresetToExcelTool());
            handler.RegisterTool(new GetFireAlarmVisualizationDataTool());
            handler.RegisterTool(new GetFireAlarmVoltageDropSummaryTool());
            handler.RegisterTool(new ListCableResistanceProfilesTool());
            handler.RegisterTool(new GetMatchingCableResistanceProfileTool());

            // View / Sheet / Documentation (Phase 1 — Discovery)
            handler.RegisterTool(new ListTitleBlocksTool());
            handler.RegisterTool(new ListViewTemplatesTool());
            handler.RegisterTool(new ListRevisionsTool());
            handler.RegisterTool(new ListRevisionNumberingSequencesTool());
            handler.RegisterTool(new GetSheetRevisionsTool());
            handler.RegisterTool(new GetSheetViewportsTool());
            handler.RegisterTool(new FindUnplacedViewsTool());
            handler.RegisterTool(new GetViewSheetSummaryTool());
            handler.RegisterTool(new ListViewSheetPresetsTool());
            handler.RegisterTool(new GetViewSheetPresetTool());
            handler.RegisterTool(new ValidateViewSheetPresetTool());
            handler.RegisterTool(new RunViewSheetWorkflowPresetTool());

            // View / Sheet / Documentation (Phase 2 — Preview)
            handler.RegisterTool(new PreviewPlaceViewsOnSheetsTool());
            handler.RegisterTool(new PreviewDuplicateSheetsTool());
            handler.RegisterTool(new PreviewCreateSheetsFromTableTool());
            handler.RegisterTool(new PreviewDuplicateViewsTool());
            handler.RegisterTool(new PreviewSetViewCropRegionsTool());
            handler.RegisterTool(new PreviewRenameViewsTool());
            handler.RegisterTool(new PreviewRenameSheetsTool());
            handler.RegisterTool(new PreviewApplySheetNamingTool());

            // View / Sheet / Documentation (Phase 3 — Write)
            handler.RegisterTool(new PlaceViewsOnSheetsTool());
            handler.RegisterTool(new DuplicateSheetsTool());
            handler.RegisterTool(new CreateSheetsFromTableTool());
            handler.RegisterTool(new DuplicateViewsTool());
            handler.RegisterTool(new SetViewCropRegionsTool());
            handler.RegisterTool(new ApplyViewTemplateTool());
            handler.RegisterTool(new SetSheetParametersBulkTool());
            handler.RegisterTool(new SetViewParametersBulkTool());
            handler.RegisterTool(new RenameViewsTool());
            handler.RegisterTool(new RenameSheetsTool());
            handler.RegisterTool(new ApplySheetNamingTool());
            handler.RegisterTool(new CreateRevisionTool());
            // Revisions: clouds, revisions on sheets, edit and issue (docs/revisions.md)
            handler.RegisterTool(new ListRevisionCloudsTool());
            handler.RegisterTool(new PreviewCreateRevisionCloudsTool());
            handler.RegisterTool(new CreateRevisionCloudsTool());
            handler.RegisterTool(new PreviewSetSheetRevisionsTool());
            handler.RegisterTool(new SetSheetRevisionsTool());
            handler.RegisterTool(new PreviewEditRevisionsTool());
            handler.RegisterTool(new EditRevisionsTool());

            // View / Sheet / Documentation (Phase 4 — Destructive)
            handler.RegisterTool(new PreviewDeleteViewsTool());
            handler.RegisterTool(new DeleteViewsTool());
            handler.RegisterTool(new PreviewDeleteSheetsTool());
            handler.RegisterTool(new DeleteSheetsTool());
            handler.RegisterTool(new PreviewDeleteElementsTool());
            handler.RegisterTool(new DeleteElementsTool());

#if !REVIT2024
            // IFC Space to Room — held back for Revit 2024 for now (writes Rooms from linked IFC data)
            handler.RegisterTool(new ListIfcLinksTool());
            handler.RegisterTool(new PreviewIfcSpacesTool());
            handler.RegisterTool(new PreviewIfcSpaceGeometryTool());
            handler.RegisterTool(new ConvertIfcSpacesToRoomsTool());
            handler.RegisterTool(new ValidateIfcSpaceRoomConversionTool());
            handler.RegisterTool(new SyncIfcSpaceRoomDataTool());
#endif

            // Coordination — Phase 1 — Discovery
            handler.RegisterTool(new ListClashableCategoriesTool());
            handler.RegisterTool(new ListClashableLinksTool());
            handler.RegisterTool(new GetClashCandidatesTool());
            // Coordination — Phase 2 — Detection
            handler.RegisterTool(new DetectHardClashesTool());
            handler.RegisterTool(new DetectClearanceClashesTool());
            handler.RegisterTool(new GetClashSummaryTool());
            // Coordination — Phase 3 — Presets
            handler.RegisterTool(new ListClashPresetsTool());
            handler.RegisterTool(new GetClashPresetTool());
            handler.RegisterTool(new ValidateClashPresetTool());
            handler.RegisterTool(new RunClashPresetTool());
            // Coordination — Phase 4 — Reporting
            handler.RegisterTool(new ExportClashReportToExcelTool());
            handler.RegisterTool(new GetClashDashboardSummaryTool());
            // Coordination — Phase 5 — Navigation & Review View
            handler.RegisterTool(new GetNextClashTool());
            handler.RegisterTool(new GetPreviousClashTool());
            handler.RegisterTool(new CreateClashReviewViewTool());
            handler.RegisterTool(new FocusClashTool());
            handler.RegisterTool(new SelectClashElementsTool());

            // Issue Reports
            handler.RegisterTool(new ExportIssueReportJsonTool());
            handler.RegisterTool(new ExportIssueReportExcelTool());
            handler.RegisterTool(new ExportIssueReportMarkdownTool());
            handler.RegisterTool(new ExportIssueReportHtmlDashboardTool());
            handler.RegisterTool(new MergeIssueReportsTool());

            // Family Creation
            handler.RegisterTool(new CreatePanelSchematicSymbolFromDwgTool());

            // Family Types (issue #31) — discovery, duplication, rename and parameter edits
            handler.RegisterTool(new ListFamilyTypesTool());
            handler.RegisterTool(new PreviewDuplicateFamilyTypesTool());
            handler.RegisterTool(new DuplicateFamilyTypesTool());
            handler.RegisterTool(new PreviewEditFamilyTypesTool());
            handler.RegisterTool(new EditFamilyTypesTool());

            // Room geometry, device codes and room-based device placement (issue #52)
            handler.RegisterTool(new ListLevelsTool());
            handler.RegisterTool(new GetRoomGeometryTool());
            handler.RegisterTool(new GetRoomWallsTool());
            handler.RegisterTool(new GetDeviceCodesTool());
            handler.RegisterTool(new SetDeviceCodesTool());
            handler.RegisterTool(new PreviewEnsureDeviceTypesTool());
            handler.RegisterTool(new EnsureDeviceTypesTool());
            handler.RegisterTool(new PreviewPlaceAtWallTool());
            handler.RegisterTool(new PlaceAtWallTool());
            handler.RegisterTool(new PreviewPlaceInRoomTool());
            handler.RegisterTool(new PlaceInRoomTool());
            handler.RegisterTool(new ExportViewImageTool());
            handler.RegisterTool(new GetLinkedElementsInRoomTool());
            handler.RegisterTool(new PreviewRotateElementsTool());
            handler.RegisterTool(new RotateElementsTool());
            handler.RegisterTool(new PreviewSetElevationTool());
            handler.RegisterTool(new SetElevationTool());
            handler.RegisterTool(new PreviewAssignRoomToElementsTool());
            handler.RegisterTool(new AssignRoomToElementsTool());
            handler.RegisterTool(new CheckDevicesPerRoomTool());
            handler.RegisterTool(new CheckDeviceAlignmentTool());
            handler.RegisterTool(new CheckCoverageTool());
            handler.RegisterTool(new CheckFireAlarmTool());

            // Element Placement (issue #17)
            handler.RegisterTool(new PlaceFamilyInstancesTool());

            // Element alignment against walls/ceilings/floors, host or linked (issue #33)
            handler.RegisterTool(new PreviewAlignElementsTool());
            handler.RegisterTool(new AlignElementsTool());

            // Lining elements up within a view — tags, text, detail lines, viewports (issue #38)
            handler.RegisterTool(new PreviewAlignInViewTool());
            handler.RegisterTool(new AlignInViewTool());

            // Bulk moves onto exact model coordinates, without recreating anything
            handler.RegisterTool(new PreviewMoveElementsTool());
            handler.RegisterTool(new MoveElementsTool());
            handler.RegisterTool(new PreviewPlaceOnFaceTool());
            handler.RegisterTool(new PlaceOnFaceTool());
            handler.RegisterTool(new PreviewCopyElementsTool());
            handler.RegisterTool(new CopyElementsTool());

            // Placing items at locations marked in an imported DWG (issue #32)
            handler.RegisterTool(new GetCadPlacementPointsTool());
            handler.RegisterTool(new PreviewPlaceFromCadTool());
            handler.RegisterTool(new PlaceFromCadTool());

            // Same, for drawings that never blocked their symbols: fixtures are reconstructed from
            // the loose line work instead of read off block inserts.
            handler.RegisterTool(new GetCadShapesTool());
            handler.RegisterTool(new PreviewPlaceFromCadShapesTool());
            handler.RegisterTool(new PlaceFromCadShapesTool());

            handler.RegisterTool(new ListTagTypesTool());
            handler.RegisterTool(new FindManagedTagsTool());
            handler.RegisterTool(new PreviewPlaceTagsTool());
            handler.RegisterTool(new PlaceTagsTool());
            handler.RegisterTool(new AnalyzeSelectedTagTemplateTool());
            handler.RegisterTool(new ApplySelectedTagTemplateTool());
            handler.RegisterTool(new PreviewRetagTool());
            handler.RegisterTool(new RetagTool());
            handler.RegisterTool(new AnnotateDetailLinesTool());
            handler.RegisterTool(new CreateTextNotesTool());
            handler.RegisterTool(new PreviewSetTextNotesTool());
            handler.RegisterTool(new SetTextNotesTool());
            handler.RegisterTool(new CreateLinesTool());
            handler.RegisterTool(new PreviewCreateCurvesTool()); // #161
            handler.RegisterTool(new CreateCurvesTool());
            handler.RegisterTool(new PlaceDimensionsTool());
            handler.RegisterTool(new ListDimensionTypesTool());

            // Linked model query + selection
            handler.RegisterTool(new QueryLinkedElementsTool());
            handler.RegisterTool(new SelectLinkedElementsTool());

            // Skills
            handler.RegisterTool(new ListSkillsTool());
            handler.RegisterTool(new GetSkillDetailsTool());
            handler.RegisterTool(new ListSkillTasksTool());
            handler.RegisterTool(new CreateSkillTool());
            handler.RegisterTool(new UpdateSkillTool());
            handler.RegisterTool(new PreviewSkillRunTool());
            handler.RegisterTool(new RunSkillTool());
            handler.RegisterTool(new RunSkillTaskTool());
            handler.RegisterTool(new CreateProjectSkillOverrideTool());
            handler.RegisterTool(new UpdateProjectSkillOverrideTool());
            handler.RegisterTool(new ResetProjectSkillOverrideTool());
            handler.RegisterTool(new ConfigureSheetNamingSkillTool());
            handler.RegisterTool(new CompareSkillOverrideToMasterTool());
            handler.RegisterTool(new ProposeSkillMasterUpdateTool());
            handler.RegisterTool(new ExportSkillOverrideDiffMarkdownTool());

            // Standards
            handler.RegisterTool(new StandardsListSourcesTool());
            handler.RegisterTool(new StandardsIndexSourcesTool());
            handler.RegisterTool(new StandardsSearchTool());
            handler.RegisterTool(new StandardsGetDocumentChunkTool());
            handler.RegisterTool(new StandardsValidateSourceConfigTool());

            // Delivery Tools
            handler.RegisterTool(new DeliveryScanFolderTool());
            handler.RegisterTool(new DeliveryCheckAgainstRevitSheetsTool());
            handler.RegisterTool(new DeliveryCheckAgainstExcelRegisterTool());
            handler.RegisterTool(new DeliveryRunFullCheckTool());

            // File System Tools
            handler.RegisterTool(new FileReadTextTool());
            handler.RegisterTool(new FileWriteTextTool());
            handler.RegisterTool(new FileListDirectoryTool());
            handler.RegisterTool(new FileInspectTool());
            handler.RegisterTool(new FileCopyTool());
            handler.RegisterTool(new FileBackupTool());

            // Excel Modifier Tools
            handler.RegisterTool(new ExcelInspectWorkbookTool());
            handler.RegisterTool(new ExcelReadRangeTool());
            handler.RegisterTool(new ExcelUpdateCellsTool());
            handler.RegisterTool(new ExcelInsertRowsTool());
            handler.RegisterTool(new ExcelAppendTableRowsTool());

            // Parameter QA Rule Set Tools
            handler.RegisterTool(new ListParameterQaRuleSetsTool());
            handler.RegisterTool(new RunParameterQaRuleSetTool());

            // Configuration / State Tools
            handler.RegisterTool(new ConfigReadTool());
            handler.RegisterTool(new ConfigWriteTool());
            handler.RegisterTool(new ConfigUpdateTool());
            handler.RegisterTool(new ConfigGetProjectConfigTool());
            handler.RegisterTool(new ConfigSetProjectConfigTool());

            // Model graph routing layer (Graph\) — per-model SQLite index of ids and relationships.
            // Roll back by deleting the Graph and Tools\Graph folders and these four lines.
            handler.RegisterTool(new GraphBuildTool());
            handler.RegisterTool(new GraphStatusTool());
            handler.RegisterTool(new GraphQueryTool());
            handler.RegisterTool(new GraphSummaryTool());
            handler.RegisterTool(new GraphRouteTool());

            // Checkpoints (Checkpoints\, docs/checkpoints.md, #98): Revit warnings, change diff and rollback.
            try
            {
                RevitMCP.Addin.Checkpoints.CheckpointChangeTracker.Store = new RevitMCP.Addin.Checkpoints.CheckpointStore(
                    System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevitMCP", "Checkpoints"));
            }
            catch (Exception ex)
            {
                DiagLog($"Checkpoint store unavailable: {ex.Message}");
            }
            handler.RegisterTool(new RevitMCP.Addin.Tools.Checkpoints.GetWarningsTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Checkpoints.CheckpointCreateTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Checkpoints.CheckpointListTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Checkpoints.CheckpointRemoveTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Checkpoints.CheckpointDiffTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Checkpoints.PreviewCheckpointRollbackTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Checkpoints.CheckpointRollbackTool());
            // Plan-level approval (Plans\, docs/plans.md, #99): one approval per plan of write calls.
            RevitMCP.Addin.Plans.PlanService.Current = new RevitMCP.Addin.Plans.PlanService(
                handler.GetToolPermission, handler.IsBackgroundTool, logger, handler.GetLastContext);
            handler.RegisterTool(new RevitMCP.Addin.Tools.Plans.PlanSubmitTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Plans.PlanStatusTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Plans.PlanCloseTool());
            // Not advertised by the bridge: the Pending tab's "Show changes" button.
            handler.RegisterTool(new RevitMCP.Addin.Tools.Plans.PlanShowChangesTool());
            // Jobs (Jobs\, docs/jobs.md, #100): whole jobs run by the connector under one plan. Service wired below.
            handler.RegisterTool(new RevitMCP.Addin.Tools.Jobs.JobSubmitTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Jobs.JobStatusTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Jobs.JobListTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Jobs.JobRemoveTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Jobs.JobCancelTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Jobs.JobResumeTool());
            handler.RegisterTool(new RevitMCP.Addin.Tools.Jobs.JobReportTool());
            // Domain gaps #102-#109: each area registers its own tools.
            RevitMCP.Addin.Tools.Families.FamiliesAndParametersToolRegistration.Register(handler); // #102 families and parameters
            RevitMCP.Addin.Tools.Editing.ChangeElementTypeToolRegistration.Register(handler); // #159 change element type
            RevitMCP.Addin.Tools.Schedules.SchedulesToolRegistration.Register(handler); // #103 schedules
            RevitMCP.Addin.Tools.Views.ViewCreationToolRegistration.Register(handler); // #104 view creation
            RevitMCP.Addin.Tools.ElementGraphics.ElementGraphicsToolRegistration.Register(handler); // #160 per-element view graphics
            RevitMCP.Addin.Tools.Datums.DatumToolRegistration.Register(handler); // #164 model datums
            handler.RegisterTool(new RevitMCP.Addin.Tools.SetLineGeometryTool()); // #140
            handler.RegisterTool(new RevitMCP.Addin.Tools.CreateRectangleTool()); // #140
            handler.RegisterTool(new RevitMCP.Addin.Tools.CheckAnnotationOverlapsTool()); // #141
            handler.RegisterTool(new RevitMCP.Addin.Tools.GetTitleBlockValuesTool()); // #142
            RevitMCP.Addin.Tools.ViewFilters.ViewFilterToolRegistration.Register(handler); // #134 view filters
            RevitMCP.Addin.Tools.CrossDocument.CrossDocumentToolRegistration.Register(handler); // copy views, types and elements between open documents
            RevitMCP.Addin.Tools.FilledRegions.FilledRegionToolRegistration.Register(handler); // #135 filled regions
            RevitMCP.Addin.Tools.LineStyles.LineStyleToolRegistration.Register(handler); // line styles (project and family documents)
            RevitMCP.Addin.Tools.Patterns.PatternToolRegistration.Register(handler); // line and fill patterns (project and family documents)
            RevitMCP.Addin.Tools.AnnotationTypes.AnnotationTypeToolRegistration.Register(handler); // text types and dimension types
            RevitMCP.Addin.Tools.RoomTags.RoomTagToolRegistration.Register(handler); // room, space and area tags
            RevitMCP.Addin.Tools.TagHosts.TagHostToolRegistration.Register(handler); // Add/Remove Host: one tag on several elements
            RevitMCP.Addin.Tools.DimensionText.DimensionTextToolRegistration.Register(handler); // dimension text overrides
            RevitMCP.Addin.Tools.Families.RenameFamiliesToolRegistration.Register(handler); // family rename (revit_rename entity=families)
            RevitMCP.Addin.Tools.Families.LabelFamilyToolRegistration.Register(handler); // label families (variants of a seed)
            RevitMCP.Addin.Tools.ViewTemplates.ViewTemplateToolRegistration.Register(handler); // view templates: inspect, create, edit
            RevitMCP.Addin.Tools.Viewports.ViewportToolRegistration.Register(handler); // viewports: move, type, line up across sheets; per-view category visibility
            RevitMCP.Addin.Tools.Legends.LegendKeynoteToolRegistration.Register(handler); // legends and keynotes
            RevitMCP.Addin.Tools.Families.FamilyContentsToolRegistration.Register(handler); // read what is inside a family
            RevitMCP.Addin.Tools.ModelFamilies.ModelFamilyToolRegistration.Register(handler); // #168 model-family authoring
            RevitMCP.Addin.Tools.Mep.MepToolRegistration.Register(handler); // #106 cable tray and conduit runs
            RevitMCP.Addin.Tools.Geometry.GeometryToolRegistration.Register(handler); // #107 geometry queries
            RevitMCP.Addin.Tools.TransformsAndGroupsToolRegistration.Register(handler); // #108 mirror, array, groups
            RevitMCP.Addin.Tools.ModelState.ModelStateToolRegistration.Register(handler); // #109 phases, options, audit
            RevitMCP.Addin.Tools.Bcf.BcfToolRegistration.Register(handler); // BCF clash review and clash fixes
            RevitMCP.Addin.Tools.Export.SheetExportToolRegistration.Register(handler); // #105 PDF/DWG/DXF/IFC export

            var eventService = new ExternalEventService(handler);

            var approvalService = new ApprovalService();
            approvalService.SetRedispatch(eventService.Redispatch);
            handler.SetApprovalService(approvalService);
            handler.SetActivityLogger(logger);
            logger.PermissionOf = handler.GetToolPermission;
            // Usage reporting: a rejected or expired approval is a decision the log should hold too (it ran no tool).
            approvalService.OutcomeRecorded += outcome =>
            {
                var status = outcome.Result?.Status;
                if (status is not ("approval_rejected" or "approval_expired")) return;
                var decided = new RevitMCP.Core.Models.McpToolRequest { RequestId = outcome.RequestId, ToolName = outcome.ToolName, ClientName = outcome.ClientName };
                _ = logger.WriteAsync(decided, outcome.Result!, handler.GetLastContext());
            };
            handler.RegisterTool(new GetApprovalStatusTool(approvalService));

            try
            {
                RevitMCP.Addin.Jobs.JobService.Current = new RevitMCP.Addin.Jobs.JobService(
                    (request, timeoutMs) => eventService.DispatchAsync(request, timeoutMs),
                    approvalService,
                    new RevitMCP.Addin.Jobs.JobJournalStore(System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevitMCP", "Jobs")),
                    handler.GetToolPermission, handler.IsBackgroundTool,
                    planId => RevitMCP.Addin.Plans.PlanService.Current?.Registry.Get(planId),
                    (plan, state, reason) => RevitMCP.Addin.Plans.PlanService.Current?.Finish(plan, state, reason),
                    (request, result) => _ = logger.WriteAsync(request, result, handler.GetLastContext()));
                RevitMCP.Addin.Jobs.JobService.Current.LoadSuspended();
            }
            catch (Exception ex)
            {
                DiagLog($"Job service unavailable: {ex.Message}");
            }

            // Durable IFC / RVT link operations (LinkOperations\, docs/link-operations.md, #163). The record is written before Revit
            // converts anything, so the bridge answers status from the files and a restart leaves something to reconcile.
            try
            {
                var linkOperations = new RevitMCP.Addin.LinkOperations.LinkOperationService(
                    new RevitMCP.Addin.LinkOperations.LinkOperationStore(RevitMCP.Addin.LinkOperations.LinkOperationStore.DefaultFolder()),
                    (request, timeoutMs) => eventService.DispatchAsync(request, timeoutMs));
                linkOperations.RecoverOrphans();
                linkOperations.Start();
                RevitMCP.Addin.LinkOperations.LinkOperationService.Current = linkOperations;
            }
            catch (Exception ex)
            {
                DiagLog($"Link operation service unavailable: {ex.Message}");
            }

            // Each add-in load hosts its own unique pipe. The load id is essential for
            // AppLoader hot reloads: an orphan listener from the previous assembly can
            // otherwise retain the per-process pipe name and accept clients without
            // servicing them. The bridge discovers the current pipe via the registry.
            var revitVersion = application.ControlledApplication.VersionNumber;
            var processId = System.Diagnostics.Process.GetCurrentProcess().Id;
            var loadId = Guid.NewGuid().ToString("N");
            // Keep the generation suffix in the reloadable add-in assembly. AppLoader can
            // retain the prior embedded RevitMCP.Core assembly during a hot reload, so the
            // add-in must not require a newly-added Core API merely to start the new load.
            var pipeName = $"{RevitMcpDefaults.BuildPipeName(revitVersion, processId)}.{loadId}";
            DiagLog($"Pipe name: {pipeName}");

            var pipeServer = new PipeServer(pipeName, eventService, logger);
            var registration = new InstanceRegistrationService(revitVersion, processId, pipeName);
            var connector = new ConnectorService(pipeServer, eventService, approvalService, registration);
            _connector = connector;
            _viewModel = new McpWindowViewModel(connector, logger, approvalService);
            _viewModel.DispatchInternal = request => eventService.DispatchAsync(request);
            if (DirectEditDefault.Read())
            {
                // Opt-in per user so unattended batches survive add-in reloads and Revit restarts (#90).
                _viewModel.EnableDirectEditByDefault();
                DiagLog("Direct Edit enabled at startup (approval.directEditByDefault in user config).");
            }

            // Auto-start the pipe server so [AppLoader] hot-reloads are transparent to agents.
            // OnShutdown calls PanicStop (stops old pipe), then OnStartup creates + starts a fresh one —
            // no manual "Start" button click required after a rebuild.
            connector.Start();
            DiagLog("ConnectorService auto-started.");

            // Project Village (Village\) — activity visualizer with a flyer board; it never changes the model. The loopback
            // listener is opt-in (village.enabled in the user/company config). Roll back by deleting
            // the Village folder, this block, the OnShutdown line and the two one-line hooks in
            // PipeServer and ActivityLogger. A failure here is logged and never fails startup.
            try
            {
                _village = VillageService.Create(revitVersion, processId);
                // "Show in Revit" from a flyer: its own ExternalEvent, created here in API context.
                // It selects and zooms only; without it the page can still browse flyers.
                try { _village.SetShowHandler(VillageShowHandler.Create().ShowAsync); }
                catch (Exception ex) { DiagLog($"Project Village show handler unavailable: {ex.GetType().Name}: {ex.Message}"); }
                _village.StartIfEnabled();
                _viewModel.Village = new VillageStatusViewModel(_village);
                DiagLog($"Project Village: {(_village.IsRunning ? "listening at " + _village.Url : "disabled")}");
            }
            catch (Exception ex)
            {
                DiagLog($"Project Village unavailable: {ex.GetType().Name}: {ex.Message}");
            }

            // Model pages (ModelPages\) — HTML an agent generated from the model, served on a loopback listener so
            // the user can select elements and see live values from it without the agent. Its ExternalEvent is
            // created here, in API context. A failure is logged and never fails startup.
            try
            {
                _modelPages = RevitMCP.Addin.ModelPages.Hosting.ModelPageService.Create(DiagLog, eventService, approvalService, logger);
                _modelPages.StartIfPagesExist();
                DiagLog($"Model pages: {(_modelPages.Url != null ? "listening at " + _modelPages.Url : "idle until a page is published")}");
            }
            catch (Exception ex)
            {
                DiagLog($"Model pages unavailable: {ex.GetType().Name}: {ex.Message}");
            }

            // Shared memory: plain files, no Revit API. Folder watchers start on first use; the observer runs on a
            // background task fed by the activity log.
            try
            {
                var knownTools = new HashSet<string>(handler.GetRegisteredToolNames(), StringComparer.OrdinalIgnoreCase);
                _memory = RevitMCP.Addin.Memory.Hosting.MemoryService.CreateDefault(knownTools.Contains);
                RevitMCP.Addin.Memory.Hosting.MemoryHooks.PermissionOf = handler.GetToolPermission;
                RevitMCP.Addin.Memory.Hosting.MemoryHooks.LastContext = handler.GetLastContext;
            }
            catch (Exception ex)
            {
                DiagLog($"Shared memory unavailable: {ex.GetType().Name}: {ex.Message}");
            }

            // Startup validation: log all registered tool names so mismatches (e.g. after a
            // partial rebuild before Revit restart) are visible in the diagnostic log.
            var registeredTools = handler.GetRegisteredToolNames();
            DiagLog($"Registered tools ({registeredTools.Count}): {string.Join(", ", registeredTools)}");

            DiagLog("Calling AddRibbonButton");
            AddRibbonButton(application);
            DiagLog("AddRibbonButton OK");

            DiagLog("OnStartup SUCCEEDED");
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            application.ControlledApplication.DocumentChanged -= OnDocumentChanged;
            DiagLog($"EXCEPTION: {ex.GetType().FullName}: {ex.Message}");
            DiagLog($"StackTrace: {ex.StackTrace}");
            if (ex.InnerException != null)
                DiagLog($"InnerException: {ex.InnerException.GetType().FullName}: {ex.InnerException.Message}");
            TaskDialog.Show("RevitMCP Startup Error", ex.Message);
            return Result.Failed;
        }
    }

    public Result OnShutdown(UIControlledApplication application)
    {
        application.ControlledApplication.DocumentChanged -= OnDocumentChanged;
        try { _village?.Dispose(); } catch (Exception swallowed) { Swallowed.Note(swallowed); }
        try { _modelPages?.Dispose(); } catch (Exception swallowed) { Swallowed.Note(swallowed); }
        try { _memory?.Dispose(); } catch (Exception swallowed) { Swallowed.Note(swallowed); }
        try { RevitMCP.Addin.Checkpoints.CheckpointChangeTracker.Store?.Dispose(); } catch (Exception swallowed) { Swallowed.Note(swallowed); }
        RevitMCP.Addin.Checkpoints.CheckpointChangeTracker.Store = null;
        _connector?.PanicStop();
        return Result.Succeeded;
    }

    private static void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
    {
        // A read-only tool's temporary setup, always rolled back (H1): not a change to record, and no reason to
        // invalidate pending approvals (#138: one image export killed them).
        if (RevitMCP.Addin.Checkpoints.TemporaryModelChanges.Active) return;
        DocumentChangeTracker.MarkChanged(e.GetDocument());
        RevitMCP.Addin.Graph.GraphChangeTracker.Record(e);
        RevitMCP.Addin.Checkpoints.CheckpointChangeTracker.Record(e);
        RevitMCP.Addin.Plans.PlanChangeRecorder.Record(e);
    }

    private static void AddRibbonButton(UIControlledApplication application)
    {
        const string tabName = "RK Tools";

        try { application.CreateRibbonTab(tabName); } catch (Exception swallowed) { Swallowed.Note(swallowed); }

        var panel = application.GetRibbonPanels(tabName).FirstOrDefault(p => p.Name == "MCP")
                    ?? application.CreateRibbonPanel(tabName, "MCP");

        var isDark = Autodesk.Revit.UI.UIThemeManager.CurrentTheme == Autodesk.Revit.UI.UITheme.Dark;
        var iconName = isDark ? "Dark - AI1.tiff" : "Light - AI1.tiff";

        var buttonData = new PushButtonData(
            "RevitMCPConnector",
            "MCP\nConnector",
            typeof(App).Assembly.Location,
            typeof(Commands.OpenMcpWindowCommand).FullName!)
        {
            ToolTip = "Start or stop the Revit MCP Connector for AI agent access.",
            LongDescription = "Opens the Revit MCP Connector window. Start the connector to allow Claude Code or Codex to inspect the active model."
        };

        try
        {
            var packUri = $"pack://application:,,,/RevitMCP.Addin;component/Assets/{iconName}";
            buttonData.LargeImage = new System.Windows.Media.Imaging.BitmapImage(new Uri(packUri));
        }
        catch
        {
            // Icon loading failure is non-fatal
        }

        // Only add the button if it doesn't already exist (guard against reloads)
        if (!panel.GetItems().Any(i => i.Name == "RevitMCPConnector"))
            panel.AddItem(buttonData);
    }
}
