using System.Net.Mail;
using MediaDock.Infrastructure.Ingestion;

namespace MediaDock.Api.BackgroundJobs;

internal sealed class FavoriteNotificationWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<FavoriteNotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue<bool>("FavoriteNotifications:Enabled"))
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<FavoriteNotificationDelivery>().SendPendingAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning("Favorite notification worker failed ({ErrorType}).", exception.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

internal sealed class PostfixFavoriteNotificationSender(IConfiguration configuration) : IFavoriteNotificationSender
{
    public async Task SendAsync(string recipient, string subject, string body, CancellationToken cancellationToken)
    {
        var host = configuration["FavoriteNotifications:SmtpHost"];
        var from = configuration["FavoriteNotifications:From"];
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from))
        {
            throw new InvalidOperationException("Favorite notification SMTP host and sender must be configured.");
        }

        using var message = new MailMessage(new MailAddress(from), new MailAddress(recipient))
        {
            Subject = subject,
            Body = body
        };
        using var client = new SmtpClient(host, 25) { EnableSsl = false };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await client.SendMailAsync(message, timeout.Token);
    }
}