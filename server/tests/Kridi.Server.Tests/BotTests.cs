using Kridi.Server.Bot;
using Kridi.Server.Domain;
using Kridi.Server.Parsing;
using Kridi.Server.WhatsApp;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kridi.Server.Tests;

public sealed class FakeWhatsApp : IWhatsAppClient
{
    public List<(string To, string Text, IReadOnlyList<ReplyButton>? Buttons)> Sent { get; } = [];
    public List<(string To, IReadOnlyList<string> Params)> Templates { get; } = [];

    public Task SendTextAsync(string to, string text, CancellationToken ct = default)
    {
        lock (Sent) Sent.Add((to, text, null));
        return Task.CompletedTask;
    }

    public Task SendButtonsAsync(string to, string text, IReadOnlyList<ReplyButton> buttons, CancellationToken ct = default)
    {
        lock (Sent) Sent.Add((to, text, buttons));
        return Task.CompletedTask;
    }

    public Task SendTemplateAsync(string to, IReadOnlyList<string> bodyParameters, CancellationToken ct = default)
    {
        Templates.Add((to, bodyParameters));
        return Task.CompletedTask;
    }

    public Task<(byte[] Data, string MimeType)> DownloadMediaAsync(string mediaId, CancellationToken ct = default) =>
        Task.FromResult((new byte[] { 1, 2, 3 }, "audio/ogg"));
}

public sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed class LedgerBotTests : IDisposable
{
    private readonly SqliteConnection _conn = new("Data Source=:memory:");
    private readonly KridiDb _db;
    private readonly FakeWhatsApp _wa = new();
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 11, 13, 10, 0, 0, TimeSpan.Zero));
    private readonly LedgerBot _bot;
    private readonly DarijaRuleParser _parser = new();
    private readonly Shop _shop;

    public LedgerBotTests()
    {
        _conn.Open();
        _db = new KridiDb(new DbContextOptionsBuilder<KridiDb>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        _shop = new Shop { Name = "Hanout Atlas", OwnerPhone = "212600000001", ApiToken = "t" };
        _db.Shops.Add(_shop);
        _db.SaveChanges();
        _bot = new LedgerBot(_db, _wa, _clock, NullLogger<LedgerBot>.Instance);
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    private Task<BotReply> Say(string text) => _bot.ExecuteAsync(_shop, _parser.Parse(text));

    private decimal Balance(string name) =>
        _db.Entries.Where(e => e.Customer!.Name == name && e.DeletedAt == null).Select(e => e.Amount).AsEnumerable().Sum();

    [Fact]
    public async Task CreditCreatesCustomerAndOffersUndo()
    {
        var reply = await Say("zid 50 l mohamed khda zit o sukkar");
        Assert.Contains("50 درهم", reply.Text);
        Assert.Contains("زبون جديد", reply.Text);
        Assert.Contains("zit o sukkar", reply.Text);
        Assert.StartsWith(LedgerBot.UndoPrefix, Assert.Single(reply.Buttons!).Id);
        Assert.Equal(50m, Balance("Mohamed"));
        Assert.Equal("zit o sukkar", _db.Entries.Single().Note);
    }

    [Fact]
    public async Task CreditsAndPaymentsAcrossScripts()
    {
        await Say("زيد 120 درهم لمحمد");
        await Say("zid 30 l mohamed");
        var reply = await Say("mohamed khlles 100");
        Assert.Equal(50m, Balance("محمد"));
        Assert.Contains("50 درهم", reply.Text);
        Assert.Single(_db.Customers);
    }

    [Fact]
    public async Task PaymentForUnknownCustomerIsRefused()
    {
        var reply = await Say("karim khlles 100");
        Assert.Contains("ما لقيتش", reply.Text);
        Assert.Empty(_db.Entries);
    }

    [Fact]
    public async Task AmbiguousNameAsksToClarify()
    {
        _db.Customers.AddRange(
            new Customer { ShopId = _shop.Id, Name = "Mohamed Alaoui" },
            new Customer { ShopId = _shop.Id, Name = "Mohamed Bennani" });
        await _db.SaveChangesAsync();
        var reply = await Say("zid 50 l mohamed");
        Assert.Contains("Mohamed Alaoui", reply.Text);
        Assert.Contains("Mohamed Bennani", reply.Text);
        Assert.Empty(_db.Entries);
    }

    [Fact]
    public async Task BalanceAndList()
    {
        await Say("zid 200 l fatima");
        await Say("zid 75.5 l youssef");
        Assert.Contains("200 درهم", (await Say("ch7al 3la fatima")).Text);
        var list = await Say("chkoun li 3lih");
        Assert.True(list.Text.IndexOf("Fatima", StringComparison.Ordinal) < list.Text.IndexOf("Youssef", StringComparison.Ordinal));
        Assert.Contains("275,5 درهم", list.Text);
    }

    [Fact]
    public async Task UndoLastAndUndoButton()
    {
        await Say("zid 100 l hassan");
        var second = await Say("zid 40 l hassan");
        await Say("lghi");
        Assert.Equal(100m, Balance("Hassan"));

        var first = _db.Entries.OrderBy(e => e.Id).First();
        var reply = await _bot.HandleButtonAsync(_shop, LedgerBot.UndoPrefix + first.Id);
        Assert.Contains("تلغى", reply.Text);
        Assert.Equal(0m, Balance("Hassan"));
        Assert.Contains("ديجا", (await _bot.HandleButtonAsync(_shop, second.Buttons![0].Id)).Text);
    }

    [Fact]
    public async Task UndoIgnoresOldEntries()
    {
        await Say("zid 100 l hassan");
        _clock.Now = _clock.Now.AddDays(2);
        Assert.Contains("ما كاين", (await Say("lghi")).Text);
        Assert.Equal(100m, Balance("Hassan"));
    }

    [Fact]
    public async Task ReminderUsesTemplateAndCustomerPhone()
    {
        await Say("zid 80 l youssef");
        Assert.Contains("الرقم", (await Say("fakker youssef")).Text);

        var c = _db.Customers.Single();
        c.Phone = "06 61 22 33 44";
        await _db.SaveChangesAsync();
        var reply = await Say("fakker youssef");
        Assert.Contains("صيفطت", reply.Text);
        var (to, p) = Assert.Single(_wa.Templates);
        Assert.Equal("212661223344", to);
        Assert.Equal(["Youssef", "Hanout Atlas", "80 درهم"], p);
    }

    [Fact]
    public async Task UnknownAndHelp()
    {
        Assert.Contains("ما فهمتش", (await Say("salam")).Text);
        Assert.Contains("زيد 50", (await Say("help")).Text);
    }
}
