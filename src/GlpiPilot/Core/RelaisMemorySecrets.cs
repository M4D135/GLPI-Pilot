using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>What the memory never keeps: passwords, tokens, keys, payment and social security numbers. A rule that is wrong costs a sentence
/// to word differently.</summary>
internal static class RelaisMemorySecrets
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled;
    private const string Password = @"(?:mots?\s+de\s+passe|mdp|password|passwd|pwd)";
    private const string Word = "(?:" + Password + @"|passphrase|phrase\s+(?:secr[èe]te|de\s+passe)"
        + @"|codes?\s+(?:pin|puk|wi-?fi|secrets?|confidentiels?|d['’]acc[èe]s|de\s+d[ée]verrouillage|de\s+(?:la\s+)?porte|(?:de\s+l['’])?alarme)|digicode"
        + @"|cl[ée]s?\s+(?:wi-?fi|wpa\d?|api|secr(?:ète|ete)s?|priv[ée]es?|de\s+s[ée]curit[ée]|de\s+chiffrement|de\s+r[ée]cup[ée]ration|de\s+licence|produit)"
        + @"|api[\s_-]?keys?|client[\s_-]?secret|(?:access|refresh)[\s_-]?token|token|jeton|secret|pin)";

    private static readonly (Regex Form, string Name)[] Forms =
    [
        (new(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----|PuTTY-User-Key-File", Options), "une clé privée"),
        (new(@"(?<!\d)\d{6}(?:[\s.-]{0,3}\d{6}){7}(?!\d)", Options), "une clé de récupération BitLocker"),
        (new(@"\b(?:gh[pousr]_[a-z0-9]{20,}|github_pat_\w{20,}|glpat-[\w-]{16,}|xox[abeoprs]-[\w-]{10,}|sk-[\w-]{20,}|A[KS]IA[0-9A-Z]{16}|AIza[\w-]{30,}|ya29\.[\w-]{20,}|hf_[a-z0-9]{20,}|npm_[a-z0-9]{20,}|eyJ[\w-]{8,}\.[\w-]{8,}(?:\.[\w-]*)?)", Options), "un jeton d’accès"),
        (new(@"\b(?:bearer|basic)\s+(?=\S*\d)[\w.~+/-]{16,}=*", Options), "un jeton d’accès"),
        (new(@"\b(?:AccountKey|SharedAccessKey|SharedAccessSignature)\s*=\s*\S{8,}|[?&]sig=[\w%]{16,}", Options), "une clé d’accès"),
        (new(@"\b[a-z][a-z0-9+.-]*://[^\s/:@]+:[^\s/@]+@", Options), "un mot de passe dans une adresse"),
        (new(@"(?<![\w-])[a-z0-9]{5}(?:-[a-z0-9]{5}){4}(?![\w-])", Options), "une clé de produit"),
        (new(@"\bnet\s+use\b[^\n]*\s/user:\S+\s+(?!/)\S{4,}", Options), "un mot de passe dans une commande")
    ];
    // « mot de passe du wifi : X », « mdp = X », « le code PIN est X », « password "X" ». What stands between the word and the sign is short.
    private static readonly Regex Stated = new(@"(?<![\p{L}\d])" + Word + @"(?![\p{L}\d])[^.!?\n:=]{0,60}?\s*(?<sign>:|=|->|→|\best\b|\bc['’]est\b|\bvaut\b|\bsera\b|\breste\b)\s*"
        + @"(?<value>[«""“'‘`][^»""”'’`\n]{1,80}[»""”'’`]|[^\s«»""“”]+)\s*(?<next>\S?)", Options);
    private static readonly Regex Quoted = new(@"(?<![\p{L}\d])" + Password + @"\s+[«""“`]\s*(?<value>[^\s»""”`]{4,})\s*[»""”`]", Options);
    private static readonly Regex Beside = new(@"(?<![\p{L}\d])" + Password + @"\s+(?<value>[^\s«»""“”]{6,})", Options);
    // A product, a version or a name is no password, nor is what qualifies one: « le mot de passe est expiré ».
    private static readonly Regex Name = new(@"^(?:windows|win|office|o|m|sql|server|serveur|android|ios|exchange|sharepoint|glpi|sap|vpn|wpa|wifi)[-\s]?\d{1,4}(?:r\d)?$", Options);
    private static readonly Regex Plain = new(@"^(?:voir|demander|aucune?|inconnue?s?|non|oui|nul(?:le)?|longue?|long|courte?|court|faux|fausse|vide|bon(?:ne)?|mauvais(?:e)?|pas|plus|celui|celle|dans|sur|par|pour|avec|chez|lus?|sus?|vus?|tenue?|requise?|requis|incluse?|inclus|mise?|mis|diff[ée]rente?|ici|trop|toujours|souvent|jamais|personnel(?:le)?|unique|m[êe]me|identique|valide|administrateur|responsable|service|[ée]quipe|windows|session|perdue?|perdu|refuse|incorrecte?|correcte?|correct|demande)$", Options);
    private static readonly Regex Qualifies = new(@"(?:[ée]e?s?|able|ible|aire|oire|ique|ante?|ente?|euse|eux|ive|if)$", Options);
    private static readonly Regex Accented = new(@"(?:ée?s?|able|aire|oire)$", Options);
    private static readonly Regex Card = new(@"(?<![\d.,])[2-6]\d{3}(?:[ -]?\d){9,15}(?![\d.,]?\d)", Options);
    private static readonly Regex Iban = new(@"\b[A-Z]{2}\d{2}(?:[ ]?[A-Z0-9]){11,30}\b", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex Social = new(@"(?<!\d)[12][ ]?\d{2}[ ]?\d{2}[ ]?(?:\d{2}|2[AB])[ ]?\d{3}[ ]?\d{3}[ ]?\d{2}(?!\d)", Options);
    private static readonly Regex Token = new(@"[A-Za-z0-9+_=-]{28,}", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex Identifier = new(@"^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$", Options);

    /// <summary>What a text seems to hold that must not be kept, as it is said to the person; null when nothing does.</summary>
    internal static string? Found(string text)
    {
        if (text.Length == 0) return null;
        // Forms that look alike are one, and invisible characters hide nothing.
        var read = new string(text.Normalize(NormalizationForm.FormKC).Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.Format).ToArray());
        foreach (var (form, name) in Forms) if (form.IsMatch(read)) return name;
        const string password = "un mot de passe ou un code secret";
        foreach (Match stated in Stated.Matches(read))
            if (IsSecret(stated.Groups["value"].Value, stated.Groups["sign"].Value, stated.Groups["next"].Value)) return password;
        if (Quoted.IsMatch(read)) return password;
        foreach (Match beside in Beside.Matches(read))
            if (Bare(beside.Groups["value"].Value) is var value && !Name.IsMatch(value) && Kinds(value) >= 3) return password;
        foreach (Match card in Card.Matches(read)) if (IsCard(card.Value)) return "un numéro de carte bancaire";
        foreach (Match iban in Iban.Matches(read)) if (IsIban(iban.Value)) return "un numéro de compte bancaire";
        foreach (Match social in Social.Matches(read)) if (IsSocial(social.Value)) return "un numéro de sécurité sociale";
        foreach (Match token in Token.Matches(read)) if (IsToken(token.Value)) return "un jeton ou une clé";
        return null;
    }

    private static bool IsSecret(string raw, string sign, string next)
    {
        var value = Bare(raw);
        if (value.Length < 3 || Name.IsMatch(value)) return false;
        if (raw.Length > 2 && "«\"“'‘`".Contains(raw[0])) return !value.Contains(' ') || value.Any(char.IsDigit);
        if (value.All(char.IsAsciiDigit)) return value.Length >= 4;
        if (Kinds(value) >= 2 && value.Any(ch => char.IsDigit(ch) || Sign(ch))) return true;
        var stated = sign is ":" or "=" or "->" or "→";
        if (stated && value.Any(char.IsLower) && value.Skip(1).Any(char.IsUpper)) return true;
        // A plain word that ends the sentence and does not qualify the password: « mdp : soleil ».
        return value.Length >= 4 && next is "" or "." or ";" or ")" && (stated || sign.StartsWith("c", StringComparison.OrdinalIgnoreCase) || sign.Equals("est", StringComparison.OrdinalIgnoreCase)) 
            && !Plain.IsMatch(value) && !(stated ? Accented : Qualifies).IsMatch(value);
    }

    private static string Bare(string value) => value.Trim('«', '»', '"', '“', '”', '\'', '‘', '’', '`', ' ', ' ', '.', ',', ';', '!', '?', ')', '(');
    private static bool Sign(char ch) => !char.IsLetterOrDigit(ch) && ch is not ('-' or '’' or '\'' or '.' or '/' or ',' or '(' or ')');
    // How many kinds of characters: small letters, capitals, digits, signs.
    private static int Kinds(string value) => (value.Any(char.IsLower) ? 1 : 0) + (value.Any(char.IsUpper) ? 1 : 0) + (value.Any(char.IsDigit) ? 1 : 0) + (value.Any(Sign) ? 1 : 0);
    private static bool IsToken(string value)
    {
        if (Identifier.IsMatch(value) || !value.Any(char.IsAsciiDigit)) return false;
        if (value.Length >= 32 && value.All(char.IsAsciiHexDigit)) return true;
        var entropy = value.GroupBy(ch => ch).Sum(g => -(double)g.Count() / value.Length * Math.Log2((double)g.Count() / value.Length));
        return value.Any(char.IsAsciiLetterLower) && value.Any(char.IsAsciiLetterUpper) && entropy >= 3.6;
    }
    private static bool IsCard(string text)
    {
        var digits = text.Where(char.IsAsciiDigit).Select(ch => ch - '0').ToArray();
        if (digits.Length is < 13 or > 19 || digits.Distinct().Count() < 2) return false;
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var digit = digits[^(i + 1)] * (i % 2 == 1 ? 2 : 1);
            sum += digit > 9 ? digit - 9 : digit;
        }
        return sum % 10 == 0;
    }
    private static bool IsIban(string text)
    {
        var compact = text.Replace(" ", "");
        // The country and its check digits come last: the whole leaves 1. What follows the number may look like a part of it.
        for (var length = Math.Min(34, compact.Length); length >= 15; length--)
        {
            var moved = string.Concat((compact[4..length] + compact[..4]).Select(ch => char.IsAsciiDigit(ch) ? ch.ToString() : (ch - 'A' + 10).ToString(CultureInfo.InvariantCulture)));
            if (BigInteger.Parse(moved, CultureInfo.InvariantCulture) % 97 == 1) return true;
        }
        return false;
    }
    private static bool IsSocial(string text)
    {
        var compact = text.Replace(" ", "").ToUpperInvariant().Replace("2A", "19").Replace("2B", "18");
        return compact.Length == 15 && compact.All(char.IsAsciiDigit)
            && 97 - long.Parse(compact[..13], CultureInfo.InvariantCulture) % 97 == long.Parse(compact[13..], CultureInfo.InvariantCulture);
    }
}
