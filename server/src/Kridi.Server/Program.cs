using System.Text.Json;
using Anthropic;
using Kridi.Server.Api;
using Kridi.Server.Bot;
using Kridi.Server.Domain;
using Kridi.Server.Parsing;
using Kridi.Server.Speech;
using Kridi.Server.WhatsApp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Services.AddDbContext<KridiDb>(o =>
    o.UseSqlite(config.GetConnectionString("Kridi") ?? "Data Source=kridi.db"));
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.Configure<WhatsAppOptions>(config.GetSection("WhatsApp"));
builder.Services.Configure<SpeechOptions>(config.GetSection("Speech"));
builder.Services.AddHttpClient<IWhatsAppClient, WhatsAppCloudClient>();

if (config.GetSection("Speech").Get<SpeechOptions>() is { Enabled: true })
    builder.Services.AddHttpClient<ITranscriber, AzureSpeechTranscriber>();
else
    builder.Services.AddSingleton<ITranscriber, DisabledTranscriber>();

// Claude n'est utilisé que si une clé API est configurée ; sinon, seules les règles darija servent.
builder.Services.AddSingleton<DarijaRuleParser>();
var anthropicKey = config["Anthropic:ApiKey"] is { Length: > 0 } fromConfig
    ? fromConfig
    : Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
if (config.GetValue("Anthropic:Enabled", true) && !string.IsNullOrEmpty(anthropicKey))
{
    builder.Services.AddSingleton(new AnthropicClient { ApiKey = anthropicKey });
    builder.Services.AddSingleton<ClaudeCommandParser>();
}
builder.Services.AddSingleton<ICommandParser>(sp =>
    new CompositeCommandParser(sp.GetRequiredService<DarijaRuleParser>(), sp.GetService<ClaudeCommandParser>()));

builder.Services.AddScoped<LedgerBot>();
builder.Services.AddScoped<MessageProcessor>();
builder.Services.AddSingleton<MessageQueue>();
builder.Services.AddHostedService<MessageWorker>();

var app = builder.Build();

using (var scope = app.Services.CreateScope())
    scope.ServiceProvider.GetRequiredService<KridiDb>().Database.EnsureCreated();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

// Vérification du webhook par Meta (une fois, lors de la configuration).
app.MapGet("/webhooks/whatsapp", (HttpRequest req, IOptions<WhatsAppOptions> o) =>
{
    var q = req.Query;
    return q["hub.mode"] == "subscribe" && !string.IsNullOrEmpty(o.Value.VerifyToken) && q["hub.verify_token"] == o.Value.VerifyToken
        ? Results.Text(q["hub.challenge"].ToString())
        : Results.StatusCode(StatusCodes.Status403Forbidden);
});

// Réception des messages : signature vérifiée, mise en file, réponse immédiate.
app.MapPost("/webhooks/whatsapp", async (HttpRequest req, IOptions<WhatsAppOptions> o, MessageQueue queue, ILogger<Program> log) =>
{
    using var ms = new MemoryStream();
    await req.Body.CopyToAsync(ms);
    var body = ms.ToArray();
    if (!WebhookSignature.IsValid(body, req.Headers["X-Hub-Signature-256"], o.Value.AppSecret))
        return Results.Unauthorized();

    try
    {
        using var doc = JsonDocument.Parse(body);
        foreach (var msg in WebhookPayload.ParseMessages(doc.RootElement)) await queue.EnqueueAsync(msg);
    }
    catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
    {
        log.LogWarning(ex, "Charge de webhook illisible");
    }
    return Results.Ok();
});

app.MapAppApi();
app.Run();

public partial class Program;
