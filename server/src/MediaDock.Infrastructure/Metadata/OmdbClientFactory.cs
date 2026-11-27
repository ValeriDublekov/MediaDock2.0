using MediaDock.Application.Metadata;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.Persistence;

namespace MediaDock.Infrastructure.Metadata;

public sealed class OmdbClientFactory(
    HttpClient httpClient,
    IOmdbRequestBudget requestBudget,
    TimeProvider timeProvider,
    MediaDockDbContext dbContext) : IOmdbClientFactory
{
    public IOmdbClient Create(string apiKey, int dailyRequestLimit) => new OmdbClient(
        httpClient,
        apiKey,
        requestBudget: requestBudget,
        dailyRequestLimit: dailyRequestLimit,
        timeProvider: timeProvider);

    public IOmdbClient CreateRecovery(string apiKey, int dailyRequestLimit, Guid groupId)
    {
        if (groupId == Guid.Empty)
        {
            throw new ArgumentException("A recovery group ID is required.", nameof(groupId));
        }

        return new OmdbClient(httpClient, apiKey, requestBudget: requestBudget, dailyRequestLimit: dailyRequestLimit,
            timeProvider: timeProvider, attemptBudget: new PostgresRecoveryOmdbAttemptBudget(dbContext, groupId));
    }
}