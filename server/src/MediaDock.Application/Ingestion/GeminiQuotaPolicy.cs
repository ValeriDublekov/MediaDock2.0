namespace MediaDock.Application.Ingestion;

public sealed record GeminiQuotaLimits(int RequestsPerMinute, int InputTokensPerMinute, int RequestsPerDay, int HeadroomPercent);

public sealed record GeminiQuotaReservation(DateTimeOffset ReservedAt, int InputTokens);

public sealed record GeminiQuotaDecision(bool Allowed, string Reason, DateTimeOffset? NextAttemptAt);

public static class GeminiQuotaPolicy
{
    private static readonly TimeZoneInfo Pacific = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    public static GeminiQuotaDecision Evaluate(
        GeminiQuotaLimits? limits,
        DateTimeOffset now,
        int estimatedInputTokens,
        IReadOnlyCollection<GeminiQuotaReservation> reservations)
    {
        ArgumentNullException.ThrowIfNull(reservations);
        if (limits is null || limits.RequestsPerMinute <= 0 || limits.InputTokensPerMinute <= 0 ||
            limits.RequestsPerDay <= 0 || limits.HeadroomPercent is < 0 or >= 100)
        {
            return new(false, "quota_not_configured", null);
        }

        if (estimatedInputTokens <= 0 || reservations.Any(reservation => reservation.InputTokens <= 0 || reservation.ReservedAt > now))
        {
            return new(false, "invalid_reservation", null);
        }

        var requestsPerMinute = WithHeadroom(limits.RequestsPerMinute, limits.HeadroomPercent);
        var tokensPerMinute = WithHeadroom(limits.InputTokensPerMinute, limits.HeadroomPercent);
        var requestsPerDay = WithHeadroom(limits.RequestsPerDay, limits.HeadroomPercent);
        if (requestsPerMinute == 0 || tokensPerMinute == 0 || requestsPerDay == 0)
        {
            return new(false, "quota_not_configured", null);
        }

        if (estimatedInputTokens > tokensPerMinute)
        {
            return new(false, "input_exceeds_capacity", null);
        }

        var pacificNow = TimeZoneInfo.ConvertTime(now, Pacific);
        var day = DateOnly.FromDateTime(pacificNow.DateTime);
        if (reservations.Count(reservation =>
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(reservation.ReservedAt, Pacific).DateTime) == day) >= requestsPerDay)
        {
            var nextMidnight = day.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            return new(false, "daily_quota", new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(nextMidnight, Pacific), TimeSpan.Zero));
        }

        var recent = reservations.Where(reservation => reservation.ReservedAt > now - Window)
            .OrderBy(reservation => reservation.ReservedAt).ToArray();
        var next = now;
        if (recent.Length > 0)
        {
            var pacedAt = recent[^1].ReservedAt + TimeSpan.FromSeconds(60d / requestsPerMinute);
            if (pacedAt > next)
            {
                next = pacedAt;
            }
        }

        foreach (var reservation in recent)
        {
            var remaining = recent.Where(item => item.ReservedAt > next - Window).ToArray();
            if (remaining.Length < requestsPerMinute &&
                remaining.Sum(item => (long)item.InputTokens) + estimatedInputTokens <= tokensPerMinute)
            {
                break;
            }

            var expiresAt = reservation.ReservedAt + Window;
            if (expiresAt > next)
            {
                next = expiresAt;
            }
        }

        return next > now ? new(false, "minute_quota", next) : new(true, "available", null);
    }

    private static int WithHeadroom(int limit, int headroomPercent) =>
        (int)((long)limit * (100 - headroomPercent) / 100);
}