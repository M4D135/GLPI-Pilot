using GlpiPilot.Runtime;

// Every native GLPI ticket status can be named in a status command; an ambiguous "en cours" stays raw.
internal static class RelaisStatusChecks
{
    internal static IReadOnlyList<(string, Func<Task>)> Create() => [
        ("Relais actions: the six GLPI statuses, including assigned and planned, map to their native codes", () =>
        {
            foreach (var (question, value) in new[]
            {
                ("Passe le ticket #42 en nouveau", "1"),
                ("Passe le ticket #42 en attribué", "2"),
                ("Passe le ticket #42 en cours (attribué)", "2"),
                ("Mets le statut du ticket 42 à « En cours (Attribué) »", "2"),
                ("Passe le ticket #42 en planifié", "3"),
                ("Passe le ticket #42 au statut Planifié", "3"),
                ("Change le statut du ticket 42 en en cours (planifié)", "3"),
                ("Passe le ticket #42 en attente", "4"),
                ("Passe le ticket #42 en résolu", "5"),
                ("Passe le ticket #42 en clos", "6"),
                ("Passe le ticket #42 en cours", "cours")
            })
            {
                var parsed = PilotApplication.ParseRelaisCommand(question);
                if (parsed.Kind != "status" || parsed.Id != "42" || parsed.Value != value)
                    throw new InvalidOperationException(question + " → " + parsed.Kind + " " + parsed.Id + " " + parsed.Value);
            }
            return Task.CompletedTask;
        })
    ];
}
