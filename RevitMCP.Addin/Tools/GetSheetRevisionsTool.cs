using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevitMCP.Addin.Documents;
using RevitMCP.Addin.Interfaces;
using RevitMCP.Core.Models;

namespace RevitMCP.Addin.Tools;

public class GetSheetRevisionsTool : IRevitMcpTool
{
    public string Name => "revit_get_sheet_revisions";
    public string Description =>
        "Returns revisions assigned/visible on one or more sheets. " +
        "Accepts: sheetIds (long array), sheetNumbers (string array), includeRevisionDetails (bool, default true). " +
        "Returns: sheetId, sheetNumber, sheetName, revisionCount, revisions (revisionId, sequenceNumber, revisionNumber, revisionDate, description, issuedBy, issuedTo, issued, onSheetBy: added (Revisions on Sheet) | cloud (a revision cloud on the sheet or its views) | both).";
    public ToolPermission Permission => ToolPermission.ReadOnly;
    public ToolCategory Category => ToolCategory.Documentation;

    public Task<McpToolResult> ExecuteAsync(UIApplication uiapp, McpToolRequest request, CancellationToken cancellationToken)
    {
        var sw  = Stopwatch.StartNew();
        var documentTarget = ToolDocument.Resolve(uiapp, request, out var documentFailure);
        if (documentTarget == null) return Task.FromResult(documentFailure!);
        var doc = documentTarget.Document;

        var sheetIds             = ToolArguments.GetLongArray(request.Arguments, "sheetIds");
        var sheetNumbers         = ToolArguments.GetStringArray(request.Arguments, "sheetNumbers");
        var includeRevisionDetails = ToolArguments.GetBool(request.Arguments, "includeRevisionDetails", true);

        if (sheetIds.Length == 0 && sheetNumbers.Length == 0)
            return Task.FromResult(new McpToolResult
            {
                RequestId = request.RequestId, Success = false,
                Message = "Provide at least one sheetId or sheetNumber."
            });

        // Resolve sheets
        var allSheets = new FilteredElementCollector(doc)
            .OfClass(typeof(ViewSheet))
            .Cast<ViewSheet>()
            .ToList();

        var targetSheets = new List<ViewSheet>();
        var warnings     = new List<string>();

        if (sheetIds.Length > 0)
        {
            foreach (var sid in sheetIds)
            {
                var sheet = allSheets.FirstOrDefault(s => s.Id.Value == sid);
                if (sheet == null) warnings.Add($"Sheet with ID {sid} not found.");
                else targetSheets.Add(sheet);
            }
        }

        if (sheetNumbers.Length > 0)
        {
            foreach (var num in sheetNumbers)
            {
                var sheet = allSheets.FirstOrDefault(s => s.SheetNumber.Equals(num, StringComparison.OrdinalIgnoreCase));
                if (sheet == null) warnings.Add($"Sheet with number '{num}' not found.");
                else if (!targetSheets.Any(s => s.Id == sheet.Id)) targetSheets.Add(sheet);
            }
        }

        // Build revision lookup
        var revisionMap = Revision.GetAllRevisionIds(doc)
            .Select(rid => doc.GetElement(rid))
            .OfType<Revision>()
            .ToDictionary(r => r.Id);

        var results = new List<object>();
        foreach (var sheet in targetSheets)
        {
            var revisionIds = GetSheetRevisionIds(sheet, warnings);
            var additional = sheet.GetAdditionalRevisionIds().Select(id => id.Value).ToHashSet();
            var fromClouds = RevisionToolSupport.CloudRevisionIds(doc, sheet).ToHashSet();

            List<object>? revisionDetails = null;
            if (includeRevisionDetails)
            {
                revisionDetails = new List<object>();
                foreach (var rid in revisionIds)
                {
                    if (!revisionMap.TryGetValue(rid, out var rev))
                    {
                        warnings.Add($"Revision element {rid.Value} referenced by sheet '{sheet.SheetNumber}' not found.");
                        continue;
                    }
                    revisionDetails.Add(new
                    {
                        revisionId     = rev.Id.Value,
                        sequenceNumber = rev.SequenceNumber,
                        revisionNumber = TryGetRevisionNumber(rev),
                        revisionDate   = rev.RevisionDate,
                        description    = rev.Description,
                        issuedBy       = rev.IssuedBy,
                        issuedTo       = rev.IssuedTo,
                        issued         = rev.Issued,
                        onSheetBy      = additional.Contains(rid.Value)
                            ? (fromClouds.Contains(rid.Value) ? "both" : "added")
                            : "cloud"
                    });
                }
            }

            results.Add(new Dictionary<string, object?>
            {
                ["sheetId"]       = sheet.Id.Value,
                ["sheetNumber"]   = sheet.SheetNumber,
                ["sheetName"]     = sheet.Name,
                ["revisionCount"] = revisionIds.Count,
                ["revisions"]     = (object?)(includeRevisionDetails ? revisionDetails : null)
            });
        }

        sw.Stop();
        return Task.FromResult(new McpToolResult
        {
            RequestId  = request.RequestId,
            Success    = true,
            Message    = $"Returned revision data for {results.Count} sheet{(results.Count == 1 ? "" : "s")}.",
            Data       = new { sheetCount = results.Count, sheets = results },
            Warnings   = warnings,
            DurationMs = sw.ElapsedMilliseconds
        });
    }

    private static List<ElementId> GetSheetRevisionIds(ViewSheet sheet, List<string> warnings)
    {
        // Every revision the sheet's revision schedule shows: those added on the sheet and those its clouds bring.
        try
        {
            return sheet.GetAllRevisionIds().ToList();
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not read the revisions of sheet '{sheet.SheetNumber}': {ex.Message}");
            return new List<ElementId>();
        }
    }

    private static string TryGetRevisionNumber(Revision r)
    {
        try { return r.RevisionNumber; } catch { return string.Empty; }
    }
}
