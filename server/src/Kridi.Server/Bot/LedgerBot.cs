using Kridi.Server.Domain;
using Kridi.Server.Parsing;
using Kridi.Server.WhatsApp;
using Microsoft.EntityFrameworkCore;

namespace Kridi.Server.Bot;

/// <summary>Réponse à renvoyer au commerçant.</summary>
public record BotReply(string Text, IReadOnlyList<ReplyButton>? Buttons = null);

/// <summary>Exécute les commandes sur le carnet d'un commerce et rédige les réponses en darija.</summary>
public class LedgerBot(KridiDb db, IWhatsAppClient whatsApp, TimeProvider clock, ILogger<LedgerBot> logger)
{
    public const string UndoPrefix = "undo:";
    private static readonly TimeSpan UndoWindow = TimeSpan.FromHours(24);

    public static string Help =>
        """
        👋 مرحبا! صيفط ليا ميساج مكتوب ولا ڤوكال:

        ➕ *زيد 50 درهم لمحمد خدا زيت وسكر*
        ✅ *محمد خلص 100*
        ❓ *شحال على محمد*
        📋 *شكون اللي عليه*
        🔔 *فكر محمد*
        ↩️ *الغي* (باش تمسح آخر عملية)

        تقدر تكتب بالحروف حتى هي: zid 50 l mohamed
        """;

    public async Task<BotReply> ExecuteAsync(Shop shop, ParsedCommand cmd, CancellationToken ct = default)
    {
        var customers = await db.Customers.Where(c => c.ShopId == shop.Id && c.DeletedAt == null).ToListAsync(ct);

        switch (cmd.Kind)
        {
            case CommandKind.Help:
                return new(Help);
            case CommandKind.List:
                return await ListAsync(shop, ct);
            case CommandKind.Undo:
                return await UndoLastAsync(shop, ct);
            case CommandKind.Unknown:
                return new("ما فهمتش مزيان 🤔 عاود كتبها ولا صيفط ڤوكال.\nمثلا: *زيد 50 درهم لمحمد*\nكتب *عاوني* باش تشوف الأمثلة.");
        }

        if (string.IsNullOrWhiteSpace(cmd.Customer)) return new("شكون الزبون؟ عاود الميساج مع السمية ديالو.");

        var matches = NameMatcher.Find(customers, cmd.Customer);
        if (matches.Count > 1)
        {
            var names = string.Join("\n", matches.Take(5).Select(c => "• " + c.Name));
            return new($"كاين بزاف ديال الزبناء بهاد السمية:\n{names}\nعاود الميساج بالسمية كاملة.");
        }
        var customer = matches.FirstOrDefault();

        if (cmd.Kind is CommandKind.Credit or CommandKind.Payment)
        {
            if (cmd.Amount is not > 0) return new($"شحال المبلغ ديال {cmd.Customer}؟ مثلا: *زيد 50 درهم ل{cmd.Customer}*");
            var isNew = false;
            if (customer is null)
            {
                if (cmd.Kind == CommandKind.Payment) return new($"ما لقيتش شي زبون سميتو «{cmd.Customer}».");
                customer = new Customer { ShopId = shop.Id, Name = Capitalize(cmd.Customer), UpdatedAt = Now };
                db.Customers.Add(customer);
                isNew = true;
            }
            return await AddEntryAsync(shop, customer, cmd, isNew, ct);
        }

        if (customer is null) return new($"ما لقيتش شي زبون سميتو «{cmd.Customer}».");

        if (cmd.Kind == CommandKind.Balance)
        {
            var balance = await BalanceAsync(customer.Id, ct);
            return new(balance > 0
                ? $"💰 {customer.Name} باقي عليه *{DecimalFormat.Dh(balance)}*"
                : $"✅ {customer.Name} ما عليه والو.");
        }

        // CommandKind.Remind
        return await RemindAsync(shop, customer, ct);
    }

    /// <summary>Bouton « إلغاء » : annule précisément l'opération indiquée.</summary>
    public async Task<BotReply> HandleButtonAsync(Shop shop, string buttonId, CancellationToken ct = default)
    {
        if (!buttonId.StartsWith(UndoPrefix) || !int.TryParse(buttonId[UndoPrefix.Length..], out var entryId))
            return new(Help);
        var entry = await db.Entries.Include(e => e.Customer)
            .FirstOrDefaultAsync(e => e.Id == entryId && e.ShopId == shop.Id, ct);
        if (entry is null) return new("ما لقيتش هاد العملية.");
        return await UndoAsync(entry, ct);
    }

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private async Task<BotReply> AddEntryAsync(Shop shop, Customer customer, ParsedCommand cmd, bool isNew, CancellationToken ct)
    {
        var amount = cmd.Amount!.Value;
        var entry = new Entry
        {
            ShopId = shop.Id,
            Customer = customer,
            Amount = cmd.Kind == CommandKind.Credit ? amount : -amount,
            Note = cmd.Note ?? "",
            Source = EntrySource.WhatsApp,
            CreatedAt = Now,
            UpdatedAt = Now,
        };
        db.Entries.Add(entry);
        customer.UpdatedAt = Now;
        await db.SaveChangesAsync(ct);

        var balance = await BalanceAsync(customer.Id, ct);
        var line = cmd.Kind == CommandKind.Credit
            ? $"➕ تسجل *{DecimalFormat.Dh(amount)}* كريدي على *{customer.Name}*"
            : $"✅ *{customer.Name}* خلص *{DecimalFormat.Dh(amount)}*";
        var text = line
                   + (string.IsNullOrEmpty(cmd.Note) ? "" : $"\n🛒 {cmd.Note}")
                   + (isNew ? "\n🆕 زبون جديد تزاد للكناش." : "")
                   + (balance > 0 ? $"\n💰 باقي عليه: *{DecimalFormat.Dh(balance)}*" : "\n🎉 ما بقا عليه والو.");
        return new(text, [new ReplyButton(UndoPrefix + entry.Id, "↩️ إلغاء")]);
    }

