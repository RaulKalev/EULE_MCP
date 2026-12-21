using RevitMCP.Addin.UI.ViewModels;
using Xunit;

namespace RevitMCP.Tests;

/// <summary>Which request the collapsed strip's peek shows while requests wait for approval.</summary>
public class ApprovalPeekTests
{
    [Fact]
    public void NothingPending_ClosesThePeek()
    {
        Assert.Equal((null, 0, 0), ApprovalPeek.Pick([], "a"));
        Assert.Equal((null, 0, 0), ApprovalPeek.Pick([], null));
    }

    [Fact]
    public void ClosedPeek_OpensOnTheOldestRequest()
    {
        Assert.Equal(("a", 1, 2), ApprovalPeek.Pick(["a", "b"], null));
    }

    [Fact]
    public void ShownRequest_StaysWhileItIsPending_EvenWhenAnotherArrives()
    {
        Assert.Equal(("a", 1, 3), ApprovalPeek.Pick(["a", "b", "c"], "a"));
        Assert.Equal(("b", 2, 3), ApprovalPeek.Pick(["a", "b", "c"], "b"));
    }

    [Fact]
    public void DecidedRequest_IsFollowedByTheOldestStillWaiting()
    {
        Assert.Equal(("b", 1, 2), ApprovalPeek.Pick(["b", "c"], "a"));
    }

    [Theory]
    [InlineData(1, 1, "")]
    [InlineData(1, 3, "1 of 3")]
    [InlineData(2, 2, "2 of 2")]
    public void QueueText_OnlyWhenMoreWait(int position, int count, string expected)
    {
        Assert.Equal(expected, ApprovalPeek.QueueText(position, count));
    }
}
