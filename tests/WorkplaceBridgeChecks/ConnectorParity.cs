#if GLPI_PILOT_RUST
namespace GlpiPilot.Core;

// Test assembly only. Use the actual private builders, not a reconstruction in JS.
public sealed partial class BrowserService
{
    internal static Task CheckConnectorPairs()
    {
        int count = 0;
        int[][] shapes = [[], [0], [1, 1], [0, 1, 1, 0], [1, 1, 2, 2, 1], [0, 0, 1, 1, 0, 3, 3, 0]];
        foreach (var groups in shapes)
        foreach (string value in new[] { "", "Cœur d’été", "100% & remise +", "clé=été#1?/", "😀 東京", "a[b] ~!'()*", "A\tB\nC", "AND NOT" })
        foreach (int start in new[] { 0, 25, 1000, 999999 })
        foreach (bool option in new[] { false, true })
        {
            var criteria = groups.Select((g, i) => new LiveCriterion(i % 2 == 0 ? "12" : "19",
                i % 2 == 0 ? "contains" : "lessthan", value, i % 2 == 0 ? "OR" : "AND NOT", Group: g)).ToList();
            if (!LiveSearchPairsReference(criteria, start, option).SequenceEqual(LiveSearchPairs(criteria, start, option)))
                throw new InvalidOperationException("Different GLPI live search parameters");
            if (!IndexSearchPairsReference(criteria, start, option).SequenceEqual(IndexSearchPairs(criteria, start, option)))
                throw new InvalidOperationException("Different GLPI index parameters");
            count += 2;
        }
        Console.WriteLine($"PASS {count} C# / Rust GLPI query comparisons");
        return Task.CompletedTask;
    }

    internal static Task CheckConnectorIdentity()
    {
        static (bool Accepted, string Value) Evaluate(Func<string?, string> read, string? text)
        {
            try { return (true, read(text)); }
            catch (InvalidOperationException ex) { return (false, ex.Message); }
        }
        string?[] examples = [null, "", "0", "000", "00042", "  42 ", "+1", "-1", "#42", "ticket 42", "12 34",
            "1  234", "1\u00a0234", "1\u202f234", "1\u2007234", "1\t234", "１２", "٤٢", "1.2", "1234 567", "42\0",
            "18446744073709551615", "18446744073709551616", new string('0', 63) + "1", new string('0', 64) + "1"];
        foreach (string? text in examples)
            if (Evaluate(TicketReferenceResolver.NormalizeId, text) != Evaluate(TicketReferenceResolver.ReadId, text))
                throw new InvalidOperationException("Different strict ticket ID validation");

        const string list = "https://read.invalid/site/front/ticket.php";
        const string form = "https://read.invalid/site/front/ticket.form.php?id=";
        var settings = new AppSettings { PortalUrl = list };
        var ticket = ValidateTicketReference(new("00042", form + "042"), settings);
        if (ticket.Id != "42" || ticket.Url != form + "42" || !TicketUrlMatches(ticket.Url, ticket, out _))
            throw new InvalidOperationException("Ticket normalization");
        string[] invalid = [form + "43", form + "ticket%2042", form + "42&id=43", form + "42&action=update",
            form.Replace("read.invalid", "other.invalid") + "42", form.Replace("/site/", "/other/") + "42"];
        foreach (string url in invalid)
        {
            try { ValidateTicketReference(new("42", url), settings); }
            catch (InvalidOperationException) { continue; }
            throw new InvalidOperationException("Unproven GLPI ticket accepted");
        }
        Console.WriteLine($"PASS {examples.Length} strict ID comparisons and {invalid.Length} invalid ticket targets");
        return Task.CompletedTask;
    }
}
#endif
