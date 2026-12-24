using System.Text.RegularExpressions;

namespace GlpiPilot.Core;

/// <summary>The characters that a screen does not show: a ticket can hide an order between them, or turn the direction of its reading.</summary>
internal static class HiddenCharacters
{
    // The format characters, the variation selectors, and the tags of plane 14, which copy the whole alphabet without showing it.
    private static readonly Regex Hidden = new(@"[\p{Cf}\uFE00-\uFE0F]|\uDB40[\uDC00-\uDDEF]", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static string Removed(string text) => Hidden.Replace(text, "");
}
