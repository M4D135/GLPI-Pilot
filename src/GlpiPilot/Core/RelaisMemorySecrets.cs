using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>What the memory never keeps: passwords, codes, tokens, keys, payment and social security numbers. A rule that is wrong costs a
/// sentence to word differently. It reads the usual ways to say a secret, not every one: nothing replaces the eyes of who confirms.</summary>
internal static class RelaisMemorySecrets
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled;
    internal const string IncompleteCheck = "un texte que le contrôle des secrets ne peut pas lire";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);
    private static Regex Form(string pattern) => new(pattern, Options, Limit);

    private static readonly (Regex Form, string Name)[] Forms =
    [
        (Form(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----|PuTTY-User-Key-File"), "une clé privée"),
        (Form(@"(?<!\d)\d{6}(?:[\s.-]{0,3}\d{6}){7}(?!\d)"), "une clé de récupération BitLocker"),
        (Form(@"\b(?:gh[pousr]_[a-z0-9]{20,}|github_pat_\w{20,}|glpat-[\w-]{16,}|xox[abeoprs]-[\w-]{10,}|sk-[\w-]{20,}|A[KS]IA[0-9A-Z]{16}|AIza[\w-]{30,}|ya29\.[\w-]{20,}|hf_[a-z0-9]{20,}|npm_[a-z0-9]{20,}|eyJ[\w-]{8,}\.[\w-]{8,}(?:\.[\w-]*)?)"), "un jeton d’accès"),
        (Form(@"\b(?:bearer|basic)\s+(?=\S*\d)[\w.~+/-]{16,}=*"), "un jeton d’accès"),
        (Form(@"\b(?:AccountKey|SharedAccessKey|SharedAccessSignature)\s*=\s*\S{8,}|[?&]sig=[\w%]{16,}"), "une clé d’accès"),
        (Form(@"\b[a-z][a-z0-9+.-]*://[^\s/:@]+:[^\s/@]+@"), "un mot de passe dans une adresse"),
        (Form(@"(?<![\w-])[a-z0-9]{5}(?:-[a-z0-9]{5}){4}(?![\w-])"), "une clé de produit"),
        (Form(@"\bnet\s+use\b[^\n]*\s/user:\S+\s+(?!/)\S{4,}"), "un mot de passe dans une commande")
    ];

    // What a secret is called. A place has a code too, and a number of its own: « la salle 2104 ».
    private const string Place = @"porte|portail|portillon|entr[ée]e|immeuble|parking|garage|barri[èe]re|b[âa]timent|local|salle|hall|ascenseur|[ée]tage|bureau|photocopieu\p{L}+|copieur|imprimante";
    private static readonly Regex Key = Form(@"(?<![\p{L}\d])(?:(?<password>mots?\s+de\s+passe|mdp|password|passwd|pwd|passphrase|phrase\s+(?:secr[èe]te|de\s+passe))"
        + @"|(?<pass>passe?)(?=\s*[:=])"
        + @"|(?<code>(?:codes?\s+(?:secrets?\s+|personnels?\s+)?(?:(?:de\s+la|du|des|de)\s+|(?:de\s+l|d)['’]\s*)?(?:pin|puk|sim|wi-?fi|secrets?|confidentiels?|acc[èe]s|d[ée]verrouillage|verrouillage|alarme|coffre|badge|cadenas|antivol|interphone|digicode|t[ée]l[ée]phone|tablette|administrateur|admin|s[ée]curit[ée]))|digicode|pin|puk)"
        + @"|(?<place>codes?\s+(?:(?:de\s+la|du|des|de)\s+|(?:de\s+l|d)['’]\s*)?(?:" + Place + @"))"
        + @"|(?<token>cl[ée]s?\s+(?:wi-?fi|wpa\d?|api|secr(?:ète|ete)s?|priv[ée]es?|de\s+s[ée]curit[ée]|de\s+chiffrement|de\s+r[ée]cup[ée]ration|de\s+licence|produit)|api[\s_-]?keys?|client[\s_-]?secret|(?:access|refresh)[\s_-]?token|token|jeton|secret))(?![\p{L}\d])");
    private static readonly Regex Said = Form(@":(?!//|\\)|=|->|→|(?<![\p{L}\d])(?:est|sont|c['’]est|vaut|sera|reste|devient|veut\s+dire|signifie)(?![\p{L}\d])");
    private static readonly Regex Filler = Form(@"^\s*(?:(?:(?<article>le|la|les|un|une)|bien|toujours|encore|maintenant|d[ée]sormais|actuellement|donc|aussi|juste|simplement|exactement|suivante?s?|celui-ci|celle-ci|ceci|aujourd['’]hui|:|=)(?:\s*[:,]\s*|\s+))+");
    private static readonly Regex First = Form(@"^\s*(?<value>[«""“'‘`][^»""”'’`\n]{1,80}[»""”'’`]|[^\s«»""“”]+)\s*(?<next>\S?)");
    private static readonly Regex Quoted = Form(@"^\s*[«""“`]\s*(?<value>[^\s»""”`]{4,})\s*[»""”`]");
    private static readonly Regex Cited = Form(@"[«""“`][^»""”`\n]{4,60}[»""”`]");
    // « X est le mot de passe », « X comme mot de passe ».
    private static readonly Regex Earlier = Form(@"(?<value>[«""“`][^»""”`\n]{1,80}[»""”`]|[^\s«»""“”]+)\s*(?:,\s*)?(?<link>(?<![\p{L}\d])(?:est|sera|c['’]est|comme|sert\s+de|en\s+guise\s+de|pour)(?![\p{L}\d])|=)\s*(?:(?:le|la|les|mon|notre|son|leur|un|nouveau|de)\s+|[ld]['’]\s*)*$");
    private static readonly Regex Pair = Form(@"(?<![\p{L}\d])(?:identifiants?|logins?|credentials?|user(?:name)?)(?![\p{L}\d])[^.!?\n]{0,40}?(?<![\w.@-])[\w.@-]{2,40}\s*(?:[/|:;,]|\bet\b)\s*(?<value>[^\s,;]{4,})");
    private static readonly Regex Admin = Form(@"(?<![\p{L}\d])(?:admin\w*|root|sa)(?<between>\s*[:/]\s*)(?<value>\S{4,})");

    // A product, a version or a name is no secret, nor is what qualifies one: « le mot de passe est expiré ».
    private static readonly Regex Name = Form(@"^(?:(?:windows|win|microsoft|office|outlook|o|m|sql|server|serveur|android|ios|exchange|sharepoint)[-\s]?\d{1,4}(?:r\d)?|(?:iphone|ipad|galaxy|glpi|sap|vpn|wpa|wifi|sha|aes|md|rsa|tls|ssl|usb|ipv|poste|salle|bureau|niveau)[-\s]?\d{1,3})$");
    // Where to go or what to press, when and how long, and the number of a record.
    private static readonly Regex Elsewhere = Form(@"^(?:[a-z][a-z0-9+.-]*://.*|www\..*|[\w.+-]+@[\w-]+(?:\.[\w-]+)*\.[a-z]{2,}|(?:[a-z][a-z0-9-]*\.)+[a-z]{2,}|\\\\.*|[a-z]:\\.*|(?:ctrl|alt|altgr|maj|shift|win|cmd|suppr|f\d{1,2})(?:\+.+)*|\d{1,2}h(?:\d{2})?(?:-\d{1,2}h(?:\d{2})?)?|\d+(?:j|jours?|mois|ans?|h|min|s)|\d{1,4}(?:[/.-]\d{1,4}){1,2}|(?:kb|inc|req|ritm|chg)\d+"
        + @"|laps|sso|mfa|2fa|ad|ldap|adfs|keepass\w*|bitwarden|vaultwarden|intune|autopilot|azure|entra|okta|otp|totp|fido2?|yubikey|coffre(?:-fort)?|portail|kiosque|libre-service|mot-de-passe)$");
    private static readonly Regex Plain = Form(@"^(?:voir|demander|aucune?|inconnue?s?|non|oui|nul(?:le)?|longue?|long|courte?|court|faux|fausse|vide|bon(?:ne)?|mauvais(?:e)?|pas|plus|celui|celle|dans|sur|par|pour|avec|chez|lus?|sus?|vus?|tenue?|requise?|requis|incluse?|inclus|mise?|mis|diff[ée]rente?|ici|trop|toujours|souvent|jamais|personnel(?:le)?|unique|m[êe]me|identique|valide|administrateur|responsable|service|[ée]quipe|windows|session|perdue?|perdu|refuse|incorrecte?|correcte?|correct|demande|appeler|contacter|relancer|red[ée]marrer|r[ée]initialiser|attendre|v[ée]rifier|changer)$");
    private static readonly Regex Qualifies = Form(@"(?:[ée]e?s?|able|ible|aire|oire|ique|ante?|ente?|euse|eux|ive|if)$");
    private static readonly Regex Accented = Form(@"(?:ée?s?|able|aire|oire)$");
    // « mot de passe perdu : 3179 » tells whom to call.
    private static readonly Regex Lost = Form(@"(?<!\p{L})(?:perdu|oubli[ée]|expir[ée]|bloqu[ée]|r[ée]initialis|renouvel|reset)");
    private static readonly Regex Renewing = Form(@"(?<!\p{L})(?:r[ée]initialis|renouvel|reset|changer|modifier)\p{L}*(?:\s+\p{L}{2,5})?\s*$");
    private static readonly Regex Before = Form(@"^(?:sur|dans|via|depuis|chez|par|avec|vers|pour|à|a|au|aux|avant|apr[èe]s|en|du|des|de|appeler|composer|joindre|t[ée]l|poste|num[ée]ro|n°)$");
    private static readonly Regex Thing = Form(@"^(?:serveur|pc|machine|imprimante|switch|routeur|borne|site|compte|ticket|transaction|fiche|proc[ée]dure|version|vlan|port|application|salle|bureau|[ée]tage)$");
    private static readonly Regex Short = Form(@"^[a-z]{1,6}\d{1,3}$");
    private static readonly Regex After = Form(@"^(?:pour|sur|à|au|aux|chez|dans|et|ou|puis|partout|\()");
    private static readonly Regex Verb = Form(@"^(?:est|sont|se|s['’].*|a|ont|doit|doivent|peut|change|vient|ne|n['’].*)$");
    private static readonly Regex Hyphenated = Form(@"^[\p{L}\d]+(?:[-_.][\p{L}\d]+)+$");
    private static readonly Regex Record = new(@"^[A-Z]+\d+$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex Number = Form(@"^\d{4,12}[a-z]?$");
    private static readonly Regex Card = new(@"(?<![\d.,])[2-6]\d{3}(?:[ -]?\d){9,15}(?![\d.,]?\d)", Options, Limit);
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
        try { return FoundIn(read); }
        catch (RegexMatchTimeoutException) { return IncompleteCheck; }
    }

    private static string? FoundIn(string read)
    {
        foreach (var (form, name) in Forms) if (form.IsMatch(read)) return name;
        const string password = "un mot de passe ou un code secret";
        foreach (Match key in Key.Matches(read))
        {
            var after = Clause(read, key.Index + key.Length);
            var before = read[Math.Max(0, key.Index - 80)..key.Index];
            if (Quoted.IsMatch(after) || IsStated(key, before, after) || IsGiven(key, after)) return password;
            if (Earlier.Match(before) is { Success: true } earlier && IsEarlier(earlier)) return password;
            if (key.Groups["password"].Success && (Cited.Matches(after).Any(cited => cited.Value.Any(char.IsDigit) && !Name.IsMatch(Bare(cited.Value)) && !Elsewhere.IsMatch(Bare(cited.Value)))
                || IsNear(before) || IsNear(read[(key.Index + key.Length)..Math.Min(read.Length, key.Index + key.Length + 60)]))) return password;
        }
        foreach (Match pair in Pair.Matches(read)) if (Mixed(Bare(pair.Groups["value"].Value))) return password;
        foreach (Match admin in Admin.Matches(read))
            if (Bare(admin.Groups["value"].Value) is var value && (Mixed(value) || admin.Groups["between"].Value == ":" && value.Length >= 6 && value.All(char.IsLetter))) return password;
        foreach (Match card in Card.Matches(read)) if (IsCard(card.Value)) return "un numéro de carte bancaire";
        foreach (Match iban in Iban.Matches(read)) if (IsIban(iban.Value)) return "un numéro de compte bancaire";
        foreach (Match social in Social.Matches(read)) if (IsSocial(social.Value)) return "un numéro de sécurité sociale";
        foreach (Match token in Token.Matches(read)) if (IsToken(token.Value)) return "un jeton ou une clé";
        return null;
    }

    // What follows, up to the end of its sentence. A dot inside a word ends nothing.
    private static string Clause(string text, int from)
    {
        var end = from;
        while (end < text.Length && end - from < 160 && text[end] != '\n' && !(text[end] is '.' or '!' or '?' or ';' && (end + 1 == text.Length || char.IsWhiteSpace(text[end + 1])))) end++;
        // The mark that ends a value belongs to it.
        return text[from..Math.Min(text.Length, end + (end < text.Length && text[end] == '!' ? 1 : 0))];
    }

    // « mot de passe du wifi : X », « mdp = X », « le code PIN est bien le X ». What stands between the name and the sign is short.
    private static bool IsStated(Match key, string before, string after)
    {
        foreach (Match sign in Said.Matches(after))
        {
            if (sign.Index > 60) return false;
            var rest = after[(sign.Index + sign.Length)..];
            var filler = Filler.Match(rest);
            bool lost = Lost.IsMatch(after[..sign.Index]) || Renewing.IsMatch(before), far = after[..sign.Index].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length > 4;
            if (First.Match(rest, 0) is { Success: true } direct && IsSecret(key, sign.Value, direct, lost, named: far)) return true;
            if (filler.Success && First.Match(rest[filler.Length..]) is { Success: true } later
                && IsSecret(key, sign.Value, later, lost, far || filler.Groups["article"].Success)) return true;
        }
        return false;
    }

    private static bool IsSecret(Match key, string sign, Match read, bool lost, bool named)
    {
        string raw = read.Groups["value"].Value, next = read.Groups["next"].Value, value = Bare(raw);
        if (value.Length < 3 || Name.IsMatch(value) || Elsewhere.IsMatch(value)) return false;
        if (raw.Length > 2 && "«\"“'‘`".Contains(raw[0])) return !value.Contains(' ') || value.Any(char.IsDigit);
        if (value.All(char.IsAsciiDigit)) return value.Length >= 4 && !(lost && key.Groups["password"].Success);
        if (Kinds(value) >= 2 && value.Any(ch => char.IsDigit(ch) || Sign(ch))) return true;
        if (!key.Groups["password"].Success && !key.Groups["code"].Success) return false;
        var stated = sign is ":" or "=" or "->" or "→";
        if (stated && value.Any(char.IsLower) && value.Skip(1).Any(char.IsUpper)) return true;
        // A plain word that ends the sentence and does not qualify the password: « mdp : soleil ».
        return key.Groups["password"].Success && !named && !lost && value.Length >= 4 && value.Any(char.IsLetter) && next is "" or "." or ";" or ")"
            && (stated || sign.StartsWith("c", StringComparison.OrdinalIgnoreCase) || sign.Equals("est", StringComparison.OrdinalIgnoreCase)) && !Plain.IsMatch(value) && !(stated ? Accented : Qualifies).IsMatch(value);
    }

    // « mdp azerty123 », « le mot de passe wifi invité Soleil2024 », « code PIN 4582 »: said without a sign, in the same breath.
    private static bool IsGiven(Match key, string after)
    {
        if (key.Groups["pass"].Success) return false;
        var comma = after.IndexOf(", ", StringComparison.Ordinal);
        var words = (comma < 0 ? after : after[..comma]).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(8).ToArray();
        for (var i = 0; i < words.Length; i++)
        {
            if (words[i] is ":" or "=" or "->" or "→") return false;
            string value = Bare(words[i]), next = i + 1 < words.Length ? words[i + 1] : "";
            if (value.Length < 4 || Name.IsMatch(value) || Elsewhere.IsMatch(value)) continue;
            bool beside = i == 0, ends = next.Length == 0 || After.IsMatch(next) || words[i].TrimEnd('!', ')') != words[i];
            var place = key.Groups["place"].Success;
            if (Number.IsMatch(value))
            {
                // A place is followed by its own number when its sentence goes on: « le code de la salle 2104 est affiché ».
                if (key.Groups["code"].Success ? beside || ends && !Before.IsMatch(words[i - 1]) : place ? ends && (beside || !Before.IsMatch(words[i - 1])) : beside && key.Groups["password"].Success) return true;
                continue;
            }
            if (place || key.Groups["code"].Success)
            {
                if (beside && !Verb.IsMatch(next) && value.Length <= 12 && value.Count(char.IsDigit) >= 3 && value.Any(char.IsLetter) && !Hyphenated.IsMatch(value)) return true;
            }
            if (!value.Any(char.IsLetter) || Hyphenated.IsMatch(value) && Kinds(value) < 3) continue;
            var previous = i > 0 ? Bare(words[i - 1]) : "";
            if (Record.IsMatch(value)) { if (beside && value.Length >= 6 && key.Groups["password"].Success) return true; continue; }
            if (Before.IsMatch(previous) && !value.Any(Sign)) continue;
            if (Kinds(value) >= 3 && value.Any(char.IsDigit) && !Hyphenated.IsMatch(value)) return true;
            if (value.Length >= 6 && Mixed(value) && (beside || ends) && !(Thing.IsMatch(previous) && Short.IsMatch(value))) return true;
        }
        return false;
    }

    // Next to the word, in its sentence or in another, what looks like nothing else: « wifi invité Soleil2024! (mot de passe) ».
    private static bool IsNear(string around)
    {
        var words = around[Math.Max(0, around.Length - 60)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Select(Bare).Any(value => value.Length >= 8 && Kinds(value) >= 3 && value.Any(char.IsDigit) && !Hyphenated.IsMatch(value) && Mixed(value));
    }

    private static bool IsEarlier(Match earlier)
    {
        string raw = earlier.Groups["value"].Value, value = Bare(raw);
        if (value.Length < 4 || Name.IsMatch(value) || Elsewhere.IsMatch(value)) return false;
        var said = !earlier.Groups["link"].Value.Equals("pour", StringComparison.OrdinalIgnoreCase);
        if ("«\"“`".Contains(raw[0])) return said && !value.Contains(' ');
        if (value.All(char.IsAsciiDigit)) return said;
        return Mixed(value) && (said || !Record.IsMatch(value) && value.Length >= 6) && (Kinds(value) >= 3 || !Hyphenated.IsMatch(value));
    }

    // Letters with digits or signs, as passwords are and words are not.
    private static bool Mixed(string value) => value.Any(char.IsLetter) && value.Any(ch => char.IsDigit(ch) || Sign(ch)) && !Name.IsMatch(value) && !Elsewhere.IsMatch(value);
    private static string Bare(string value) => value.Trim('«', '»', '"', '“', '”', '\'', '‘', '’', '`', '\u00A0', '\u202F', ' ', '.', ',', ';', '!', '?', ')', '(', ':');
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
