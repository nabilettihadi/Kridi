using System.Globalization;
using System.Text.RegularExpressions;

namespace Kridi.Server.Parsing;

/// <summary>
/// Analyseur à règles pour les tournures les plus courantes, en écriture arabe
/// et en arabizi. Gratuit, instantané et déterministe ; quand il ne reconnaît pas
/// une phrase, il renvoie une commande incomplète et l'on se rabat sur Claude.
/// </summary>
public partial class DarijaRuleParser
{
    private static readonly string[] UndoWords = ["lghi", "lghiha", "annuler", "annule", "mse7", "mseh", "الغي", "لغي", "امسح", "مسح", "سمح"];
    private static readonly string[] HelpWords = ["aide", "help", "3awni", "kifach", "عاوني", "كيفاش", "مساعدة"];
    private static readonly string[] ListWords = ["chkoun", "chkon", "chkun", "liste", "lista", "kolchi", "kulchi", "شكون", "ليستة", "لائحة", "اللائحة", "كلشي"];
    private static readonly string[] BalanceWords = ["ch7al", "chhal", "ch7al", "chal", "kam", "شحال", "قداش", "كم"];
    private static readonly string[] RemindWords = ["fakker", "fakkar", "fker", "fakro", "rappel", "dakker", "tdkir", "tadkir", "فكر", "فكرو", "ذكر", "ذكرو", "تذكير", "دكر"];
    private static readonly string[] PaymentWords = ["khlles", "khless", "khles", "khalas", "khallas", "khelles", "dfe3", "dfa3", "rdd", "radd", "jab", "خلص", "خلصات", "دفع", "رد", "جاب"];
    private static readonly string[] CreditWords = ["zid", "zidou", "kteb", "kteb", "ktb", "sjel", "sajjel", "sejjel", "kridi", "credit", "crédit", "khda", "khdat", "dda", "ddat", "زيد", "كتب", "سجل", "كريدي", "خدا", "خدات", "دا", "دات"];

    /// <summary>Mots qui introduisent ce que le client a pris (devient la note).</summary>
    private static readonly string[] ItemMarkers = ["khda", "khdat", "dda", "ddat", "f", "dyal", "خدا", "خدات", "دا", "دات", "ف", "ديال"];

    /// <summary>Prépositions avant le nom du client.</summary>
    private static readonly string[] Prepositions = ["l", "li", "3la", "ela", "la", "men", "mn", "ل", "على", "لي", "من"];

    private static readonly string[] Currency = ["dh", "dhs", "drh", "dirham", "dirhams", "derham", "drahem", "drham", "mad", "درهم", "دراهم", "د"];
    private static readonly string[] Ryal = ["ryal", "rial", "riyal", "ريال", "ريالات"];

    /// <summary>Mots outils ignorés quand on cherche le nom.</summary>
    private static readonly string[] Fillers = ["3lih", "3liha", "ba9i", "baki", "b", "bach", "o", "w", "rah", "واش", "باقي", "عليه", "عليها", "راه", "و", "ب", "li", "lli", "اللي", "لي", "send", "sifet", "صيفط", "ya3ni", "ra", "يعني", "را"];

    /// <summary>Listes normalisées comme le texte (« على » devient « علي », etc.).</summary>
    private static HashSet<string> Set(params string[][] lists) =>
        lists.SelectMany(l => l).Select(TextNormalizer.Normalize).ToHashSet();

    private static readonly HashSet<string> Undo = Set(UndoWords), HelpSet = Set(HelpWords), ListSet = Set(ListWords),
        BalanceSet = Set(BalanceWords), RemindSet = Set(RemindWords), PaymentSet = Set(PaymentWords), CreditSet = Set(CreditWords),
        Items = Set(ItemMarkers), Preps = Set(Prepositions), CurrencySet = Set(Currency), RyalSet = Set(Ryal),
        AllKeywords = Set(UndoWords, HelpWords, ListWords, BalanceWords, RemindWords, PaymentWords, CreditWords, Currency, Ryal, Fillers);

    [GeneratedRegex(@"(?<!\d)[.](?!\d)|[:!?؟,،](?!\d)")]
    private static partial Regex PunctuationRegex();

