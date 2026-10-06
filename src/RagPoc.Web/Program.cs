using RagPoc.Core.DependencyInjection;
using RagPoc.Core.Options;
using RagPoc.Infrastructure.DependencyInjection;
using RagPoc.Web.Components;
using RagPoc.Web.Services;

var builder = WebApplication.CreateBuilder(args);

// UI
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// RAG defaults (overridable per request from the UI)
builder.Services.Configure<ChunkingOptions>(builder.Configuration.GetSection(ChunkingOptions.SectionName));
builder.Services.Configure<RetrievalOptions>(builder.Configuration.GetSection(RetrievalOptions.SectionName));

// RAG pipeline (provider-agnostic) + the AI providers selected in configuration
builder.Services.AddRagCore();
builder.Services.AddRagAiProviders(builder.Configuration);

// Web-specific helpers
builder.Services.AddSingleton<MarkdownRenderer>();
builder.Services.AddSingleton<SampleDocumentLoader>();
builder.Services.AddHostedService<SampleDataSeeder>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();
