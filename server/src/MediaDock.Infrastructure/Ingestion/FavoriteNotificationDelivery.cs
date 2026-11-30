using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MediaDock.Infrastructure.Ingestion;

public interface IFavoriteNotificationSender
{
    Task SendAsync(string recipient, string subject, string body, CancellationToken cancellationToken);
}

public sealed class FavoriteNotificationDelivery(
    MediaDockDbContext dbContext,
    IFavoriteNotificationSender sender,
    TimeProvider timeProvider,
    ILogger<FavoriteNotificationDelivery> logger)
{
    public async Task SendPendingAsync(CancellationToken cancellationToken)
    {
        long lastUserId = 0;
        while (true)
        {
            var users = await dbContext.FavoriteAvailabilityNotifications.AsNoTracking()
                .Where(notification => notification.SentAt == null && notification.UserId > lastUserId)
                .Select(notification => notification.UserId)
                .Distinct()
                .OrderBy(userId => userId)
                .Take(100)
                .ToListAsync(cancellationToken);
            if (users.Count == 0)
            {
                return;
            }

            foreach (var userId in users)
            {
                try
                {
                    await SendForUserAsync(userId, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    logger.LogWarning("Favorite notification delivery failed ({ErrorType}).", exception.GetType().Name);
                }

                dbContext.ChangeTracker.Clear();
                lastUserId = userId;
            }
        }
    }

    private async Task SendForUserAsync(long userId, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var pending = await dbContext.FavoriteAvailabilityNotifications.FromSqlInterpolated($"""
            SELECT * FROM favorite_availability_notifications
            WHERE user_id = {userId} AND sent_at IS NULL
            ORDER BY id LIMIT 100 FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);
        if (pending.Count == 0)
        {
            return;
        }

        var user = await dbContext.Users.AsNoTracking().SingleAsync(value => value.Id == userId, cancellationToken);
        var imdbIds = pending.Select(notification => notification.ImdbId).Distinct().ToArray();
        var movies = user.Status == "active"
            ? await dbContext.ImdbFavoriteMovies.AsNoTracking()
                .Where(favorite => favorite.UserId == userId && favorite.ToDownload && imdbIds.Contains(favorite.ImdbId))
                .Select(favorite => new { favorite.ImdbId, favorite.ImdbTitle.TitleText, favorite.ImdbTitle.Year, favorite.ImdbTitle.ImdbRating })
                .ToListAsync(cancellationToken)
            : [];
        var eligibleIds = movies.Select(movie => movie.ImdbId).ToHashSet(StringComparer.Ordinal);
        dbContext.FavoriteAvailabilityNotifications.RemoveRange(pending.Where(notification => !eligibleIds.Contains(notification.ImdbId)));
        if (movies.Count > 0)
        {
            var body = FavoriteAvailabilityMessage.CreateBody(movies.Select(movie =>
                new FavoriteAvailableMovie(movie.TitleText ?? movie.ImdbId, movie.Year, movie.ImdbRating)));
            await sender.SendAsync(user.NormalizedEmail, FavoriteAvailabilityMessage.Subject, body, cancellationToken);
            var sentAt = timeProvider.GetUtcNow();
            foreach (var notification in pending.Where(notification => eligibleIds.Contains(notification.ImdbId)))
            {
                notification.SentAt = sentAt;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}