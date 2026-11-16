using Kridi.Server.Domain;

namespace Kridi.Server.Parsing;

/// <summary>
/// Retrouve un client à partir d'un nom dit ou tapé, quelle que soit l'écriture :
/// « si mohamed » trouve « محمد العلوي ».
/// </summary>
public static class NameMatcher
{
    /// <summary>Variante sur une simple liste de noms.</summary>
    public static bool AnyMatch(IEnumerable<string> names, string query) =>
        Find(names.Select(n => new Customer { Name = n }), query).Count > 0;

    public static List<Customer> Find(IEnumerable<Customer> customers, string query)
    {
        var q = TextNormalizer.Skeleton(query);
        var qWords = TextNormalizer.WordSkeletons(query);
        if (q.Length == 0) return [];

        var scored = new List<(Customer c, int score)>();
        foreach (var c in customers)
        {
            var full = TextNormalizer.Skeleton(c.Name);
            var words = TextNormalizer.WordSkeletons(c.Name);
            int score;
            if (full == q) score = 100;
            else if (qWords.Count > 0 && qWords.All(w => words.Contains(w))) score = 80; // « mohamed » ⊂ « mohamed alaoui »
            else if (q.Length >= 4 && TextNormalizer.Levenshtein(full, q) <= 1) score = 60;
            else if (qWords.Count > 0 && qWords.All(w => w.Length >= 4 && words.Any(x => TextNormalizer.Levenshtein(x, w) <= 1))) score = 50;
            else continue;
            scored.Add((c, score));
        }
        if (scored.Count == 0) return [];
        var best = scored.Max(s => s.score);
        return scored.Where(s => s.score == best).Select(s => s.c).ToList();
    }
}
