using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

/// <summary>What the model of a pack writes when a technician asks for a text, at the door of the Assistant page. A person reads it: no mark tells a good
/// mail from a bad one. One request a line, ⏎ for a new line; « &gt; » before a request changes the text just written.</summary>
internal static class ExamTexts
{
    internal static async Task RunAsync(Func<string, object?, Task<JsonElement>> call, string file, int part, int parts, string output, Action<string> say)
    {
        // A change goes with the text it changes: both are asked on the same computer.
        var groups = new List<List<string>>();
        foreach (var line in (await File.ReadAllLinesAsync(file)).Select(line => line.Trim()).Where(line => line.Length > 0 && line[0] != '#'))
            if (line[0] == '>' && groups.Count > 0) groups[^1].Add(line[1..].Trim()); else groups.Add([line]);
        var written = new List<object>();
        foreach (var group in groups.Where((_, index) => index % parts == part - 1))
        {
            var draft = "";
            foreach (var request in group.Select(line => line.Replace("⏎", "\n", StringComparison.Ordinal)))
            {
                var clock = Stopwatch.StartNew();
                string text, mark = "", talk = "";
                try
                {
                    var answer = await call("assistant.ask", new { question = request, requestId = Guid.NewGuid().ToString("N"), memory = false, history = false, rerank = true, reasoning = "balanced", draft });
                    string Said(string name) => answer.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
                    (text, mark, talk) = (Said("message"), string.Join(' ', Said("mark"), Said("notice")).Trim(), Said("talk"));
                }
                catch (Exception error) { text = "ERREUR : " + error.Message; }
                say(string.Create(CultureInfo.InvariantCulture, $"{clock.Elapsed.TotalSeconds:0.0} s · {(talk == "text" ? "texte" : "autre voie")}"));
                Console.WriteLine("    demande : " + request.ReplaceLineEndings("⏎") + (draft.Length > 0 ? "   (sur le texte précédent)" : ""));
                Console.WriteLine("    rendu   : " + text.ReplaceLineEndings("⏎"));
                Console.WriteLine("    mention : " + mark);
                written.Add(new { demande = request, texte = text, mention = mark, voie = talk, secondes = Math.Round(clock.Elapsed.TotalSeconds, 1) });
                await File.WriteAllTextAsync(output, JsonSerializer.Serialize(written, ExamSummary.Plain));
                draft = talk == "text" ? text : draft;
            }
        }
        say(written.Count + " textes demandés");
    }
}
