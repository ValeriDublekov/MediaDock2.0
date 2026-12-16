using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MediaDock.Api.Administration;
using MediaDock.Api.Awards;
using MediaDock.Api.Authentication;
using MediaDock.Api.BackgroundJobs;
using MediaDock.Api.Catalog;
using MediaDock.Api.Favorites;
using MediaDock.Api.GoldenGlobes;
using MediaDock.Api.Health;
using MediaDock.Api.ImdbTitles;
using MediaDock.Api.IgnoredMovies;
using MediaDock.Api.Middleware;
using MediaDock.Api.Operations;
using MediaDock.Api.OscarAwards;
using MediaDock.Api.PersonalRatings;
using MediaDock.Api.Recommendations;
using MediaDock.Api.Sources;
using MediaDock.Application.Ingestion;
using MediaDock.Infrastructure.GoldenGlobes;
using MediaDock.Infrastructure.Epg;
using MediaDock.Infrastructure.Ingestion;
using MediaDock.Infrastructure.Metadata;
using MediaDock.Infrastructure.Persistence;
using MediaDock.Infrastructure.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace MediaDock.Api.DependencyInjection;

public static class ApiServiceCollectionExtensions
{
	public static IServiceCollection AddMediaDockApi(
		this IServiceCollection services,
		IConfiguration configuration,
		IHostEnvironment environment)
	{
		services.AddOpenApi();
		services.AddValidation();
		services.AddProblemDetails();
		services.AddExceptionHandler<ApiExceptionHandler>();
		services.AddApiRateLimiting(configuration, environment);
		services.AddGoogleSignIn(configuration, environment);
		services.AddAccessControl(configuration);
		services.AddDbContext<MediaDockDbContext>(options =>
			options.UseNpgsql(configuration.GetConnectionString("MediaDock")
				?? throw new InvalidOperationException("ConnectionStrings:MediaDock must be configured.")));
		services.AddScoped<InitialAdminBootstrapper>();
		services.AddScoped<UserAdministrationApiService>();
				services.AddScoped<IMovieTablesDashboardApiService, MovieTablesDashboardApiService>();
		services.AddIngestionInfrastructure();
		services.AddScoped<IFavoriteNotificationSender, PostfixFavoriteNotificationSender>();
		services.AddScoped<FavoriteNotificationDelivery>();
		services.AddHostedService<FavoriteNotificationWorker>();
		services.AddScoped<GoldenGlobeDatasetImporter>();
		services.AddScoped<ImdbTitleDatasetImporter>();
		services.AddScoped<ImdbDatasetCatalogImporter>();
		services.AddScoped<ImdbRatingSnapshotParser>();
		services.AddHttpClient<ImdbRatingRefreshService>(client =>
			client.Timeout = TimeSpan.FromMinutes(10));
		services.AddScoped<ImdbDatasetSnapshotParser>();
		services.AddSingleton(provider =>
		{
			var settings = provider.GetRequiredService<IConfiguration>();
			var database = new NpgsqlConnectionStringBuilder(settings.GetConnectionString("MediaDock"));
			var identity = $"{database.Host}:{database.Port}/{database.Database}";
			var suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)))[..16];
			return new ImdbDatasetSnapshotOptions(settings["BackgroundJobs:ImdbDatasetStagingDirectory"]
				?? Path.Combine(Path.GetTempPath(), $"mediadock-imdb-dataset-{suffix}"));
		});
		services.AddHttpClient<ImdbDatasetSnapshotService>(client =>
			client.Timeout = Timeout.InfiniteTimeSpan);
		services.AddScoped<BackgroundJobApiService>();
		services.AddScoped<BackgroundJobScheduler>();
		services.AddScoped<EpgJobQueue>();
		services.AddScoped<EpgFixtureImporter>();
		services.AddScoped<EpgSummaryReader>();
		services.AddScoped<EpgRefreshService>();
		services.AddScoped<EpgMaintenanceService>();
		services.AddScoped<IEpgSource, HarryGgSource>();
		services.AddScoped<RecoveryPilotService>();
		services.AddSingleton<Func<PostgresGeminiQuotaLimiter, TimeProvider, string, string, GeminiQuotaLimits, GeminiRecoveryRecommendationAdapter>>(
			provider => (limiter, clock, model, key, limits) => GeminiRecoveryRecommendationAdapter.Create(limiter, clock, true, model, key, limits,
				provider.GetRequiredService<ILogger<GeminiRecoveryRecommendationAdapter>>()));
		services.AddScoped(typeof(IBackgroundJobServiceFactory<>), typeof(BackgroundJobServiceFactory<>));
		services.AddKeyedScoped<IBackgroundJobHandler, RssScanBackgroundJobHandler>("rss_scan");
		services.AddKeyedScoped<IBackgroundJobHandler, RecoveryPilotBackgroundJobHandler>("rss_match_recovery");
		services.AddKeyedScoped<IBackgroundJobHandler, OscarImportBackgroundJobHandler>("oscar_import");
		services.AddKeyedScoped<IBackgroundJobHandler, GoldenGlobeImportBackgroundJobHandler>("golden_globe_import");
		services.AddKeyedScoped<IBackgroundJobHandler, ImdbTitleImportBackgroundJobHandler>("imdb_title_import");
		services.AddKeyedScoped<IBackgroundJobHandler, ImdbRatingRefreshBackgroundJobHandler>("imdb_rating_refresh");
		services.AddKeyedScoped<IBackgroundJobHandler, EpgRefreshBackgroundJobHandler>("epg_refresh");
		services.AddKeyedScoped<IBackgroundJobHandler, ImdbDatasetImportBackgroundJobHandler>("imdb_dataset_import");
		services.AddKeyedScoped<IBackgroundJobHandler, OscarEnrichmentBackgroundJobHandler>("oscar_enrichment");
		services.AddKeyedScoped<IBackgroundJobHandler, GoldenGlobeEnrichmentBackgroundJobHandler>("golden_globe_enrichment");
		services.AddKeyedScoped<IBackgroundJobHandler, ImdbTitleEnrichmentBackgroundJobHandler>("imdb_title_enrichment");
		services.AddKeyedScoped<IBackgroundJobHandler, ImdbCatalogEnrichmentBackgroundJobHandler>("imdb_catalog_enrichment");
		services.AddKeyedScoped<IBackgroundJobHandler, OmdbQuotaRecoveryBackgroundJobHandler>("omdb_quota_recovery");
		services.AddKeyedScoped<IBackgroundJobHandler, GoldenGlobeManualRefreshBackgroundJobHandler>("golden_globe_manual_refresh");
		if (configuration.GetValue("BackgroundJobs:DispatcherEnabled", true))
		{
			services.AddHostedService<BackgroundJobDispatcher>();
		}
		services.AddScoped<ICatalogApiService, CatalogApiService>();
		services.AddScoped<ImdbTitlesApiService>();
		services.AddScoped<IRssFeedPreviewApiService, RssFeedPreviewApiService>();
		services.AddScoped<ITorrentTitleMatchApiService, TorrentTitleMatchApiService>();
		services.AddScoped<IMovieAwardsApiService, MovieAwardsApiService>();
		services.AddScoped<FavoriteApiService>();
		services.AddScoped<IgnoredMoviesApiService>();
		services.AddScoped<PersonalRatingsApiService>();
		services.AddScoped<MovieRecommendationsApiService>();
		services.AddScoped<IOscarApiService, OscarApiService>();
		services.AddScoped<IGoldenGlobeApiService, GoldenGlobeApiService>();
		services.AddScoped<ISourceSettingsApiService, SourceSettingsApiService>();
		services.AddScoped<GeminiRuntimeConfigurationReader>();
		services.AddHttpClient<GeminiPromptService>(client => client.Timeout = TimeSpan.FromSeconds(60))
			.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
		services.AddScoped<IRecommendationSettingsApiService, RecommendationSettingsApiService>();
		services.AddScoped<IOperationalHistoryApiService, OperationalHistoryApiService>();
		services.AddScoped<IReadinessService, ReadinessService>();
		services.AddHttpClient<DeploymentControlApiService>(client =>
			client.BaseAddress = new Uri("http://mediadock-deploy-control"))
			.ConfigurePrimaryHttpMessageHandler(serviceProvider =>
			{
				var resolvedConfiguration = serviceProvider.GetRequiredService<IConfiguration>();
				return new SocketsHttpHandler
				{
					ConnectCallback = async (_, cancellationToken) =>
					{
						var socketPath = resolvedConfiguration["DeploymentControl:SocketPath"]
							?? "/run/mediadock-next-deploy-control/control.sock";
						var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
						try
						{
							await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken);
							return new NetworkStream(socket, ownsSocket: true);
						}
						catch
						{
							socket.Dispose();
							throw;
						}
					}
				};
			});

		return services;
	}
}