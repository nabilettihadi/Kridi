using System.Threading.Channels;
using Kridi.Server.Domain;
using Kridi.Server.Parsing;
using Kridi.Server.Speech;
using Kridi.Server.WhatsApp;
using Microsoft.EntityFrameworkCore;

namespace Kridi.Server.Bot;

/// <summary>Traite un message WhatsApp entrant de bout en bout.</summary>
public class MessageProcessor(
    KridiDb db,
    ICommandParser parser,
    ITranscriber transcriber,
    IWhatsAppClient whatsApp,
    LedgerBot bot,
    ILogger<MessageProcessor> logger)
{
    public async Task ProcessAsync(IncomingMessage msg, CancellationToken ct = default)
    {
        // Meta peut livrer deux fois le même message.
        if (await db.ProcessedMessages.AnyAsync(p => p.Id == msg.Id, ct)) return;
        db.ProcessedMessages.Add(new ProcessedMessage { Id = msg.Id });
        await db.SaveChangesAsync(ct);

        var shop = await db.Shops.FirstOrDefaultAsync(s => s.OwnerPhone == msg.From, ct);
        if (shop is null)
        {
            logger.LogInformation("Message d'un numéro non inscrit ignoré");
            await whatsApp.SendTextAsync(msg.From, "هاد الرقم ما مسجلش ف كريدي. سجل الحانوت ديالك من التطبيق أولا.", ct);
            return;
        }

        var reply = await HandleAsync(shop, msg, ct);
        if (reply.Buttons is { Count: > 0 })
            await whatsApp.SendButtonsAsync(msg.From, reply.Text, reply.Buttons, ct);
        else
            await whatsApp.SendTextAsync(msg.From, reply.Text, ct);
    }

    private async Task<BotReply> HandleAsync(Shop shop, IncomingMessage msg, CancellationToken ct)
    {
        if (msg.Kind == IncomingKind.ButtonReply) return await bot.HandleButtonAsync(shop, msg.Content, ct);

        var text = msg.Content;
        var heard = "";
        if (msg.Kind == IncomingKind.Audio)
        {
            var (audio, mime) = await whatsApp.DownloadMediaAsync(msg.Content, ct);
            var transcript = await transcriber.TranscribeAsync(audio, mime, ct);
            if (string.IsNullOrWhiteSpace(transcript))
                return new("ما سمعتش مزيان 🎙️ عاود صيفط الڤوكال ولا كتب الميساج.");
            text = transcript;
            heard = $"🎙️ سمعت: «{transcript}»\n\n";
        }

        var names = await db.Customers.Where(c => c.ShopId == shop.Id && c.DeletedAt == null)
            .Select(c => c.Name).ToListAsync(ct);
        var cmd = await parser.ParseAsync(text, names, ct);
        var reply = await bot.ExecuteAsync(shop, cmd, ct);
        return reply with { Text = heard + reply.Text };
    }
}

/// <summary>
/// File d'attente : le webhook répond tout de suite à Meta (qui exige une réponse rapide)
/// et le traitement (téléchargement, transcription, Claude) se fait en arrière-plan.
/// </summary>
public class MessageQueue
{
    private readonly Channel<IncomingMessage> _channel = Channel.CreateUnbounded<IncomingMessage>();
    public ValueTask EnqueueAsync(IncomingMessage msg) => _channel.Writer.WriteAsync(msg);
    public IAsyncEnumerable<IncomingMessage> ReadAllAsync(CancellationToken ct) => _channel.Reader.ReadAllAsync(ct);
}

public class MessageWorker(MessageQueue queue, IServiceScopeFactory scopes, ILogger<MessageWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var msg in queue.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<MessageProcessor>().ProcessAsync(msg, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Échec du traitement du message {Id}", msg.Id);
            }
        }
    }
}
