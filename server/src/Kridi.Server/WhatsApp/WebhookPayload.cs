using System.Text.Json;

namespace Kridi.Server.WhatsApp;

public enum IncomingKind { Text, Audio, ButtonReply }

/// <summary>Message entrant utile, extrait de la charge du webhook WhatsApp.</summary>
public record IncomingMessage(string Id, string From, IncomingKind Kind, string Content);

public static class WebhookPayload
{
    /// <summary>
    /// Extrait les messages d'une notification WhatsApp Cloud. Les accusés de lecture
    /// (« statuses ») et les types non gérés (images, localisation...) sont ignorés.
    /// </summary>
    public static List<IncomingMessage> ParseMessages(JsonElement root)
    {
        var result = new List<IncomingMessage>();
        if (!root.TryGetProperty("entry", out var entries)) return result;
        foreach (var entry in entries.EnumerateArray())
        {
            if (!entry.TryGetProperty("changes", out var changes)) continue;
            foreach (var change in changes.EnumerateArray())
            {
                if (!change.TryGetProperty("value", out var value) || !value.TryGetProperty("messages", out var messages)) continue;
                foreach (var m in messages.EnumerateArray())
                {
                    var id = m.GetProperty("id").GetString() ?? "";
                    var from = m.GetProperty("from").GetString() ?? "";
                    var type = m.GetProperty("type").GetString();
                    IncomingMessage? msg = type switch
                    {
                        "text" => new(id, from, IncomingKind.Text, m.GetProperty("text").GetProperty("body").GetString() ?? ""),
                        "audio" => new(id, from, IncomingKind.Audio, m.GetProperty("audio").GetProperty("id").GetString() ?? ""),
                        "interactive" when m.GetProperty("interactive").TryGetProperty("button_reply", out var br) =>
                            new(id, from, IncomingKind.ButtonReply, br.GetProperty("id").GetString() ?? ""),
                        "button" => new(id, from, IncomingKind.ButtonReply, m.GetProperty("button").GetProperty("payload").GetString() ?? ""),
                        _ => null,
                    };
                    if (msg != null) result.Add(msg);
                }
            }
        }
        return result;
    }
}