    private async Task<BotReply> UndoLastAsync(Shop shop, CancellationToken ct)
    {
        var since = Now - UndoWindow;
        var last = await db.Entries.Include(e => e.Customer)
            .Where(e => e.ShopId == shop.Id && e.Source == EntrySource.WhatsApp && e.DeletedAt == null && e.CreatedAt >= since)
            .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
            .FirstOrDefaultAsync(ct);
        return last is null ? new("ما كاين حتى عملية جديدة باش نلغيها.") : await UndoAsync(last, ct);
    }

    private async Task<BotReply> UndoAsync(Entry entry, CancellationToken ct)
    {
        if (entry.DeletedAt != null) return new("هاد العملية ديجا تلغات.");
        entry.DeletedAt = Now;
        entry.UpdatedAt = Now;
        await db.SaveChangesAsync(ct);
        var balance = await BalanceAsync(entry.CustomerId, ct);
        var what = entry.Amount > 0 ? "الكريدي" : "الخلاص";
        return new($"↩️ تلغى {what} ديال *{DecimalFormat.Dh(Math.Abs(entry.Amount))}* على {entry.Customer!.Name}.\n💰 باقي عليه: *{DecimalFormat.Dh(Math.Max(balance, 0))}*");
    }

    private async Task<BotReply> ListAsync(Shop shop, CancellationToken ct)
    {
        // Agrégation en mémoire : SQLite ne sait pas additionner la colonne convertie en centimes.
        var entries = await db.Entries
            .Where(e => e.ShopId == shop.Id && e.DeletedAt == null && e.Customer!.DeletedAt == null)
            .Select(e => new { e.CustomerId, e.Customer!.Name, e.Amount })
            .ToListAsync(ct);
        var rows = entries.GroupBy(e => new { e.CustomerId, e.Name })
            .Select(g => new { g.Key.Name, Balance = g.Sum(e => e.Amount) });
        var debtors = rows.Where(r => r.Balance > 0).OrderByDescending(r => r.Balance).ToList();
        if (debtors.Count == 0) return new("🎉 حتى واحد ما عليه شي حاجة.");
        var lines = debtors.Take(20).Select((r, i) => $"{i + 1}. {r.Name}: {DecimalFormat.Dh(r.Balance)}");
        var more = debtors.Count > 20 ? $"\n… و {debtors.Count - 20} آخرين" : "";
        return new($"📋 *اللي عليهم الكريدي*\n{string.Join("\n", lines)}{more}\n\n💰 المجموع: *{DecimalFormat.Dh(debtors.Sum(r => r.Balance))}*");
    }

    private async Task<BotReply> RemindAsync(Shop shop, Customer customer, CancellationToken ct)
    {
        var balance = await BalanceAsync(customer.Id, ct);
        if (balance <= 0) return new($"✅ {customer.Name} ما عليه والو، ما كاين علاش نفكروه.");
        if (string.IsNullOrWhiteSpace(customer.Phone))
            return new($"ما عنديش الرقم ديال {customer.Name}. زيدو من التطبيق ديال كريدي.");
        try
        {
            // Modèle attendu : « السلام {{1}}، تذكير من {{2}}: باقي عليك {{3}}. »
            await whatsApp.SendTemplateAsync(PhoneFormat.ToInternational(customer.Phone),
                [customer.Name, shop.Name, DecimalFormat.Dh(balance)], ct);
            return new($"🔔 صيفطت تذكير ل{customer.Name} ({DecimalFormat.Dh(balance)}).");
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "Échec de l'envoi du rappel");
            return new("ما قدرتش نصيفط التذكير دابا، عاود من بعد.");
        }
    }

    private async Task<decimal> BalanceAsync(int customerId, CancellationToken ct)
    {
        // Somme côté client : SQLite ne sait pas additionner la colonne convertie en centimes.
        var amounts = await db.Entries.Where(e => e.CustomerId == customerId && e.DeletedAt == null)
            .Select(e => e.Amount).ToListAsync(ct);
        return amounts.Sum();
    }

    private static string Capitalize(string s) =>
        string.Join(' ', s.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.IsLetter(w[0]) && w[0] < 128 ? char.ToUpperInvariant(w[0]) + w[1..] : w));
}

public static class PhoneFormat
{
    /// <summary>06 12 34 56 78 → 212612345678 (format attendu par WhatsApp).</summary>
    public static string ToInternational(string phone)
    {
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        if (digits.StartsWith("00")) digits = digits[2..];
        if (digits.StartsWith('0')) digits = "212" + digits[1..];
        return digits;
    }
}
