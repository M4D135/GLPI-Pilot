using System.Reflection;
using System.Text.RegularExpressions;
using GlpiPilot.Assistant;

/// <summary>.NET 10 compiles a few expressions into code that never ends, leaves its bounds or finds something else: an optional group that holds a lazy
/// counted loop is enough, and a question then waits forever. Every expression that the application compiles is run both ways on what people write.</summary>
internal static class ExpressionChecks
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(4);

    internal static int Check()
    {
        var messages = AssistantTextTable.Messages.SelectMany(message => new[] { message, WordRoots.Plain(message) }).Distinct(StringComparer.Ordinal).ToArray();
        List<string> wrong = [];
        var count = 0;
        foreach (var (name, made) in Compiled())
        {
            count++;
            // Never the one of the application itself: it has no limit, and would hold this check as well.
            var compiled = new Regex(made.ToString(), made.Options | RegexOptions.Compiled, Limit);
            var read = new Regex(made.ToString(), made.Options & ~RegexOptions.Compiled, Limit);
            foreach (var message in messages)
            {
                string? miss;
                try { miss = Found(compiled, message) == Found(read, message) ? null : "autre résultat"; }
                catch (Exception e) { miss = e.GetType().Name; }
                if (miss is null) continue;
                wrong.Add($"{name}, {miss} : {message[..Math.Min(90, message.Length)]}");
                break;
            }
        }
        if (count < 20) wrong.Add($"{count} expression(s) seulement : l’inventaire ne voit plus celles de l’application");
        return wrong.Count == 0 ? count : throw new InvalidOperationException("Expression(s) mal compilée(s) par .NET :\n" + string.Join('\n', wrong));
    }

    private static (int, int) Found(Regex regex, string message) => regex.Match(message) is { Success: true } match ? (match.Index, match.Length) : (-1, 0);

    private static IEnumerable<(string Name, Regex Made)> Compiled()
    {
        foreach (var type in typeof(TextRequest).Assembly.GetTypes().Where(type => !type.ContainsGenericParameters))
            foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!typeof(Regex).IsAssignableFrom(field.FieldType) && !typeof(IEnumerable<Regex>).IsAssignableFrom(field.FieldType)) continue;
                foreach (var made in field.GetValue(null) switch { Regex one => [one], IEnumerable<Regex> several => several, _ => [] })
                    // The source generator writes the same code as the compiler, in a class of its own.
                    if (made.Options.HasFlag(RegexOptions.Compiled) || made.GetType() != typeof(Regex)) yield return (type.Name + "." + field.Name, made);
            }
    }
}
