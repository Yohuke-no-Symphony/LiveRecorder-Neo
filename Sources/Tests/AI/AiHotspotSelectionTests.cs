using Xunit;
using Yohuke.LiveRecorder.Domain;
using Yohuke.LiveRecorder.Infrastructure.Analytics;

namespace Yohuke.LiveRecorder.AI.Tests;

public sealed class AiHotspotSelectionTests
{
    [Fact]
    public void RanksDiscussionBySpeakersAndKeepsOnlyDisjointClippedWindows()
    {
        var buckets = new[] { Minute(0, 1, 400), Minute(1, 5, 8), Minute(2, 5, 9), Minute(4, 5, 9), Minute(7, 2, 2) };
        var windows = AiHotspotSelection.Find("archive", buckets, 30000, 450000, baseline: false);

        Assert.Collection(windows, winner =>
        {
            Assert.Equal("archive", winner.SourceId);
            Assert.Equal((60000, 240000, 120000), (winner.FromMs, winner.ToMs, winner.PeakMs));
            Assert.Equal(5, winner.DanmuUsers);
            Assert.Equal(9, winner.DanmuCount);
        }, tail => Assert.Equal((360000, 450000, 420000), (tail.FromMs, tail.ToMs, tail.PeakMs)));
    }

    [Fact]
    public void FindsTypicalMinutesOutsideThePeakInEachHalfHour()
    {
        var buckets = new[]
        {
            Minute(3, 10, 12), Minute(4, 8, 9), Minute(5, 1, 10), Minute(7, 4, 8), Minute(9, 9, 12),
            Minute(33, 9, 10), Minute(35, 5, 6), Minute(37, 2, 4), Minute(63, 1, 2)
        };
        var baseline = AiHotspotSelection.Find("archive", buckets, 0, 3900000, baseline: true);

        Assert.Collection(baseline, first => Assert.Equal((420000, 480000), (first.FromMs, first.ToMs)),
            second => Assert.Equal((2220000, 2280000), (second.FromMs, second.ToMs)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReturnsNoWindowForAnEmptyRange(bool baseline)
    {
        Assert.Empty(AiHotspotSelection.Find("archive", [Minute(0, 1, 1)], 15000, 15000, baseline));
    }

    private static AiMetricBucket Minute(int minute, int speakers, int messages) =>
        new() { OffsetMs = minute * 60000, DurationMs = 60000, DanmuUsers = speakers, DanmuCount = messages };
}
