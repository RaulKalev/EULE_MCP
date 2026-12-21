using System;
using System.Collections.Generic;

namespace RevitMCP.Addin.UI.ViewModels;

/// <summary>
/// Which request the collapsed strip's peek shows. The peek stays open while anything waits for approval and closes
/// once nothing does. Pure, so the rule is unit-tested without WPF.
/// </summary>
public static class ApprovalPeek
{
    /// <param name="pendingIds">Ids of the requests waiting for approval, oldest first.</param>
    /// <param name="shownId">The request the peek shows now, or null when it is closed.</param>
    /// <returns>
    /// The request to show (null closes the peek), its 1-based place in the queue and the queue's length. The shown
    /// request stays while it is pending, so a request arriving never swaps the content under the user's pointer
    /// as they press Approve; once it is decided the oldest remaining one follows.
    /// </returns>
    public static (string? Id, int Position, int Count) Pick(IReadOnlyList<string> pendingIds, string? shownId)
    {
        if (pendingIds == null || pendingIds.Count == 0) return (null, 0, 0);

        if (shownId != null)
        {
            for (var i = 0; i < pendingIds.Count; i++)
            {
                if (string.Equals(pendingIds[i], shownId, StringComparison.Ordinal))
                    return (shownId, i + 1, pendingIds.Count);
            }
        }
        return (pendingIds[0], 1, pendingIds.Count);
    }

    /// <summary>The queue note beside the buttons: empty for a single request, "1 of 3" when more wait.</summary>
    public static string QueueText(int position, int count) => count > 1 ? $"{position} of {count}" : string.Empty;
}
