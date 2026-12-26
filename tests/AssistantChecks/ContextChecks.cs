using System.Text.RegularExpressions;
using GlpiPilot.Assistant;

internal static class ContextChecks
{
    internal static async Task RunAsync(string folder, Action<string, bool, string> check)
    {
        const string Locked = "Mon compte Windows est verrouillé et je ne peux plus ouvrir ma session.";
        const string Profile = "Mon profil utilisateur Windows local est corrompu, le diagnostic est confirmé et la sauvegarde vérifiée.";
        const string Account = "Vérifiez le verrouillage du compte dans la console Active Directory.";
        const string Socket = "La prise murale du bureau ne fonctionne plus, le voyant réseau reste éteint.";
        const string Panel = "La prise murale est raccordée au port 14 du panneau de brassage B2, le voyant reste éteint.";
        const string Cable = "Testez la prise murale avec un autre câble réseau.";
        await Pair("fichier", Locked, Account, Profile, "Effacez le fichier NTUSER.DAT corrompu dans le profil local et recréez le profil utilisateur.", "NTUSER.DAT");
        await Pair("profil", Locked, Account, Profile, "Supprimez le profil utilisateur local endommagé puis recréez-le.", "Supprimez le profil");
        await Pair("brassage", Socket, Cable, Panel, "Vérifiez le câble sur le port 14 du panneau de brassage B2.", "port 14");

        await Pair("autre-baie", Panel.Replace("B2", "C4", StringComparison.Ordinal), Cable, Panel,
            "Vérifiez le câble sur le port 14 du patch panel B2.", "panel B2");
        await Pair("operation", "La mise à jour Windows échoue avec le code 0x80070005.", "Relancez la recherche de mises à jour dans Windows Update.",
            "La signature Outlook ne peut pas être enregistrée, erreur 0x80070005.", "Corrigez les droits du dossier des signatures Outlook.", "signatures Outlook");

        const string change = "Supprimez le profil utilisateur corrompu.";
        foreach (var missing in new[] { "aucune sauvegarde vérifiée", "pas de copie validée", "sauvegarde vérifiée ?" })
            check("une sauvegarde incertaine ne suffit pas · " + missing,
                !new RemedyContext("Profil local corrompu, " + missing, Access.Technician).Fits(change), "");
        check("le mode demandeur ne reçoit pas une suppression de profil",
            !new RemedyContext(Profile, Access.Requester).Fits(change), "");
        check("un port de service conserve son numéro",
            new RemedyContext("Le portail refuse la connexion.", Access.Technician).Fits("Vérifiez le port 443."), "");

        async Task Pair(string name, string general, string useful, string specific, string local, string marker)
        {
            // Both tickets share the symptom. Only one includes a diagnosis or location for the old machine.
            var (store, installation) = await RelaisQualityChecks.OpenAsync(Path.Combine(folder, "contexte-" + name), new([
                new("1", name, general, "Support", general, [], useful, 1),
                new("2", name, general, "Support", specific, [], local, 2)
            ], []));
            foreach (var write in new[] { false, true })
            foreach (var confirmed in new[] { false, true })
            {
                var views = new List<AnswerView>();
                var messages = new List<string>();
                var reply = await AssistantAnswer.AskAsync(store, new(installation, confirmed ? specific : general, Access.Technician), new()
                {
                    Early = messages.Add, Written = messages.Add, Drawn = views.Add,
                    Write = write ? (_, text, _, show) =>
                    {
                        // A writer that repeats every remedy it is given, including the irrelevant one if it got through.
                        var cases = Regex.Matches(text, @"\[([A-Z])\][\s\S]*?\nRéglé par : ([^\n]+)");
                        var answer = "UTILES : " + string.Join(", ", cases.Select(match => match.Groups[1].Value))
                            + "\n" + string.Join('\n', cases.Select(match => match.Groups[2].Value + " [" + match.Groups[1].Value + "]"));
                        show?.Invoke(answer + "\n");
                        return Task.FromResult(answer);
                    } : null
                }, "balanced", CancellationToken.None);
                var label = name + (write ? " avec rédaction" : " sans modèle");
                bool Local(string text) => text.Contains(marker, StringComparison.OrdinalIgnoreCase);
                var sources = reply.View.Gestures.SelectMany(gesture => gesture.Sources).Select(source => source.Ticket).ToList();
                if (confirmed)
                    check(label + " · le contexte confirmé permet de citer le bon précédent", sources.Contains("2") && Local(reply.Answer.Message), reply.Answer.Message);
                else
                {
                    var drafts = messages.Concat(views.SelectMany(view => view.Gestures).SelectMany(gesture => gesture.Steps));
                    check(label + " · aucun geste propre à un autre poste pendant l’attente", !drafts.Any(Local), string.Join(" / ", drafts.Where(Local)));
                    check(label + " · le conseil général reste seul après contrôle", sources.Contains("1") && !sources.Contains("2") && reply.View.Others.All(item => item.Ticket != "2") && !Local(reply.Answer.Message), reply.Answer.Message);
                }
            }
        }
    }
}
