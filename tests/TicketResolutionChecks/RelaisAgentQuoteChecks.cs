using System.Text.RegularExpressions;
using GlpiPilot.Core;

// The live agent accepts a quote that only reflows whitespace, but always displays the exact source slice.
internal static class RelaisAgentQuoteChecks
{
    internal static Task Run()
    {
        var sources = new[] { new RelaisAgentCitation("S3", "Ticket #42 · Solution", "Remplacer le galet.\nRelancer  l’impression.", "42", "https://glpi.invalid/ticket/42") };
        static string Answer(string source, string quote) => """{"answer":"Changez le galet.","source":"__S__","quote":"__Q__"}""".Replace("__S__", source).Replace("__Q__", quote);
        Require(RelaisAgentProtocol.VerifiedAnswer(Answer("S3", "le galet. Relancer l’impression"), sources)
            == "Changez le galet.\n\n« le galet.\nRelancer  l’impression » [S3]", "A whitespace reflow was rejected or the displayed quote is not the exact source slice.");
        Require(RelaisAgentProtocol.VerifiedAnswer(Answer("S3", "Remplacer le galet."), sources)?.EndsWith("« Remplacer le galet. » [S3]", StringComparison.Ordinal) == true, "An exact quote was rejected.");
        var repeated = new[] { sources[0] with { Text = "Redémarrer. Redémarrer." } };
        Require(RelaisAgentProtocol.VerifiedAnswer(Answer("S3", "Redémarrer."), repeated) is not null, "An exact repeated quote must stay accepted as before.");
        var ambiguous = new[] { sources[0] with { Text = "Vider le cache.\nVider  le cache." } };
        Require(RelaisAgentProtocol.VerifiedAnswer(Answer("S3", "Vider le\\ncache."), ambiguous) is null, "A reflowed quote matching two places was accepted.");
        Require(RelaisAgentProtocol.VerifiedAnswer(Answer("S3", "Supprimer le port"), sources) is null, "An invented quote was accepted.");
        Require(RelaisAgentProtocol.VerifiedAnswer(Answer("S9", "Remplacer le galet."), sources) is null, "An unknown source was accepted.");
        // What the instructions show the model is a decision the application accepts, and every request of the examples is taken as it is.
        var shown = Regex.Matches(RelaisAgentProtocol.Tools, "« (?<asked>[^»]+) » → (?<move>\\{[^}]+\\})");
        Require(shown.Count >= 6, "The examples of decisions are missing from the instructions.");
        foreach (Match example in shown)
        {
            var move = RelaisAgentProtocol.ParseMove(example.Groups["move"].Value);
            Require(move == RelaisAgentProtocol.RespectExplicitCriteria(move, example.Groups["asked"].Value), "An example contradicts the status its request names: " + example.Value);
        }
        return Task.CompletedTask;
    }

    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
