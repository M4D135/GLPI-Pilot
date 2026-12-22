using System.Buffers;
using System.Globalization;
using System.Text;

namespace GlpiPilot.Core;

/// <summary>
/// Finds text as a person reads it: without accents or capitals, and with grouped digits read as one number.
/// Cells are folded into one reused buffer. A cached folded copy would double the memory of a large list.
/// </summary>
public sealed class SearchText : IDisposable
{
    private static readonly char[] Table = Enumerable.Range(0, 0x250).Select(code => FoldSlow((char)code)).ToArray();
    private readonly string[] _words;
    private readonly bool[] _found;
    private char[] _buffer = ArrayPool<char>.Shared.Rent(512);

    public SearchText(string? query)
    {
        var term = (query ?? "").Trim();
        // Quotes ask for the exact words in that order. A pasted line break does too.
        var quoted = term.Length > 2 && (term[0] == '"' && term[^1] == '"' || term[0] == '«' && term[^1] == '»');
        if (quoted) term = term[1..^1].Trim();
        if (term.Length > 0 && !char.IsAsciiDigit(term[0]) && TicketNumber.TryParse(term, out var number)) _words = [number];
        else if (quoted || term.Contains('\n')) _words = [Fold(term)];
        else _words = Words(Fold(term)).Distinct(StringComparer.Ordinal).ToArray();
        _found = new bool[_words.Length];
    }

    public bool IsEmpty => _words.Length == 0;

    /// <summary>Every word must be present, in any cell of the row.</summary>
    public bool Matches(string[]? cells, CancellationToken ct = default)
    {
        if (_words.Length == 0) return true;
        if (cells is null) return false;
        Array.Clear(_found);
        var missing = _words.Length;
        for (var column = 0; column < cells.Length; column++)
        {
            if ((column & 31) == 0) ct.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(cells[column])) continue;
            var text = FoldInto(cells[column], ref _buffer);
            for (var word = 0; word < _words.Length; word++)
            {
                if (_found[word] || text.IndexOf(_words[word], StringComparison.Ordinal) < 0) continue;
                _found[word] = true;
                if (--missing == 0) return true;
            }
        }
        return false;
    }

    public static bool Contains(string? text, string? expected)
    {
        var wanted = WithoutHash(Fold((expected ?? "").Trim()));
        return wanted.Length == 0 || Fold(text ?? "").Contains(wanted, StringComparison.Ordinal);
    }

    public static string Fold(string text)
    {
        var buffer = ArrayPool<char>.Shared.Rent(Math.Max(16, text.Length * 2));
        try { return new string(FoldInto(text, ref buffer)); }
        finally { ArrayPool<char>.Shared.Return(buffer); }
    }

    public void Dispose()
    {
        ArrayPool<char>.Shared.Return(_buffer);
        _buffer = [];
    }

    /// <summary>A lone letter or digit is found in every row: it stays with the word before it (« Site A », « Bâtiment 2 »).</summary>
    private static List<string> Words(string folded)
    {
        var words = new List<string>();
        foreach (var word in folded.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(WithoutHash))
            if (word.Length == 1 && words.Count > 0) words[^1] += " " + word; else words.Add(word);
        return words;
    }

    private static string WithoutHash(string word) => word.Length > 1 && word[0] == '#' && char.IsAsciiDigit(word[1]) ? word[1..] : word;

    private static ReadOnlySpan<char> FoldInto(string text, ref char[] buffer)
    {
        if (buffer.Length < text.Length * 2)
        {
            ArrayPool<char>.Shared.Return(buffer);
            buffer = ArrayPool<char>.Shared.Rent(text.Length * 2);
        }
        var length = 0;
        var group = 0; // Digits since the last break; -1 once a run is too long to be grouped.
        for (var index = 0; index < text.Length; index++)
        {
            var source = text[index];
            if (source is >= '\u0300' and <= '\u036F') continue;
            var value = source < Table.Length ? Table[source] : FoldSlow(source);
            if (char.IsAsciiDigit(value)) group = group is < 0 or 3 ? -1 : group + 1;
            else if (value == ' ' && group > 0 && IsThreeDigits(text, index + 1)) { group = 0; continue; }
            else group = 0;
            buffer[length++] = value;
            if (source is 'œ' or 'Œ' or 'æ' or 'Æ') buffer[length++] = 'e';
        }
        return buffer.AsSpan(0, length);
    }

    private static bool IsThreeDigits(string text, int start) => start + 3 <= text.Length && char.IsAsciiDigit(text[start])
        && char.IsAsciiDigit(text[start + 1]) && char.IsAsciiDigit(text[start + 2]) && (start + 3 == text.Length || !char.IsAsciiDigit(text[start + 3]));

    private static char FoldSlow(char value)
    {
        switch (value)
        {
            case '\n': return '\n';
            case '\u2019' or '\u02BC': return '\'';
            case 'œ' or 'Œ': return 'o';
            case 'æ' or 'Æ': return 'a';
        }
        if (char.IsWhiteSpace(value)) return ' ';
        if (char.IsSurrogate(value)) return value;
        var decomposed = value.ToString().Normalize(NormalizationForm.FormD);
        return char.ToLower(decomposed.Length > 0 ? decomposed[0] : value, CultureInfo.InvariantCulture);
    }
}