    [GeneratedRegex(@"^\d+(?:[.,]\d{1,2})?$")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"^(\d+(?:[.,]\d{1,2})?)(dh|dhs|drh|درهم|ryal|ريال)$")]
    private static partial Regex NumberWithUnitRegex();

    public ParsedCommand Parse(string text)
    {
        // Les points et virgules entre chiffres (35.5, 35,5) sont conservés.
        var tokens = PunctuationRegex().Replace(TextNormalizer.Normalize(text), " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .ToList();
        if (tokens.Count == 0) return ParsedCommand.Unknown;

        bool Has(HashSet<string> words) => tokens.Any(words.Contains);
        // Variantes orthographiques de « khlles » (khless, khlless, khelless...).
        bool HasPayment() => Has(PaymentSet) || tokens.Any(t => t.StartsWith("khl") || t.StartsWith("khel") || t.StartsWith("خلص"));

        if (tokens.Count <= 3 && Has(Undo)) return new(CommandKind.Undo);
        if (tokens.Count <= 2 && Has(HelpSet)) return new(CommandKind.Help);

        var (amount, amountIndexes) = ExtractAmount(tokens);

        CommandKind kind;
        if (Has(RemindSet)) kind = CommandKind.Remind;
        else if (HasPayment()) kind = CommandKind.Payment;
        else if (Has(CreditSet)) kind = CommandKind.Credit;
        else if (Has(BalanceSet)) kind = CommandKind.Balance;
        else if (Has(ListSet)) kind = CommandKind.List;
        else return ParsedCommand.Unknown;

        if (kind == CommandKind.List) return new(CommandKind.List);

        var (customer, note) = ExtractCustomerAndNote(tokens, amountIndexes);
        return new ParsedCommand(kind, customer, kind is CommandKind.Credit or CommandKind.Payment ? amount : null, note);
    }

    private static (decimal? amount, HashSet<int> indexes) ExtractAmount(List<string> tokens)
    {
        for (var i = 0; i < tokens.Count; i++)
        {
            string number;
            string? unit = null;
            var used = new HashSet<int> { i };
            var m = NumberWithUnitRegex().Match(tokens[i]);
            if (m.Success)
            {
                number = m.Groups[1].Value;
                unit = m.Groups[2].Value;
            }
            else if (NumberRegex().IsMatch(tokens[i]))
            {
                number = tokens[i];
                if (i + 1 < tokens.Count && (CurrencySet.Contains(tokens[i + 1]) || RyalSet.Contains(tokens[i + 1])))
                {
                    unit = tokens[i + 1];
                    used.Add(i + 1);
                }
            }
            else continue;

            var value = decimal.Parse(number.Replace(',', '.'), CultureInfo.InvariantCulture);
            // Au Maroc on compte souvent en ryals : 20 ryals = 1 dirham.
            if (unit != null && RyalSet.Contains(unit)) value = Math.Round(value / 20m, 2);
            return (value, used);
        }
        return (null, []);
    }

    private static (string? customer, string? note) ExtractCustomerAndNote(List<string> tokens, HashSet<int> skip)
    {
        bool IsKeyword(string t) => AllKeywords.Contains(t) || t.StartsWith("khl") || t.StartsWith("khel") || t.StartsWith("خلص");

        // La note commence au premier marqueur d'articles après le nom (« khda zit o sukkar »).
        var nameTokens = new List<string>();
        string? note = null;
        var started = false;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (skip.Contains(i)) continue;
            var t = tokens[i];

            if (started && Items.Contains(t))
            {
                var rest = tokens.Skip(i + 1).Where((_, j) => !skip.Contains(i + 1 + j)).ToList();
                if (rest.Count > 0) note = string.Join(' ', rest);
                break;
            }
            if (Preps.Contains(t))
            {
                if (started) break; // deuxième préposition : fin du nom
                started = true;
                continue;
            }
            // Préposition arabe collée : « لمحمد ».
            if (!started && nameTokens.Count == 0 && t.Length > 3 && t[0] == 'ل' && !t.StartsWith("لال"))
            {
                started = true;
                nameTokens.Add(t[1..]);
                continue;
            }
            if (IsKeyword(t))
            {
                if (nameTokens.Count > 0 && started) break;
                continue;
            }
            started = true;
            nameTokens.Add(t);
        }

        return (nameTokens.Count > 0 ? string.Join(' ', nameTokens) : null, note);
    }
}
