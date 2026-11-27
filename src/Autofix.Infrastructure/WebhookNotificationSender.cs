using System.Net.Http.Json;
using Autofix.Application;
using Autofix.Domain;

namespace Autofix.Infrastructure;

public sealed class WebhookNotificationSender : INotificationSender
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly AutofixConfig _config;

    public WebhookNotificationSender(IHttpClientFactory httpClientFactory, AutofixConfig config)
    {
        _httpClientFactory = httpClientFactory;
        _config = config;
    }

    public async Task SendAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_config.Server.NotificationWebhookUrl))
        {
            return;
        }

        var client = _httpClientFactory.CreateClient("notifications");
        var payload = new
        {
            notification.Event,
            notification.TargetUserId,
            notification.TargetName,
            notification.Channel,
            notification.PayloadJson,
            notification.CreatedAt
        };

        using var response = await client.PostAsJsonAsync(_config.Server.NotificationWebhookUrl, payload, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}
