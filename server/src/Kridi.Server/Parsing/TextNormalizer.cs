using System.Globalization;
using System.Text;

namespace Kridi.Server.Parsing;

/// <summary>
/// Normalisation du texte darija : écriture arabe ou latine (« arabizi »),
/// chiffres arabes-indiens, diacritiques, variantes de lettres.
/// </summary>
public static class TextNormalizer
{
    /// <summary>Remplace les chiffres arabes-indiens (٠-٩) et persans (۰-۹) par 0-9.</summary>
    public static string AsciiDigits(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is >= '٠' and <= '٩') sb.Append((char)('0' + (c - '٠')));
            else if (c is >= '۰' and <= '۹') sb.Append((char)('0' + (c - '۰')));
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Minuscules, chiffres ASCII, sans diacritiques ni tatwil, lettres arabes unifiées.</summary>
    public static string Normalize(string s)
    {
        s = AsciiDigits(s).ToLowerInvariant();
        var sb = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormD))
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat == UnicodeCategory.NonSpacingMark) continue; // accents latins et harakat
            if (c == 'ـ') continue; // tatwil
            sb.Append(c switch
            {
                'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
                'ى' => 'ي',
                'ؤ' => 'و',
                'ئ' => 'ي',
                '،' or '؛' or '؟' => ' ',
                _ => c,
            });
        }
        var collapsed = string.Join(' ', sb.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Normalize(NormalizationForm.FormC);
    }

    private static readonly HashSet<string> Titles =
    [
        "si", "sidi", "lalla", "lala", "l7aj", "l7aja", "hajj", "haj", "hajja", "mol", "moul", "mme", "mr",
        "سي", "السي", "سيدي", "لالة", "لالا", "الحاج", "الحاجة", "حاج", "مول",
    ];

    /// <summary>
    /// Squelette consonantique commun aux deux écritures, pour comparer les noms :
    /// « Mohamed », « mo7amed » et « محمد » donnent tous « mhmd ».
    /// </summary>
    public static string Skeleton(string name)
    {
        var words = Normalize(name).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !Titles.Contains(w));
        return string.Concat(words.Select(WordSkeleton));
    }

    /// <summary>Squelettes de chaque mot d'un nom (sans les titres).</summary>
    public static IReadOnlyList<string> WordSkeletons(string name) =>
        Normalize(name).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(w => !Titles.Contains(w)).Select(WordSkeleton).Where(w => w.Length > 0).ToList();

    private static string WordSkeleton(string w)
    {
        if (w.Any(IsArabic)) return Collapse(ArabicSkeleton(w));
        return Collapse(LatinSkeleton(w));
    }

    private static bool IsArabic(char c) => c is >= '؀' and <= 'ۿ';

    private static string ArabicSkeleton(string w)
    {
        // Article « ال » en début de mot (Alaoui = العلوي).
        if (w.StartsWith("ال") && w.Length > 3) w = w[2..];
        var sb = new StringBuilder();
        for (var i = 0; i < w.Length; i++)
        {
            var c = w[i];
            var last = i == w.Length - 1;
            sb.Append(c switch
            {
                'ب' => "b", 'ت' or 'ط' or 'ث' => "t", 'ج' => "j", 'ح' or 'ه' when !last => "h",
                'خ' => "k", 'د' or 'ذ' or 'ض' or 'ظ' => "d", 'ر' => "r", 'ز' => "z", 'س' or 'ص' => "s",
                'ش' => "c", 'غ' => "g", 'ف' => "f", 'ق' or 'ك' => "k", 'ل' => "l", 'م' => "m", 'ن' => "n",
                'ڭ' or 'گ' => "g", 'پ' => "b", 'ڤ' => "f",
                _ => "", // voyelles longues (ا و ي), ع, ء, ة et ه final
            });
        }
        return sb.ToString();
    }

    private static string LatinSkeleton(string w)
    {
        if (w.StartsWith("el") && w.Length > 4) w = w[2..]; // el-alaoui
        else if (w.StartsWith("al") && w.Length > 4 && !"aeiou".Contains(w[2])) w = w[2..];
        w = w.Replace("ch", "c").Replace("sh", "c").Replace("kh", "k").Replace("gh", "g").Replace("dj", "j")
             .Replace("ph", "f").Replace("th", "t").Replace("ou", "").Replace("q", "k").Replace("x", "c")
             .Replace("7", "h").Replace("9", "k").Replace("5", "k").Replace("8", "h");
        var sb = new StringBuilder();
        for (var i = 0; i < w.Length; i++)
        {
            var c = w[i];
            if ("aeiouyw32-'".Contains(c)) continue;
            // « h » muet en fin de mot après voyelle (Fatimah, Aicha → pas de h).
            if (c == 'h' && i == w.Length - 1 && i > 0 && "aeiou".Contains(w[i - 1])) continue;
            if (char.IsLetter(c)) sb.Append(c);
        }
        return sb.ToString();
    }

    private static string Collapse(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
            if (sb.Length == 0 || sb[^1] != c) sb.Append(c);
        return sb.ToString();
    }

    public static int Levenshtein(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        for (var j = 1; j <= b.Length; j++)
            d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }
}
