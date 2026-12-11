using Dapper;
using Intropy.BusinessIncidentService.Configuration;
using Intropy.BusinessIncidentService.Database;
using Intropy.BusinessIncidentService.Endpoints;
using Intropy.BusinessIncidentService.Health;
using Intropy.BusinessIncidentService.Outbox;
using Intropy.BusinessIncidentService.Telemetry;
using Intropy.BusinessIncidentService.Webhooks;
using Intropy.Telemetry.AspNetCore;

DefaultTypeMap.MatchNamesWithUnderscores = true;

var builder = WebApplication.CreateBuilder(args);
var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";

builder.WebHost.ConfigureKestrel(kestrel =>
{
    kestrel.ListenAnyIP(Ports.Public);
    kestrel.ListenAnyIP(Ports.Internal);
});

builder.Services.AddOpenTelemetry(conf =>
{
    conf.ServiceNamespace = "intropy";
    conf.ServiceName = ActivitySourceProvider.ActivitySourceName;
    conf.Environment = environment;
});

builder.Services.AddOpenApi();
builder.Services.AddSingleton<ShutdownCheck>();
builder.Services.AddHealthChecks()
    .AddCheck<BaseCheck>("base", tags: [HealthCheckTypes.Liveness, HealthCheckTypes.Readiness])
    .AddCheck<ShutdownCheck>("shutdown", tags: [HealthCheckTypes.Readiness]);

builder.Services.AddDaprClient();

if (builder.Configuration.GetValue<bool>("Database:UseAzureAuth"))
    builder.Services.AddSingleton<INpgsqlDataSourceFactory, AzureDataSourceFactory>();
else
    builder.Services.AddSingleton<INpgsqlDataSourceFactory, PostgresDataSourceFactory>();

builder.Services.AddSingleton(sp => sp.GetRequiredService<INpgsqlDataSourceFactory>().GetDataSource());
builder.Services.AddSingleton<IncidentRepository>();

builder.Services.AddOptions<DaprComponentsConfig>()
    .Bind(builder.Configuration.GetSection("DaprComponentsConfig"))
    .ValidateDataAnnotations()
    .ValidateOnStart();

var subscriberSection = builder.Configuration.GetSection(SubscriberOptions.Section);
builder.Services.AddOptions<SubscriberOptions>()
    .Bind(subscriberSection)
    .Validate(o => o.UsesNotifications || o.UsesWebhook,
        $"{SubscriberOptions.Section}:Type must be {SubscriberTypes.Notifications} or {SubscriberTypes.Webhook}")
    .Validate(o => !o.UsesWebhook || Uri.TryCreate(o.Webhook.Url, UriKind.Absolute, out _),
        $"{SubscriberOptions.Section}:Webhook:Url must be an absolute URL when the subscriber is the webhook")
    .Validate(o => !o.UsesWebhook || !string.IsNullOrWhiteSpace(o.Webhook.Secret),
        $"{SubscriberOptions.Section}:Webhook:Secret is required when the subscriber is the webhook")
    .ValidateOnStart();
builder.Services.AddOptions<DaprComponentsConfig>()
    .Validate<Microsoft.Extensions.Options.IOptions<SubscriberOptions>>(
        (dapr, subscriber) => !subscriber.Value.UsesNotifications
                              || (!string.IsNullOrWhiteSpace(dapr.NotificationPubSubName)
                                  && !string.IsNullOrWhiteSpace(dapr.NotificationTopicName)),
        "DaprComponentsConfig:NotificationPubSubName and :NotificationTopicName are required " +
        "when the subscriber is the notification queue");
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient<WebhookSender>(WebhookSender.HttpClientName, (sp, http) =>
    http.Timeout = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SubscriberOptions>>().Value.Webhook.Timeout);
builder.Services.AddSingleton<NotificationPublisher>();
builder.Services.AddTransient<WebhookPublisher>();
// One outbox, one processor: it hands each event to the install's one subscriber.
builder.Services.AddTransient<IOutboxPublisher>(sp =>
    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<SubscriberOptions>>().Value.UsesWebhook
        ? sp.GetRequiredService<WebhookPublisher>()
        : sp.GetRequiredService<NotificationPublisher>());

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().RequireHost($"*:{Ports.Public}");
}

app.MapHealthEndpoints();
app.MapEventEndpoints();
app.MapIncidentEndpoints();
app.MapOutboxEndpoints();

app.Run();