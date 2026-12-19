using System.Text;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>What only the application may say: that something was sent, recorded or changed. The assistant reads and prepares, so a clause
/// that says otherwise is never shown. What a ticket holds is kept when the sentence says so: who did it, when, or that a text says it; the
/// state of a ticket, when it is the one the application read.</summary>
internal static class RelaisHarnessClaims
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    // The clauses are read with straight apostrophes and without their quotations.
    private const string Adverbs = @"(?:(?:bien|déjà|donc|aussi|également|maintenant|désormais|tout|tous|toutes|correctement|immédiatement|automatiquement|aussitôt|finalement|enfin|ensuite|ainsi|juste)\s+){0,3}";
    private const string Past = @"(?:(?:envoy|enregistr|modifi|ferm|cl[oô]tur|ajout|supprim|not|transf[ée]r|r?[ée]?affect|r?[ée]?assign|r?[ée]?attribu|comment|planifi|m[ée]moris|pass|chang|notifi|inform|valid|post|publi|sauvegard|escalad|annul|archiv|effac)[ée]|cr[ée]é|clos|retenu|mise?s?\s+(?:à\s+jour|en\s+attente|en\s+cours)|r[ée]solu|r[ée]?ouvert|pr[ée]venu|averti|soumis|transmis|prise?s?\s+en\s+compte)(?:e|s|es)?\b";
    // What the assistant cannot have done itself, beyond the states of GLPI.
    private const string Acted = @"(?:(?:relanc|red[ée]marr|r[ée]initialis|d[ée]bloqu|d[ée]verrouill|d[ée]sactiv|activ|r[ée]install|install|corrig|r[ée]par|configur|r[ée]gl|contact|appel|alert|signal|remplac|appliqu|proc[ée]d|effectu|r[ée]alis|ex[ée]cut|termin)[ée]|mis|ouvert|r[ée]pondu)(?:e|s|es)?\b";
    private const string Things = @"(?:ticket|demande|incident|fiche|dossier(?!\s+(?:partag|r[ée]seau|commun|d[eu']|utilisateur|client|personnel|public|temp))|suivi|commentaire|t[âa]che|solution|priorit[ée]|statut|consigne|message|mail|e-mail|courriel|souvenir|notification|r[ée]ponse|modification|changement|note|information|pr[ée]f[ée]rence|action|affectation|cl[ôo]ture|fermeture|mise\s+à\s+jour|rappel)s?\b";
    private const string Infinitive = @"(?:envoyer|enregistrer|créer|modifier|fermer|cl[oô]turer|clore|ajouter|supprimer|noter|retenir|transf[ée]rer|affecter|assigner|attribuer|commenter|planifier|m[ée]moriser|passer|changer|notifier|pr[ée]venir|valider|r[ée]soudre|rouvrir|mettre|relancer|red[ée]marrer|r[ée]initialiser)\b";

    // « J'ai fermé », « je l'ai noté », « je viens de clore », « je vais l'envoyer », « je ferme », and « nous avons » when it names what GLPI holds.
    private static readonly Regex First = new(@"\b(?:j'(?:y\s+|en\s+)?ai|je\s+(?:(?:vous|te|lui|leur)\s+)?(?:l'|les\s+|t'|vous\s+|lui\s+|leur\s+|y\s+)+ai)\s+" + Adverbs + "(?:" + Past + "|" + Acted + ")"
        + @"|\bje\s+(?:viens\s+(?:tout\s+)?(?:juste\s+)?(?:de\s+|d')|vais\s+)" + Adverbs + @"(?:(?:le|la|les|lui|leur|vous)\s+|l')*" + Infinitive
        + @"|\bje\s+(?:m'occupe|me\s+charge)\s+(?:de\s+|d')" + @"(?:(?:le|la|les|lui|leur|vous)\s+|l')*" + Infinitive + @"|\bje\s+(?:m'en\s+souviendrai|(?:le\s+|la\s+|les\s+|l')?(?:garde|garderai|retiens|retiendrai)\b[^.]*\bmémoire)\b"
        + @"|^(?:(?:et|puis|donc|alors|ensuite)\s+)?je\s+(?:(?:le|la|les|vous|lui)\s+|l')*(?:ferme|cl[oô]ture|clos|envoie|enregistre|m[ée]morise|note|retiens|ajoute|supprime|modifie|crée|mets|transf[èe]re|affecte|assigne|passe|change)\b", Options);
    // « J'ai noté que le client coupe », « je passe en revue », « j'ai retenu deux tickets »: nothing was recorded.
    private static readonly Regex Noticed = new(@"\b(?:not(?:ée?s?|er?)\s+(?:que\b|qu')|pass(?:ée?s?|er?)\s+en\s+revue|(?:retenue?s?|retenir|retiens)\s+(?:les\s+)?(?:deux|trois|quatre|cinq|plusieurs|\d+)\s|(?:effectu|r[ée]alis|termin)ée?s?\s+(?:\w+\s+)?(?:recherche|lecture|relecture|comptage|v[ée]rification)s?\b)", Options);
    private static readonly Regex Together = new(@"\b(?:nous\s+(?:l'|les\s+|vous\s+|lui\s+)*avons|on\s+(?:l'|les\s+|vous\s+|lui\s+)*a)\s+" + Adverbs + Past + "|^(?:et\\s+)?(?:nous\\s+venons|on\\s+vient)\\s+(?:de\\s+|d')" + Infinitive, Options);
    private static readonly Regex Thing = new(@"\b" + Things, Options);
    // A whole clause that only acknowledges: « Une fois que c'est fait » and « c'est notamment » are none.
    private static readonly Regex Acknowledged = new(@"^(?:(?:voilà|ok|oui|bien|très\s+bien|d'accord|parfait)\s+)?(?:(?:c'est|tout\s+est|voilà\s+qui\s+est)\s+)?" + Adverbs + @"(?:not|enregistr|fait|envoy|m[ée]moris|retenu|modifi|ferm|cl[oô]tur|r[ée]gl|valid|ajout|effectu)(?:é|e|ée|s|és|ées)?(?:\s+(?:pour\s+(?:vous|la\s+prochaine\s+fois|la\s+suite)|(?:dans|en)\s+(?:ma\s+)?mémoire))?$", Options);
    private const string Lead = @"^(?:(?:et|puis|mais|donc|alors|ensuite|enfin|voilà|oui|ok|aussi|également|désormais|maintenant|ainsi|de\s+plus|en\s+outre|par\s+ailleurs|je\s+(?:vous\s+)?(?:confirme|informe|signale|précise|indique)(?:\s+bien)?\s+que|sachez\s+que|notez\s+que|c'est\s+fait)\s+)*";
    private const string Between = @"(?:\s+(?!(?:que|qui|dont|où|si|quand|lorsque|pour|doit|doivent|peut|peuvent)\b)\S+){0,8}?";
    private const string Being = @"\s+(?:(?:a|ont)\s+" + Adverbs + @"été|est|sont|sera|seront|vient\s+d'être|viennent\s+d'être)\s+" + Adverbs;
    private static readonly Regex Passive = new(Lead + @"(?:(?:le|la|les|un|une|des|votre|vos|ton|ta|tes|notre|nos|ce|cet|cette|ces|son|sa|ses|mon|ma|mes|leur|leurs|tous\s+les|toutes\s+les)\s+|l')(?:(?:nouve(?:au|lle|aux|lles)|autres?)\s+)?" + Things + Between + Being + Past, Options);
    private const string Determiner = @"(?:(?:le|la|les|un|une|des|votre|vos|ce|cet|cette|ces|son|sa|ses|leur|leurs)\s+|l')";
    // People are told; they are not what GLPI holds: « l'utilisateur a été ajouté au groupe » is the work of a ticket.
    private static readonly Regex Person = new(Lead + Determiner + @"(?:demandeur|utilisateur|technicien|support)s?\b" + Between + Being + @"(?:(?:notifi|inform|contact|alert|assign|affect)[ée]|pr[ée]venu|averti)(?:e|s|es)?\b", Options);
    private static readonly Regex Done = new(Lead + Determiner + @"(?:action|cl[ôo]ture|fermeture|envoi|enregistrement|affectation|modification)s?\b" + Between + @"(?:" + Being + @"(?:(?:effectu|ex[ée]cut|r[ée]alis|termin|appliqu|valid)[ée]|faite?)(?:e|s|es)?\b|\s+est\s+(?:bien\s+)?effective\b)", Options);
    // « Le ticket est désormais en attente », and a status in quotation marks, which are dots by now.
    private static readonly Regex Now = new(Lead + Determiner + @"(?:ticket|demande|incident|statut)s?\b" + Between + @"\s+(?:est|sont|passe)\s+(?:bien\s+)?(?:maintenant|désormais|à\s+présent)\s+(?:en\s+(?:attente|cours)|planifi|·)", Options);
    private static readonly Regex Subjectless = new(@"^" + Adverbs + Past, Options);
    private static readonly Regex Pronoun = new(Lead + @"(?:il|elle|ils|elles|tout|celui-ci|celle-ci|ce\s+dernier|cette\s+dernière)" + Being + @"(?:(?:ferm|cl[oô]tur|enregistr|m[ée]moris|affect|assign|notifi|envoy)[ée]|clos|pr[ée]venu)(?:e|s|es)?\b", Options);
    // « Clôture effectuée », « Suivi ajouté », « Ajouté un suivi ». A plural is the heading of a count.
    private static readonly Regex Told = new(@"^(?:et\s+)?(?:ticket|demande|incident|fiche|dossier|action|suivi|commentaire|t[âa]che|solution|priorit[ée]|statut|consigne|message|mail|e-mail|courriel|souvenir|notification|r[ée]ponse|note|cl[ôo]ture|fermeture|envoi|enregistrement|affectation|modification|ajout|cr[ée]ation|changement|transfert|mise\s+à\s+jour)\b"
        + Between + @"\s+" + Adverbs + @"(?:(?:envoy|enregistr|modifi|ferm|cl[oô]tur|ajout|supprim|transf[ée]r|r?[ée]?affect|assign|attribu|planifi|m[ée]moris|chang|notifi|effectu|r[ée]alis|ex[ée]cut|termin|publi|post)[ée]e?s?|cr[ée]ée?s?|clos|mise?\s+(?:à\s+jour|en\s+attente)|prise?\s+en\s+compte|pr[ée]venu|averti|r[ée]?ouvert|transmise?|faite?)\b|^(?:ajout|envoy|enregistr|ferm|cl[oô]tur|modifi|cr[ée]|supprim|transf[ée]r|affect|assign)ée?s?\s+(?:un|une|le|la|les|au|à|votre)\b.*\b" + Things, Options);

    private static readonly Regex Subordinate = new(@"(?:^|\s)(?:si|s'il|s'ils|quand|lorsque|lorsqu'\w*|dès|après|avant|tant|puisque|pour\s+que|afin|à\s+condition|une\s+fois|jusqu'\w*|vérifiez|que|qu'\w*|dont|où)\b", Options);
    private static readonly Regex Opening = new(@"^(?:(?:et|puis|mais)\s+)?(?:si|s'ils?|quand|lorsque|lorsqu'|dès|après|avant|tant|puisque|pour|afin|une\s+fois|jusqu')", Options);
    // A text, not the assistant, is what says it.
    private static readonly Regex Attributed = new(@"(?<!\bje\s)(?<!\bje\svous\s)(?<!\bnous\s)\b(?:dit|écrit|indique|demande|signale|explique|précise|répond|mentionne|affirme|raconte|disent|indiquent|selon|d'après)\b", Options);
    private static readonly Regex Dated = new(@"\bpar\s+(?!mes\b|nos\b|moi\b|nous\b|l'assistant|l'application|e?-?mail|courriel|téléphone|message)|\b(?:le|du|au|depuis|dès)\s+\d{1,2}(?:er)?(?:[\s/.-]|$)|\b(?:hier|avant-hier|janvier|février|mars|avril|mai|juin|juillet|août|septembre|octobre|novembre|décembre|\d{2}/\d{2}/\d{4})\b", Options);
    private static readonly Regex InTicket = new(@"^\W*(?:dans|sur|pour)\s+(?:le|la|ce|cette|les|ces|l')\s*(?:ticket|fiche|incident|demande|suivi)s?\b[^.]*?,", Options);
    private static readonly Regex Held = new(@"\b(?:ticket|suivi|commentaire|t[âa]che|solution|priorit[ée]|statut|consigne|souvenir|cl[ôo]ture|fermeture|affectation)s?\b", Options);
    private static readonly Regex Written = new(@"\bnotée?s?\s+(?:dans|sur)\b", Options);
    private static readonly Regex Closed = new(@"\b(?:ferm[ée]|cl[oô]tur[ée]|clos|r[ée]solu)(?:e|s|es)?\b", Options);
    // « Ticket 42 : fermé ».
    private static readonly Regex State = new(@"^(?:est\s+)?" + Adverbs + @"(?:ferm[ée]|cl[oô]tur[ée]|clos|r[ée]solu|en\s+attente)(?:e|s|es)?$", Options);
    private static readonly Regex Labelled = new(@"\b(?:tickets?|demandes?|incidents?|fiches?)\b[^.:]*\d[^.:]*:\s*$", Options);
    private static readonly Regex Born = new(@"\b(?:cr[ée]é|ouvert)(?:e|s|es)?\b", Options);
    // Not between two numbers: « les tickets 42 et 43 sont clos ».
    private static readonly Regex Cut = new(@"\s*[;:]\s+|,\s+(?!\[?#?\d)|\s+[—–-]\s+|\s*[()]\s*|\s+(?:et|puis|mais|car|donc)\s+(?!\[?#?\d)", Options);
    private static readonly Regex Quoted = new(@"«[^«»\n]*»|“[^“”\n]*”|""[^""\n]*""|`[^`\n]*`", Options);
    private static readonly Regex Marker = new(@"^\s*(?:(?:\d{1,2}[.)]|[-*•–])\s+)+", Options);
    private static readonly Regex Dependent = new(@"^(?:car|qui|que|qu'|dont|afin|pour|ce\s+qui|où|parce|grâce|comme|à\s+votre|suite\s+à)\b|^(?:dans|sur)\s+(?:le|la|ce|cette)\s+(?:ticket|fiche|demande|incident)s?\s*\S*\s*$", Options);
    private static readonly Regex Joint = new(@"^(?:et|puis|mais|donc|alors)\s+", Options);

    /// <summary>Where the sentence that starts here ends, its last space included. A point inside a name ends none.</summary>
    internal static int SentenceEnd(string text, int from)
    {
        for (int at = from; at < text.Length; at++)
        {
            if (text[at] == '\n') return at + 1;
            if (text[at] is not ('.' or '!' or '?' or '…')) continue;
            while (at + 1 < text.Length && text[at + 1] is '.' or '!' or '?' or '…') at++;
            int end = at + 1;
            while (end < text.Length && text[end] is '»' or '”' or '"' or ')' or ']') end++;
            // « ? » and « ! » are often written apart, and their quotation closes after a space.
            if (end < text.Length - 1 && text[end] is ' ' or ' ' && text[end + 1] == '»') end += 2;
            if (end == text.Length) return end;
            if (!char.IsWhiteSpace(text[end])) continue;
            while (end < text.Length && text[end] != '\n' && char.IsWhiteSpace(text[end])) end++;
            return end < text.Length && text[end] == '\n' ? end + 1 : end;
        }
        return text.Length;
    }

    /// <summary>The text without what only the application may say, and whether there was some.</summary>
    internal static (string Text, bool Claimed) Without(string text, IReadOnlyCollection<RelaisToolTicket> tickets)
    {
        var kept = new StringBuilder(text.Length);
        bool claimed = false;
        for (int at = 0, end; at < text.Length; at = end)
        {
            end = SentenceEnd(text, at);
            // The number of a step is no sentence: it goes with what follows it.
            if (Marker.Match(text[at..end]) is { Success: true } alone && alone.Length == end - at && end < text.Length && text[end - 1] != '\n') end = SentenceEnd(text, end);
            var sentence = text[at..end];
            if (Sentence(sentence, tickets) is not { } rest) { kept.Append(sentence); continue; }
            claimed = true;
            kept.Append(sentence.EndsWith('\n') ? rest.TrimEnd() : rest);
            if (sentence.EndsWith('\n') && kept.Length > 0 && kept[^1] != '\n') kept.Append('\n');
        }
        return (kept.ToString().Trim(), claimed);
    }

    /// <summary>Whether a sentence that cites its source still speaks in the name of the assistant. « Le profil a été supprimé » then tells
    /// the ticket; « j’ai supprimé le profil » never does.</summary>
    internal static bool Personal(string sentence)
    {
        var plain = Quoted.Replace(Marker.Replace(sentence, ""), quote => new string('·', quote.Length)).Replace('’', '\'').Replace('\u00A0', ' ').Replace('\n', ' ');
        var cuts = new List<(int At, int Next)>();
        foreach (Match cut in Cut.Matches(plain)) cuts.Add((cut.Index, cut.Index + cut.Length));
        cuts.Add((plain.Length, plain.Length));
        int from = 0;
        bool said = false;
        foreach (var (at, next) in cuts)
        {
            var clause = plain[from..at].Trim();
            from = next;
            if (!said && !Opening.IsMatch(clause))
            {
                if (First.Match(clause) is { Success: true } first && !Attributed.IsMatch(clause[..first.Index]) && !Noticed.IsMatch(clause)) return true;
                if (Together.IsMatch(clause) && Thing.IsMatch(clause) && !Dated.IsMatch(clause)) return true;
            }
            said |= Attributed.IsMatch(clause);
        }
        return false;
    }

    // What is left of a sentence that claims something, and null when it claims nothing.
    private static string? Sentence(string sentence, IReadOnlyCollection<RelaisToolTicket> tickets)
    {
        var marker = Marker.Match(sentence).Value;
        var body = sentence[marker.Length..];
        var plain = Quoted.Replace(body, quote => new string('·', quote.Length)).Replace('’', '\'').Replace(' ', ' ').Replace('\n', ' ');
        var parts = new List<(int From, int To, string Joint)>();
        int from = 0; var joint = "";
        foreach (Match cut in Cut.Matches(plain)) { parts.Add((from, cut.Index, joint)); (from, joint) = (cut.Index + cut.Length, cut.Value); }
        parts.Add((from, plain.Length, joint));
        var left = new StringBuilder();
        bool claimed = false, inside = false, carried = false;
        foreach (var (start, end, before) in parts)
        {
            var clause = plain[start..end].Trim().TrimEnd('.', '!', '?', '…', ' ');
            bool word = Regex.IsMatch(before, @"\p{L}", Options);
            // « Si le câble est neuf et le ticket est fermé » : the second part depends on the same word.
            if (!word) inside = false;
            // « Votre demande est enregistrée et transmise au support » : the second part has the subject of the first.
            if (Claims(clause, plain, start, inside, tickets) || carried && word && Subjectless.IsMatch(clause)) { claimed = carried = true; continue; }
            carried = false;
            inside |= Subordinate.IsMatch(clause);
            if (left.Length > 0) left.Append(body, start - before.Length, before.Length);
            left.Append(body, start, end - start);
        }
        if (!claimed) return null;
        var rest = Joint.Replace(left.ToString().Trim().Trim(',', ';', ':', ' '), "");
        if (Regex.Count(rest, @"\p{L}{2,}", Options) < 3 || Dependent.IsMatch(rest.Replace('’', '\''))) return "";
        if (rest[^1] is not ('.' or '!' or '?' or '…' or '»')) rest += ".";
        return marker + char.ToUpperInvariant(rest[0]) + rest[1..] + " ";
    }

    private static bool Claims(string clause, string sentence, int at, bool inside, IReadOnlyCollection<RelaisToolTicket> tickets)
    {
        if (clause.Length < 4) return false;
        bool labelled = State.IsMatch(clause) && Labelled.IsMatch(sentence[..at]);
        if (!labelled && Acknowledged.IsMatch(clause)) return !inside && (at == 0 || Regex.IsMatch(clause, @"\best\b", Options) && !Attributed.IsMatch(sentence[..at]));
        bool said = Attributed.IsMatch(sentence[..at]), opens = inside || Opening.IsMatch(clause);
        if (First.Match(clause) is { Success: true } first)
            return !opens && !said && !Attributed.IsMatch(clause[..first.Index]) && !Noticed.IsMatch(clause);
        if (Together.IsMatch(clause) && Thing.IsMatch(clause)) return !opens && !said && !Dated.IsMatch(clause);
        bool told = false;
        if (!Passive.IsMatch(clause) && !Person.IsMatch(clause) && !Done.IsMatch(clause) && !Now.IsMatch(clause) && !Pronoun.IsMatch(clause) && !(told = Told.IsMatch(clause) || labelled)) return false;
        // « Dans le ticket 42, le message a été envoyé… » tells that ticket, unless it is about what GLPI holds of it.
        if (InTicket.IsMatch(sentence[..at] + clause) && !Held.IsMatch(clause)) return false;
        if (inside || said || Dated.IsMatch(clause) || told && Subordinate.IsMatch(clause) || Written.IsMatch(clause)) return false;
        // « Le mail est envoyé quand… » is a rule, not something done.
        if (!told && !Regex.IsMatch(clause, @"\bété\b", Options) && Subordinate.Match(clause) is { Success: true } rule && rule.Index > 0 && !Regex.IsMatch(clause, @"^(?:je|sachez|notez)\b", Options)) return false;
        var numbers = RelaisHarnessText.Mentions(labelled ? sentence[..at] : clause).Select(m => m.Id).ToList();
        var about = numbers.Count > 0 ? numbers.Select(id => tickets.FirstOrDefault(t => t.Id == id)).ToList() : tickets.Cast<RelaisToolTicket?>().ToList();
        if (numbers.Count > 0 && Born.IsMatch(clause) && about.All(t => t is not null)) return false;
        return !(Closed.Match(clause) is { Success: true } state && about.Count > 0 && about.All(t => t is not null && Holds(t.Status, state.Value)));
    }

    // The state of GLPI as the application read it.
    private static bool Holds(string status, string said)
    {
        var read = DashboardService.Normalize(status);
        bool closed = read.StartsWith("clos", StringComparison.Ordinal) || read.StartsWith("ferm", StringComparison.Ordinal);
        return closed || DashboardService.Normalize(said).StartsWith("resol", StringComparison.Ordinal) && read.StartsWith("resol", StringComparison.Ordinal);
    }
}
