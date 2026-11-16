using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Kridi.Server.Speech;

public interface ITranscriber
{
    /// <returns>Le texte reconnu, ou null si rien n'a été compris.</returns>
    Task<string?> TranscribeAsync(byte[] audio, string mimeType, CancellationToken ct = default);
}

public class SpeechOptions
{
    /// <summary>Région de la ressource Azure AI Speech (ex. « westeurope »).</summary>
    public string Region { get; set; } = "";

    public string Key { get; set; } = "";

    /// <summary>Arabe marocain.</summary>
    public string Language { get; set; } = "ar-MA";

    public bool Enabled => !string.IsNullOrEmpty(Region) && !string.IsNullOrEmpty(Key);
}

/// <summary>
/// Reconnaissance vocale Azure AI Speech (API REST pour audio court, jusqu'à 60 s),
/// qui prend en charge l'arabe marocain (ar-MA) et le format OGG/Opus des vocaux WhatsApp.
/// </summary>
public class AzureSpeechTranscriber(HttpClient http, IOptions<SpeechOptions> options, ILogger<AzureSpeechTranscriber> logger)
    : ITranscriber
{
    private readonly SpeechOptions _o = options.Value;

    public async Task<string?> TranscribeAsync(byte[] audio, string mimeType, CancellationToken ct = default)
    {
        var url = $"https://{_o.Region}.stt.speech.microsoft.com/speech/recognition/conversation/cognitiveservices/v1" +
                  $"?language={_o.Language}&format=simple";
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(audio) };
        req.Headers.Add("Ocp-Apim-Subscription-Key", _o.Key);
        // Les vocaux WhatsApp sont en OGG/Opus.
        req.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(
            mimeType.StartsWith("audio/ogg") ? "audio/ogg; codecs=opus" : mimeType);

        using var res = await http.SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            logger.LogError("Azure Speech {Status}: {Body}", (int)res.StatusCode, body);
            return null;
        }
        using var doc = JsonDocument.Parse(body);
        var status = doc.RootElement.GetProperty("RecognitionStatus").GetString();
        return status == "Success" ? doc.RootElement.GetProperty("DisplayText").GetString() : null;
    }
}

/// <summary>Utilisé quand la reconnaissance vocale n'est pas configurée.</summary>
public class DisabledTranscriber : ITranscriber
{
    public Task<string?> TranscribeAsync(byte[] audio, string mimeType, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);
}
