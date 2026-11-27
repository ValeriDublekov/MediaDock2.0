using MediaDock.Application.Ingestion;

namespace MediaDock.UnitTests;

public sealed class GeminiQuotaPolicyTests
{
    private static readonly GeminiQuotaLimits Limits = new(10, 1000, 100, 20);
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MissingLimitsAndOversizedInputFailClosed()
    {
        Assert.Equal("quota_not_configured", GeminiQuotaPolicy.Evaluate(null, Now, 1, []).Reason);
        Assert.Equal("input_exceeds_capacity", GeminiQuotaPolicy.Evaluate(Limits, Now, 801, []).Reason);
        Assert.True(GeminiQuotaPolicy.Evaluate(Limits, Now, 800, []).Allowed);
    }

    [Fact]
    public void PacesRequestsWithoutSleeping()
    {
        var result = GeminiQuotaPolicy.Evaluate(Limits, Now, 100, [new(Now.AddSeconds(-1), 100)]);

        Assert.False(result.Allowed);
        Assert.Equal(Now.AddSeconds(6.5), result.NextAttemptAt);
    }

    [Fact]
    public void WaitsForEnoughRollingTokenCapacity()
    {
        var reservations = new[] { new GeminiQuotaReservation(Now.AddSeconds(-50), 400), new(Now.AddSeconds(-20), 300) };
        var result = GeminiQuotaPolicy.Evaluate(Limits, Now, 400, reservations);

        Assert.Equal("minute_quota", result.Reason);
        Assert.Equal(Now.AddSeconds(10), result.NextAttemptAt);
    }

    [Theory]
    [InlineData("2026-03-08T20:00:00Z", "2026-03-09T07:00:00Z")]
    [InlineData("2026-11-01T20:00:00Z", "2026-11-02T08:00:00Z")]
    public void DailyLimitResetsAtPacificMidnightAcrossDaylightSaving(string time, string expected)
    {
        var now = DateTimeOffset.Parse(time);
        var result = GeminiQuotaPolicy.Evaluate(new(10, 1000, 1, 0), now, 10, [new(now.AddMinutes(-5), 10)]);

        Assert.Equal("daily_quota", result.Reason);
        Assert.Equal(DateTimeOffset.Parse(expected), result.NextAttemptAt);
    }

    [Fact]
    public void RejectsReservationsFromTheFuture()
    {
        Assert.Equal("invalid_reservation", GeminiQuotaPolicy.Evaluate(Limits, Now, 100, [new(Now.AddSeconds(1), 1)]).Reason);
    }
}