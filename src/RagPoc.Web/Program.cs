using System.Threading.RateLimiting;
using RagPoc.Core.DependencyInjection;
using RagPoc.Core.Options;
using RagPoc.Infrastructure.DependencyInjection;
using RagPoc.Web.Components;
using RagPoc.Web.Services;

const string PerIpPolicy = "per-ip";

var builder = WebApplication.CreateBuilder(args);

// API keys and other secrets belong in user-secrets, environment variables or a secrets manager, never in committed config.
ConfigurationSecrets.ThrowIfInJsonFiles(builder.Configuration);

// UI
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// RAG defaults (overridable per request from the UI)
builder.Services.Configure<ChunkingOptions>(builder.Configuration.GetSection(ChunkingOptions.SectionName));
builder.Services.Configure<RetrievalOptions>(builder.Configuration.GetSection(RetrievalOptions.SectionName));
builder.Services.Configure<SearchOptions>(builder.Configuration.GetSection(SearchOptions.SectionName));

// RAG pipeline (provider-agnostic) + the AI providers selected in configuration + file readers for uploads
builder.Services.AddRagCore();
builder.Services.AddRagAiProviders(builder.Configuration);
builder.Services.AddRagDocumentReaders();

// Web-specific helpers
builder.Services.AddSingleton<MarkdownRenderer>();
builder.Services.AddSingleton<SampleDocumentLoader>();
builder.Services.AddHostedService<SampleDataSeeder>();

// Demo portal: uploads, AI answers, and per-tab state (chat history, document viewer)
builder.Services.AddSingleton<DocumentUploadService>();
builder.Services.AddSingleton<AnswerService>();
builder.Services.AddScoped<AssistantConversation>();
builder.Services.AddScoped<DocumentViewerState>();

// Cost and abuse limits: per-tab limits for searches and answers, plus a per-IP limit on page loads and connections
var limitsSection = builder.Configuration.GetSection(UsageLimitOptions.SectionName);
var limits = limitsSection.Get<UsageLimitOptions>() ?? new UsageLimitOptions();
builder.Services.Configure<UsageLimitOptions>(limitsSection);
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
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseRateLimiter();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode(options => options.ContentSecurityFrameAncestorsPolicy = "'none'") // match SecurityHeaders
    .RequireRateLimiting(PerIpPolicy);

app.Run();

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
