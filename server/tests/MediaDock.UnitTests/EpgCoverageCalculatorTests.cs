using MediaDock.Application.Epg;

namespace MediaDock.UnitTests;

public sealed class EpgCoverageCalculatorTests
{
    [Theory]
    [InlineData("2026-03-28T22:00:00+00:00", "2026-03-29T21:00:00+00:00", 2026, 3, 29, 23)]
    [InlineData("2026-10-24T21:00:00+00:00", "2026-10-25T22:00:00+00:00", 2026, 10, 25, 25)]
    public void CalculatesActualSofiaDayLength(string start, string end, int year, int month, int day, int hours)
    {
        var coverage = Assert.Single(EpgCoverageCalculator.Calculate([Slot(start, end)]));

        Assert.Equal(new DateOnly(year, month, day), coverage.Date);
        Assert.Equal(hours * 3600, coverage.DaySeconds);
        Assert.Equal(coverage.DaySeconds, coverage.CoveredSeconds);
    }

    [Fact]
    public void SplitsAtMidnightMergesOverlapsAndIgnoresUnknownEnd()
    {
        var coverage = EpgCoverageCalculator.Calculate([
            Slot("2026-12-11T21:30:00+00:00", "2026-12-11T22:30:00+00:00"),
            Slot("2026-12-11T22:00:00+00:00", "2026-12-11T23:00:00+00:00"),
            Slot("2026-12-11T23:00:00+00:00", null),
        ]);

        Assert.Equal(2, coverage.Count);
        Assert.Equal(1800, coverage[0].CoveredSeconds);
        Assert.Equal(3600, coverage[1].CoveredSeconds);
        Assert.Equal(2, coverage[1].SlotCount);
        Assert.Single(coverage[1].Intervals);
    }

    private static EpgSlot Slot(string start, string? end) => new(
        "btv.bg", DateTimeOffset.Parse(start), end is null ? null : DateTimeOffset.Parse(end),
        "Филм", null, EpgTitleParser.Parse("Филм"));
}