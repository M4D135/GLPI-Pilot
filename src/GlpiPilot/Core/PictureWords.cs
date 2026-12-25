using System.IO;
using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>The words of a picture pasted in a question: the capture of an error message, most often. Windows reads them on this computer.
/// The picture is kept nowhere and no model receives it; its words only fill the box, where the person reads them again before they send anything.</summary>
internal static partial class PictureWords
{
    /// <summary>In characters of base 64: what one message of the page may carry, with room for the rest of it.</summary>
    internal const int Heaviest = 4_000_000;

    // One picture at a time: a second paste waits for the first, which takes from one to three seconds.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    internal static async Task<string> ReadAsync(string encoded, CancellationToken ct)
    {
        var picture = Picture(encoded);
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try { return Tidy(await RelaisDocumentOcr.ReadPictureAsync(picture, ct).ConfigureAwait(false)); }
        finally { Gate.Release(); }
    }

    /// <summary>The page sends a PNG or a JPEG, whatever was pasted. Nothing else goes to the reader of Windows.</summary>
    internal static byte[] Picture(string encoded)
    {
        ReadOnlySpan<byte> png = [0x89, 0x50, 0x4E, 0x47], jpeg = [0xFF, 0xD8, 0xFF];
        var bytes = new byte[encoded.Length / 4 * 3 + 3];
        ReadOnlySpan<byte> read = Convert.TryFromBase64String(encoded, bytes, out var length) ? bytes.AsSpan(0, length) : [];
        return read.StartsWith(png) || read.StartsWith(jpeg) ? read.ToArray() : throw new InvalidDataException("Cette image n’a pas pu être lue.");
    }

    /// <summary>What was read, without the buttons of the window, with the error codes as Windows writes them and the small words that only an English
    /// reader confuses.</summary>
    internal static string Tidy(string read)
    {
        var lines = read.ReplaceLineEndings("\n").Split('\n').Select(line => Blank().Replace(line, " ").Trim()).Where(line => line.Any(char.IsLetterOrDigit)).ToList();
        // The cross that closes the window is read as a letter of its own.
        var said = lines.Where(line => (line.Length > 1 || char.IsDigit(line[0])) && !DashboardService.Normalize(line).Split(' ').All(Buttons.Contains)).ToList();
        var text = Article().Replace(string.Join('\n', said.Count > 0 ? said : lines), word => word.Value == "I" ? "l" : "à");
        return Code().Replace(text, code => "0x" + string.Concat(code.Groups[1].Value.Where(letter => letter != ' ').Select(Digit)));
    }

    /// <summary>A code holds digits and the letters A to F: any other letter is a digit that was misread.</summary>
    private static char Digit(char read) => read switch { 'O' or 'o' or 'Q' => '0', 'I' or 'l' or 'i' or '|' => '1', 'Z' or 'z' => '2', 'S' or 's' => '5', _ => read };

    private static readonly HashSet<string> Buttons = new(StringComparer.Ordinal)
    {
        "ok", "0k", "annuler", "fermer", "oui", "non", "reessayer", "ignorer", "appliquer", "suivant", "precedent", "terminer", "abandonner",
        "cancel", "close", "yes", "no", "retry", "ignore", "apply", "next", "back", "finish", "abort"
    };
    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)] private static partial Regex Blank();
    // A Windows that reads English only writes « Ie », « Ia », « Ies », « I'ordinateur » and « å » for « à ». None of them is a word, in either language.
    [GeneratedRegex(@"(?<!\w)(?:I(?=(?:es?|a)(?!\w)|['’][aeiouyhàâéèêëîïôûùœ])|å(?!\w))", RegexOptions.CultureInvariant)] private static partial Regex Article();
    // Eight digits, as Windows, Office and the updates write them. The reader sometimes puts a space between two of them: the code is then put together
    // again, unless one of its letters could be two different digits.
    [GeneratedRegex(@"(?<!\w)[0OoQ][xX×][ -]?([0-9A-Fa-fOoQIli|ZzSs]{8}|[0-9A-Fa-fOoQIl|](?: ?[0-9A-Fa-fOoQIl|]){7})(?!\w)", RegexOptions.CultureInvariant)] private static partial Regex Code();
}
