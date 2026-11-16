using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Kridi.Server.Api;
using Kridi.Server.Speech;
using Kridi.Server.WhatsApp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kridi.Server.Tests;

public sealed class FakeTranscriber(string? text) : ITranscriber
{
    public Task<string?> TranscribeAsync(byte[] audio, string mimeType, CancellationToken ct = default) => Task.FromResult(text);
}

public sealed class KridiFactory : WebApplicationFactory<Program>
{
    public const string Secret = "test-app-secret";
    public const string AdminKey = "admin-key";
    public readonly FakeWhatsApp WhatsApp = new();
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"kridi-test-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Kridi", $"Data Source={_db}");
        builder.UseSetting("WhatsApp:AppSecret", Secret);
        builder.UseSetting("WhatsApp:VerifyToken", "verify-me");
        builder.UseSetting("Admin:Key", AdminKey);
        builder.UseSetting("Anthropic:Enabled", "false"); // tests sans appel réseau à Claude
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<IWhatsAppClient>();
            s.AddSingleton<IWhatsAppClient>(WhatsApp);
            s.RemoveAll<ITranscriber>();
            s.AddSingleton<ITranscriber>(new FakeTranscriber("زيد 60 درهم لخديجة"));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { File.Delete(_db); } catch (IOException) { }
    }
}

public class WebhookTests(KridiFactory factory) : IClassFixture<KridiFactory>
{
    private const string Owner = "212600000099";

    private static string TextPayload(string id, string from, string body) => $$$"""
        {"object":"whatsapp_business_account","entry":[{"id":"1","changes":[{"field":"messages","value":{
          "messaging_product":"whatsapp","metadata":{"phone_number_id":"123"},
          "messages":[{"from":"{{{from}}}","id":"{{{id}}}","timestamp":"1","type":"text","text":{"body":"{{{body}}}"}}]}}]}]}
        """;

    private static string AudioPayload(string id, string from) => $$$"""
        {"entry":[{"changes":[{"value":{"messages":[{"from":"{{{from}}}","id":"{{{id}}}","type":"audio",
          "audio":{"id":"media-1","mime_type":"audio/ogg; codecs=opus","voice":true}}]}}]}]}
        """;

    private async Task<HttpResponseMessage> PostSigned(HttpClient client, string json, string? secret = KridiFactory.Secret)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (secret != null) content.Headers.Add("X-Hub-Signature-256", WebhookSignature.Sign(body, secret));
        return await client.PostAsync("/webhooks/whatsapp", content);
    }

    private async Task<string> CreateShop(HttpClient client, string phone)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/shops")
        {
            Content = JsonContent.Create(new CreateShopRequest("Hanout Test", phone)),
        };
        req.Headers.Add("X-Admin-Key", KridiFactory.AdminKey);
        var res = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return (await res.Content.ReadFromJsonAsync<CreateShopResponse>())!.ApiToken;
    }

    private async Task<(string To, string Text, IReadOnlyList<ReplyButton>? Buttons)> WaitForReply(string to, int index)
    {
        for (var i = 0; i < 100; i++)
        {
            lock (factory.WhatsApp.Sent)
            {
                var mine = factory.WhatsApp.Sent.Where(s => s.To == to).ToList();
                if (mine.Count > index) return mine[index];
            }
            await Task.Delay(50);
        }
        throw new TimeoutException("Pas de réponse du bot");
    }

    [Fact]
    public async Task VerificationHandshake()
    {
        var client = factory.CreateClient();
        Assert.Equal("42", await client.GetStringAsync("/webhooks/whatsapp?hub.mode=subscribe&hub.verify_token=verify-me&hub.challenge=42"));
        var bad = await client.GetAsync("/webhooks/whatsapp?hub.mode=subscribe&hub.verify_token=nope&hub.challenge=42");
        Assert.Equal(HttpStatusCode.Forbidden, bad.StatusCode);
    }

    [Fact]
    public async Task RejectsUnsignedOrWronglySignedPayloads()
    {
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostSigned(client, TextPayload("x1", Owner, "zid 5 l a"), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostSigned(client, TextPayload("x2", Owner, "zid 5 l a"), "wrong")).StatusCode);
    }

    [Fact]
    public async Task TextAndVoiceMessagesUpdateTheLedgerSeenByTheApp()
    {
        var client = factory.CreateClient();
        var token = await CreateShop(client, "0600000099");

        Assert.Equal(HttpStatusCode.OK, (await PostSigned(client, TextPayload("m1", Owner, "zid 50 l mohamed khda zit"))).StatusCode);
        var reply = await WaitForReply(Owner, 0);
        Assert.Contains("50 درهم", reply.Text);
        Assert.NotNull(reply.Buttons);

        // Même message livré deux fois : traité une seule fois.
        await PostSigned(client, TextPayload("m1", Owner, "zid 50 l mohamed khda zit"));

        await PostSigned(client, AudioPayload("m2", Owner));
        var voice = await WaitForReply(Owner, 1);
        Assert.Contains("سمعت", voice.Text);
        Assert.Contains("60 درهم", voice.Text);

        var api = factory.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var sync = await api.GetFromJsonAsync<SyncResponse>("/api/sync");
        Assert.Equal(["Mohamed", "خديجة"], sync!.Customers.Select(c => c.Name).Order());
        Assert.Equal(2, sync.Entries.Count);
        Assert.All(sync.Entries, e => Assert.Equal("WhatsApp", e.Source));
        Assert.Equal(50m, sync.Customers.Single(c => c.Name == "Mohamed").Balance);
        Assert.All(sync.Entries, e => Assert.Equal(DateTimeKind.Utc, e.CreatedAt.Kind));

        // Rien de nouveau depuis la dernière synchronisation.
        var again = await api.GetFromJsonAsync<SyncResponse>($"/api/sync?since={sync.ServerTime:O}");
        Assert.Empty(again!.Entries);
    }

    [Fact]
    public async Task UnregisteredNumberGetsAHint()
    {
        var client = factory.CreateClient();
        await PostSigned(client, TextPayload("u1", "212699999999", "zid 50 l mohamed"));
        Assert.Contains("ما مسجلش", (await WaitForReply("212699999999", 0)).Text);
    }

    [Fact]
    public async Task AppApiRequiresTokenAndManagesEntries()
    {
        var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/customers")).StatusCode);

        var token = await CreateShop(client, "0600000088");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var created = await (await client.PostAsJsonAsync("/api/customers", new SaveCustomerRequest("Aicha", "0661000000")))
            .Content.ReadFromJsonAsync<CustomerDto>();
        var entry = await (await client.PostAsJsonAsync($"/api/customers/{created!.Id}/entries", new AddEntryRequest(90, "khobz")))
            .Content.ReadFromJsonAsync<EntryDto>();
        await client.PostAsJsonAsync($"/api/customers/{created.Id}/entries", new AddEntryRequest(-40, null));

        var list = await client.GetFromJsonAsync<List<CustomerDto>>("/api/customers");
        Assert.Equal(50m, Assert.Single(list!).Balance);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/entries/{entry!.Id}")).StatusCode);
        Assert.Equal(-40m, (await client.GetFromJsonAsync<List<CustomerDto>>("/api/customers"))!.Single().Balance);

        // Un autre commerce ne voit pas ces données.
        var other = factory.CreateClient();
        other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await CreateShop(other, "0600000077"));
        Assert.Empty((await other.GetFromJsonAsync<List<CustomerDto>>("/api/customers"))!);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/entries/{entry.Id}")).StatusCode);
    }
}
