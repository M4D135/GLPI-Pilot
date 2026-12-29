// Command record, expressions and parser from PilotApplication.RelaisActions in 6.3.1.
// No session or form is opened by this probe.
using System.Text.Json;
using System.Text.RegularExpressions;
using GlpiPilot.Core;
string[] examples = [
    "Ferme le ticket #42 !", "clôturez ce ticket", "Commente le ticket #42 : diagnostic terminé",
    "Ajoute un suivi au ticket n°42 avec le message Essai\nDeuxième ligne", "Publie un commentaire sur le ticket 123 : Reçu",
    "Crée une tâche au ticket #42 : Vérifier les câbles", "ajoute la solution au ticket #42 : câble changé",
    "Peux-tu affecter le ticket 72 à Alice ?", "Attribue ce ticket à Bob", "Mets la priorité du ticket #42 à haute",
    "Change le statut du ticket #42 en « Résolu »", "Mets le ticket 42 en cours", "Passe le ticket 42 en attente",
    "Passe le ticket 42 au statut En cours (Attribué)", "Mets le statut du ticket 42 à Planifié", "Passe le ticket #42 en Nouveau",
    "Mets le statut du ticket 42 à clôturé", "Mets le statut du ticket 42 à clos", "Supprime #42", "Ferme les tickets #42 et #43",
    "Comment ouvrir un ticket ?", "Note que le ticket #42 est ouvert", "Ajoute un suivi à ce ticket : oui",
    "Merci de fermer le ticket 3.", "Ferme le ticket #042", "Ajoute un suivi au ticket #42 :", "Lequel a été résolu ?", "Ferme #99999999999999999"
];
var rows = examples.Select(question => new {question, result=Probe.ParseRelaisCommand(question)});
File.WriteAllText(args.Single(), JsonSerializer.Serialize(rows, new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
class Probe {
    internal sealed record RelaisCommand(string Kind, string Id = "", bool FromConversation = false, string Value = "", string Message = "");

    private static readonly RegexOptions CommandOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private const string ActionTarget = @"(?:(?:le\s+|du\s+|au\s+|sur\s+le\s+)?(?:ticket\s*)?(?:n[°º]\s*)?#?(?<id>[1-9][0-9]{0,15})|(?:(?:de|sur|à)\s+)?(?<current>ce ticket))";
    private static readonly (string Kind, Regex Pattern)[] RelaisCommands = [
        ("close", Pattern(@"(?:ferme[rz]?|cl[oô]ture[rz]?|clos|clore)\s+" + ActionTarget)),
        ("followup", Pattern(@"(?:commente[rz]?|(?:ajoute[rz]?|publie[rz]?)\s+(?:un\s+)?(?:suivi|commentaire))\s+" + ActionTarget + @"\s*(?::|avec\s+(?:le\s+message\s+)?)\s*(?<value>[\s\S]+)")),
        ("task", Pattern(@"(?:ajoute[rz]?|cr[ée]e[rz]?)\s+(?:une\s+)?t[âa]che\s+" + ActionTarget + @"\s*:\s*(?<value>[\s\S]+)")),
        ("solution", Pattern(@"(?:ajoute[rz]?|documente[rz]?|propose[rz]?)\s+(?:une\s+|la\s+)?solution\s+" + ActionTarget + @"\s*:\s*(?<value>[\s\S]+)")),
        ("priority", Pattern(@"(?:change[rz]?|modifie[rz]?|mets?|mettre)\s+(?:la\s+)?priorit[ée]\s+" + ActionTarget + @"\s+(?:[aà]|en|sur)\s+(?<value>.+?)")),
        ("status", Pattern(@"(?:change[rz]?|modifie[rz]?|mets?|mettre)\s+(?:le\s+)?statut\s+" + ActionTarget + @"\s+(?:[aà]|en|sur)\s+(?<value>.+?)")),
        ("status", Pattern(@"(?:passe[rz]?|mets?|mettre)\s+" + ActionTarget + @"\s+(?:en|au statut)\s+(?<value>.+?)")),
        ("assignment", Pattern(@"(?:affecte[rz]?|assigne[rz]?|attribue[rz]?)\s+" + ActionTarget + @"\s+[aà]\s+(?<value>.+?)"))
    ];

    private static Regex Pattern(string expression) => new(@"^" + expression + @"$", CommandOptions, TimeSpan.FromMilliseconds(100));

    internal static RelaisCommand ParseRelaisCommand(string text)
    {
        text = Regex.Replace(text.Trim(), @"^(?:(?:merci de|peux[- ]tu|pourrais[- ]tu|veuillez)\s+)", "", CommandOptions);
        foreach (var (kind, expression) in RelaisCommands)
        {
            var match = expression.Match(kind == "close" ? text.TrimEnd('?', '.', '!').TrimEnd() : text);
            if (!match.Success) continue;
            var value = match.Groups["value"].Value.Trim();
            if (kind is "priority" or "status" or "assignment") value = value.TrimEnd('?', '.').Trim().Trim('«', '»', '"').Trim();
            if (kind == "close") value = "6";
            if (kind == "status") value = DashboardService.Normalize(value) switch
            {
                // GLPI labels 2 and 3 "En cours (Attribué)" and "En cours (Planifié)"; a bare "en cours" stays ambiguous.
                "attribue" or "cours attribue" or "en cours attribue" => "2", "planifie" or "cours planifie" or "en cours planifie" => "3",
                "attente" or "en attente" => "4", "resolu" => "5", "clos" or "cloture" => "6", "nouveau" => "1", _ => value
            };
            return new(kind == "close" ? "status" : kind, match.Groups["id"].Value, match.Groups["current"].Success, value);
        }
        // Unrecognized write-like instructions never become another operation or a model-selected mutation.
        return Regex.IsMatch(text, @"^(?:ferm|cl[oô]tur|clos\b|clore|comment(?:e|é)|ajout|publi|affect|assign|attribu|chang|modifi|met\b|mets\b|mettr|pass|cr[ée][ée]|document|propos|supprim|purg|effac|r[ée]ouvr|r[ée]sou)[\w-]*\b", CommandOptions)
            ? new("clarify", Message: "Précisez une action et un ticket. Par exemple « Ferme le ticket #42 », « Commente le ticket #42 : diagnostic terminé » ou « Mets la priorité du ticket #42 à haute ».")
            : new("search");
    }

}
