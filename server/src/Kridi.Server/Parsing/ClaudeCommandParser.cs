using System.Globalization;
using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;

namespace Kridi.Server.Parsing;

/// <summary>
/// Interprète avec Claude les messages que l'analyseur à règles ne comprend pas
/// (tournures libres, fautes de transcription, mélange darija / français).
/// La réponse est contrainte par un schéma JSON (structured outputs).
/// </summary>
public class ClaudeCommandParser(AnthropicClient client, ILogger<ClaudeCommandParser> logger) : ICommandParser
{
    public const string Model = "claude-opus-5-5";

    private const string SystemPrompt = """
        Tu interprètes les messages qu'un commerçant marocain envoie à son carnet de crédit (« kridi »).
        Les messages sont en darija, en écriture arabe ou latine (arabizi : 3 = ع, 7 = ح, 9 = ق),
        parfois mêlée de français, et peuvent venir d'une transcription vocale imparfaite.

        Actions possibles :
        - credit : le client prend à crédit (zid, kteb, sjel, khda, dda, زيد، كتب، خدا).
        - payment : le client rembourse (khlles, dfe3, rdd, jab, خلص، دفع، رد).
        - balance : combien doit un client (ch7al 3la, شحال على).
        - list : quels clients doivent de l'argent (chkoun li 3lih, شكون اللي عليه).
        - remind : envoyer un rappel au client (fakker, ذكر، فكر).
        - undo : annuler la dernière opération (lghi, الغي).
        - help : le commerçant demande comment utiliser le carnet.
        - unknown : rien de ce qui précède, ou information manquante impossible à deviner.

        Règles :
        - amount est en dirhams. Si le message parle de ryals (ريال), divise par 20 (100 ryal = 5 dirhams).
        - customer : reprends exactement le nom de la liste des clients connus quand il s'agit
          clairement de la même personne (même en autre écriture : « mohamed » = « محمد ») ;
          sinon recopie le nom tel qu'il est écrit. null si aucun client n'est nommé.
        - note : les articles pris ou la remarque (« zit o sukkar »), sinon null.
        - N'invente jamais un montant ni un nom absent du message.
        """;

    private static readonly Dictionary<string, JsonElement> Schema = new()
    {
        ["type"] = JsonSerializer.SerializeToElement("object"),
        ["properties"] = JsonSerializer.SerializeToElement(new
        {
            action = new
            {
                type = "string",
                @enum = new[] { "credit", "payment", "balance", "list", "remind", "undo", "help", "unknown" },
            },
            customer = new { type = new[] { "string", "null" } },
            amount = new { type = new[] { "number", "null" } },
            note = new { type = new[] { "string", "null" } },
        }),
        ["required"] = JsonSerializer.SerializeToElement(new[] { "action", "customer", "amount", "note" }),
        ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
    };

    public async Task<ParsedCommand> ParseAsync(string text, IReadOnlyList<string> knownCustomers, CancellationToken ct = default)
    {
        var customers = knownCustomers.Count == 0 ? "(aucun)" : string.Join("\n", knownCustomers.Select(c => "- " + c));
        try
        {
            var response = await client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = Model,
                MaxTokens = 1024,
                // Une refusal est reprise par un modèle de repli dans le même appel.
                Betas = ["server-side-fallback-2026-07-01"],
                Fallbacks = new Default(),
                OutputConfig = new BetaOutputConfig
                {
                    Effort = Effort.Low,
                    Format = new BetaJsonOutputFormat { Schema = Schema },
                },
                System = SystemPrompt,
                Messages =
                [
                    new BetaUserMessageParam
                    {
                        Content = $"Clients connus :\n{customers}\n\nMessage du commerçant :\n{text}",
                    },
                ],
            }, ct);

            if (response.StopReason == "refusal")
            {
                logger.LogWarning("Claude a refusé d'interpréter le message");
                return ParsedCommand.Unknown;
            }

            var json = string.Concat(response.Content.Select(b => b.TryPickText(out var t) ? t.Text : ""));
            return FromJson(json);
        }
        catch (AnthropicRateLimitException ex)
        {
            logger.LogWarning(ex, "Limite de débit Claude atteinte");
            return ParsedCommand.Unknown;
        }
        catch (AnthropicApiException ex)
        {
            logger.LogError(ex, "Erreur de l'API Claude");
            return ParsedCommand.Unknown;
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "Claude injoignable");
            return ParsedCommand.Unknown;
        }
    }

    /// <summary>Convertit la réponse JSON (conforme au schéma) en commande.</summary>
    public static ParsedCommand FromJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var kind = root.GetProperty("action").GetString() switch
            {
                "credit" => CommandKind.Credit,
                "payment" => CommandKind.Payment,
                "balance" => CommandKind.Balance,
                "list" => CommandKind.List,
                "remind" => CommandKind.Remind,
                "undo" => CommandKind.Undo,
                "help" => CommandKind.Help,
                _ => CommandKind.Unknown,
            };
            string? Str(string name) =>
                root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Trim() is { Length: > 0 } s
                    ? s
                    : null;
            decimal? amount = root.TryGetProperty("amount", out var a) && a.ValueKind == JsonValueKind.Number
                ? Math.Round(a.GetDecimal(), 2)
                : null;
            return new ParsedCommand(kind, Str("customer"), amount is > 0 ? amount : null, Str("note"));
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return ParsedCommand.Unknown;
        }
    }
}

/// <summary>
/// Règles d'abord (gratuit, instantané), Claude ensuite si la commande est incomplète
/// ou vise un client inconnu.
/// Sans clé API, seules les règles sont utilisées.
/// </summary>
public class CompositeCommandParser(DarijaRuleParser rules, ICommandParser? claude) : ICommandParser
{
    public async Task<ParsedCommand> ParseAsync(string text, IReadOnlyList<string> knownCustomers, CancellationToken ct = default)
    {
        var fromRules = rules.Parse(text);
        if (claude is null) return fromRules;
        // Les règles suffisent quand la commande est complète et vise un client connu.
        // Un nom inconnu peut être un nouveau client… ou un nom mal découpé : Claude tranche.
        var knownTarget = fromRules.Customer is null || NameMatcher.AnyMatch(knownCustomers, fromRules.Customer);
        if (fromRules.IsComplete && knownTarget) return fromRules;
        var fromClaude = await claude.ParseAsync(text, knownCustomers, ct);
        return fromClaude.Kind == CommandKind.Unknown ? fromRules : fromClaude;
    }
}

internal static class DecimalFormat
{
    /// <summary>« 1 250,5 » → « 1 250,50 ».</summary>
    public static string Dh(decimal v) => v.ToString("#,##0.##", CultureInfo.GetCultureInfo("fr-FR")).Replace(' ', ' ') + " درهم";
}
