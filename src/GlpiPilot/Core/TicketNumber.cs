namespace GlpiPilot.Core;

/// <summary>One ticket number has several spellings: 48391, 48 391, #48391, n° 48 391. Only the digits identify it.</summary>
public static class TicketNumber
{
    private static readonly string[] Prefixes = { "ticket", "#", "n°", "nº", "no.", "no" };

    public static bool TryParse(string? text, out string number)
    {
        number = "";
        var rest = (text ?? "").AsSpan().Trim();
        foreach (var prefix in Prefixes)
            if (rest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) rest = rest[prefix.Length..].TrimStart();
        Span<char> digits = stackalloc char[18];
        int count = 0, group = 0;
        var grouped = false;
        foreach (var character in rest)
        {
            if (char.IsWhiteSpace(character))
            {
                // Spaces only separate thousands. A phone number is not a ticket.
                if (group is 0 or > 3 || grouped && group != 3) return false;
                grouped = true; group = 0;
                continue;
            }
            if (!char.IsAsciiDigit(character) || count == digits.Length) return false;
            group++;
            if (count == 0 && character == '0') continue; // Leading zeroes do not change the ticket.
            digits[count++] = character;
        }
        if (grouped && group != 3) return false;
        if (count == 0) return false;
        number = new string(digits[..count]);
        return true;
    }

    public static bool Same(string? text, string number) => TryParse(text, out var found) && found == number;
}
