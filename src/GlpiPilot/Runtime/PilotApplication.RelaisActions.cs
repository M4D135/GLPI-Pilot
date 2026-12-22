using System.Text.Json;
using System.Text.RegularExpressions;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    internal sealed record RelaisCommand(string Kind, string Id = "", bool FromConversation = false, string Value = "", string Message = "");
    private sealed record RelaisActionProof(string Token, string Installation, string Scope);
    private RelaisActionProof? _relaisActionProof;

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

    private async Task<(TicketReference Ticket, string Title, string Scope)> VerifyRelaisActionTicketAsync(string id, string installation, string expectedScope, CancellationToken ct)
    {
        if (SessionLocked || IsFileSource || IsTestMode || IsCachedSource || IsHistorical || installation != ObjectIdentity.Installation(Settings.PortalUrl))
            throw new InvalidOperationException("Pour préparer une action, ouvrez la session GLPI en direct sur cette installation.");
        var found = await Browser.SearchRelaisLiveAsync(Settings.Copy(), new RelaisLiveQuery(TicketId: id), null, ct);
        if (found.Total != 1 || found.Rows.Count != 1 || found.Rows[0].Id != id || string.IsNullOrEmpty(found.Scope)
            || expectedScope.Length > 0 && found.Scope != expectedScope)
            throw new InvalidOperationException("Ce ticket ou le périmètre de la session GLPI n’a pas pu être confirmé.");
        var row = found.Rows[0];
        return (WorkValidateReference(new(id, row.Url)), row.Title, found.Scope);
    }

    private async Task<object?> RelaisPrepareActionAsync(JsonElement args, CancellationToken ct)
    {
        // « Note que … » speaks to the memory, not to a ticket.
        if (await SpeaksToMemoryAsync(args, ct)) return new { state = "search", message = "" };
        var command = ParseRelaisCommand(Text(args, "question", 2000));
        if (command.Kind is "search" or "clarify") return new { state = command.Kind, message = command.Message };
        var id = command.Id; var scope = "";
        if (command.FromConversation)
        {
            var conversation = Text(args, "conversationId", 100);
            if (conversation.Length > 0) { id = RelaisSingleTicket(conversation); scope = RelaisConversationScope(conversation); }
            if (id.Length == 0 || scope.Length == 0) return new { state = "clarify", message = "Indiquez le numéro du ticket. La conversation doit désigner une seule fiche vérifiée pour utiliser « ce ticket »." };
        }
        if (Flag(args, "inspectOpen") && Text(args, "expectedTicketId", 20) != id)
            return new { state = "clarify", message = "La cible du formulaire a changé. Indiquez à nouveau le numéro du ticket." };
        var installation = Text(args, "installation", 2048);
        var target = await VerifyRelaisActionTicketAsync(id, installation, scope, ct);
        string ticketKey;
        // The person may be writing a note on another ticket of the same document: each takes its turn, and neither is lost.
        using (await _lanes.JoinAsync(ct).ConfigureAwait(false))
        {
            var doc = WorkDocument().Copy();
            ticketKey = WorkplaceStore.Remember(doc, target.Ticket, target.Title, open: false).Key; WorkSave(doc);
        }
        var input = JsonSerializer.SerializeToElement(new { ticketKey, openTicket = !Flag(args, "inspectOpen") });
        await InspectWorkFormsAsync(input, ct, Flag(args, "inspectOpen") ? "" : command.Kind);
        var candidates = _workplaceCandidates.Values.Where(c => c.Adapter.Kind == command.Kind).ToArray();
        if (candidates.Length == 0)
            return new { state = "form", ticketKey, ticketId = id, message = "Affichez le formulaire de cette action dans la fiche GLPI, puis relisez-le ici. Vérifiez que le profil connecté possède les droits nécessaires." };
        var value = command.Value;
        TicketActionCandidate candidate;
        if (TicketActionService.UsesChoices(command.Kind))
        {
            var matches = candidates.SelectMany(c => c.Choices.Where(choice => choice.Value == value ||
                DashboardService.Normalize(choice.Label) == DashboardService.Normalize(value)).Select(choice => (c, choice))).ToArray();
            if (matches.Length != 1) return new { state = "clarify", ticketKey, ticketId = id,
                message = "Précisez un choix unique proposé par GLPI pour ce ticket : " + string.Join(", ", candidates.SelectMany(c => c.Choices).Select(o => o.Label).Distinct().Take(30)) };
            (candidate, var choice) = matches[0]; value = choice.Value;
        }
        else
        {
            if (candidates.Length != 1) return new { state = "form", ticketKey, ticketId = id, message = "Plusieurs formulaires correspondent. Affichez uniquement celui à utiliser, puis relisez-le ici." };
            candidate = candidates[0];
        }
        var request = JsonSerializer.SerializeToElement(new { ticketKey, adapterKey = candidate.Adapter.Key, value });
        var preview = (TicketActionPreview)(await PrepareWorkActionAsync(request, ct))!;
        _relaisActionProof = new(preview.Token, installation, target.Scope);
        return new { state = "preview", ticketKey, ticketId = id, preview, message = "Vérifiez la fiche et les champs transmis avant de confirmer." };
    }
}
