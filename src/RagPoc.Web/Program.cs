using System.Threading.RateLimiting;
using RagPoc.Web.Components;
using RagPoc.Web.Services;

const string PerIpPolicy = "per-ip";

var builder = WebApplication.CreateBuilder(args);

// API keys and other secrets belong in user-secrets, environment variables or a secrets manager, never in committed config.
ConfigurationSecrets.ThrowIfInJsonFiles(builder.Configuration);

// UI
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// RAG pipeline, AI providers, document readers, uploads and answers (shared with the evaluation tool and the tests)
builder.Services.AddRagServices(builder.Configuration);
builder.Services.AddHostedService<SampleDataSeeder>();

// Demo portal: per-tab state (chat history, document viewer)
builder.Services.AddScoped<AssistantConversation>();
builder.Services.AddScoped<DocumentViewerState>();

// Cost and abuse limits: per-tab limits for searches and answers, plus a per-IP limit on page loads and connections
var limits = builder.Configuration.GetSection(UsageLimitOptions.SectionName).Get<UsageLimitOptions>() ?? new UsageLimitOptions();
builder.Services.AddScoped<UsageLimiter>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(PerIpPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limits.RequestsPerMinutePerIp,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
        }));
});

var app = builder.Build();

WarnIfPromptsAreLogged(app);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseSecurityHeaders(app.Environment.IsDevelopment());

// No sign-in: only this machine may connect, even if the app is started on a network address (see LocalClientsOnly).
var allowRemoteClients = app.Configuration.GetValue(LocalClientsOnly.SettingName, defaultValue: false);
WarnIfRemoteClientsAllowed(app, allowRemoteClients);
app.UseLocalClientsOnly(allowRemoteClients);

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseRateLimiter();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode(options => options.ContentSecurityFrameAncestorsPolicy = "'none'") // match SecurityHeaders
    .RequireRateLimiting(PerIpPolicy);

app.Run();

static void WarnIfRemoteClientsAllowed(WebApplication app, bool allowRemoteClients)
{
    if (allowRemoteClients)
    {
#pragma warning disable CA1848 // One-off startup message; a LoggerMessage delegate would add nothing.
        app.Logger.LogWarning(
            "{Setting} is on: other machines may connect, and the app has no sign-in. Anyone who can reach it can read, " +
            "ask about and delete every document. Put authentication in front of it.", LocalClientsOnly.SettingName);
#pragma warning restore CA1848
    }
}

// The AI clients are wrapped with UseLogging(), which logs full prompts (document contents) and answers at Trace level.
static void WarnIfPromptsAreLogged(WebApplication app)
{
    var aiLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Microsoft.Extensions.AI.LoggingChatClient");
    if (!app.Environment.IsDevelopment() && aiLogger.IsEnabled(LogLevel.Trace))
    {
#pragma warning disable CA1848 // One-off startup message; a LoggerMessage delegate would add nothing.
        app.Logger.LogWarning(
            "Microsoft.Extensions.AI logging is at Trace: full prompts, including document contents, are written to the logs. " +
            "Use Information or higher outside development.");
#pragma warning restore CA1848
    }
}
