using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Kridi.Server.WhatsApp;

public class WhatsAppOptions
{
    /// <summary>Jeton choisi par vous, saisi aussi dans la configuration du webhook chez Meta.</summary>
    public string VerifyToken { get; set; } = "";

    /// <summary>« App secret » de l'application Meta : sert à vérifier la signature des webhooks.</summary>
    public string AppSecret { get; set; } = "";

    /// <summary>Jeton d'accès permanent (utilisateur système) de l'API WhatsApp Cloud.</summary>
    public string AccessToken { get; set; } = "";

    public string PhoneNumberId { get; set; } = "";
    public string GraphVersion { get; set; } = "v23.0";

    /// <summary>Modèle de message approuvé par Meta pour les rappels aux clients.</summary>
    public string ReminderTemplate { get; set; } = "kridi_reminder";

    public string ReminderLanguage { get; set; } = "ar";
}

public record ReplyButton(string Id, string Title);

public interface IWhatsAppClient
{
    Task SendTextAsync(string to, string text, CancellationToken ct = default);

    /// <summary>Message avec jusqu'à 3 boutons de réponse rapide.</summary>
    Task SendButtonsAsync(string to, string text, IReadOnlyList<ReplyButton> buttons, CancellationToken ct = default);

    /// <summary>
    /// Message modèle (template) : obligatoire pour écrire à un client qui n'a pas écrit
    /// au commerce depuis 24 h. Le client doit avoir accepté de recevoir ces messages.
    /// </summary>
    Task SendTemplateAsync(string to, IReadOnlyList<string> bodyParameters, CancellationToken ct = default);

    Task<(byte[] Data, string MimeType)> DownloadMediaAsync(string mediaId, CancellationToken ct = default);
}

/// <summary>Client de l'API WhatsApp Cloud (graph.facebook.com).</summary>
public class WhatsAppCloudClient(HttpClient http, IOptions<WhatsAppOptions> options) : IWhatsAppClient
{
    private readonly WhatsAppOptions _o = options.Value;

    private string Url(string path) => $"https://graph.facebook.com/{_o.GraphVersion}/{path}";

    private async Task PostAsync(object payload, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Url($"{_o.PhoneNumberId}/messages"))
        {
            Content = JsonContent.Create(payload),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _o.AccessToken);
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var body = await res.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"WhatsApp API {(int)res.StatusCode}: {body}");
        }
    }

    public Task SendTextAsync(string to, string text, CancellationToken ct = default) => PostAsync(new
    {
        messaging_product = "whatsapp",
        to,
        type = "text",
        text = new { body = text },
    }, ct);

    public Task SendButtonsAsync(string to, string text, IReadOnlyList<ReplyButton> buttons, CancellationToken ct = default) =>
        PostAsync(new
        {
            messaging_product = "whatsapp",
            to,
            type = "interactive",
            interactive = new
            {
                type = "button",
                body = new { text },
                action = new
                {
                    buttons = buttons.Take(3).Select(b => new { type = "reply", reply = new { id = b.Id, title = b.Title } }),
                },
            },
        }, ct);

    public Task SendTemplateAsync(string to, IReadOnlyList<string> bodyParameters, CancellationToken ct = default) =>
        PostAsync(new
        {
            messaging_product = "whatsapp",
            to,
            type = "template",
            template = new
            {
                name = _o.ReminderTemplate,
                language = new { code = _o.ReminderLanguage },
                components = new[]
                {
                    new { type = "body", parameters = bodyParameters.Select(p => new { type = "text", text = p }) },
                },
            },
        }, ct);

    public async Task<(byte[] Data, string MimeType)> DownloadMediaAsync(string mediaId, CancellationToken ct = default)
    {
        // 1. L'identifiant du média donne une URL temporaire ; 2. l'URL se télécharge avec le même jeton.
        using var metaReq = new HttpRequestMessage(HttpMethod.Get, Url(mediaId));
        metaReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _o.AccessToken);
        using var metaRes = await http.SendAsync(metaReq, ct);
        metaRes.EnsureSuccessStatusCode();
        using var meta = JsonDocument.Parse(await metaRes.Content.ReadAsStringAsync(ct));
        var url = meta.RootElement.GetProperty("url").GetString()!;
        var mime = meta.RootElement.TryGetProperty("mime_type", out var m) ? m.GetString() ?? "audio/ogg" : "audio/ogg";

        using var fileReq = new HttpRequestMessage(HttpMethod.Get, url);
        fileReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _o.AccessToken);
        using var fileRes = await http.SendAsync(fileReq, ct);
        fileRes.EnsureSuccessStatusCode();
        return (await fileRes.Content.ReadAsByteArrayAsync(ct), mime);
    }
}

public static class WebhookSignature
{
    /// <summary>Vérifie l'en-tête X-Hub-Signature-256 (HMAC-SHA256 du corps brut avec le secret de l'app).</summary>
    public static bool IsValid(byte[] body, string? header, string appSecret)
    {
        if (string.IsNullOrEmpty(appSecret) || header is null || !header.StartsWith("sha256=")) return false;
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body);
        byte[] given;
        try
        {
            given = Convert.FromHexString(header["sha256=".Length..]);
        }
        catch (FormatException)
        {
            return false;
        }
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    public static string Sign(byte[] body, string appSecret) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(appSecret), body));
}
