using System.Globalization;

namespace GlpiPilot.Core;

/// <summary>The value each row is sorted by, read once. Reading a date at every comparison takes seconds on a large list.</summary>
internal sealed class PreviewSortKeys
{
    private static readonly string[] Levels = { "tres basse", "basse", "moyenne", "haute", "tres haute", "majeure" };
    private readonly Dictionary<int, decimal>? _values;
    private readonly ExtractionResult _source;
    private readonly CultureInfo _culture;
    private readonly int _column;
    public bool Descending { get; }

    public PreviewSortKeys(ExtractionResult source, IReadOnlyList<int> rows, PreviewSortRule rule, CultureInfo culture, CancellationToken ct)
    {
        _source = source; _culture = culture; _column = rule.Column; Descending = rule.Descending;
        var levels = rule.Type == "text" && IsLevelColumn(source, rule.Column);
        if (rule.Type == "text" && !levels) return;
        _values = new(rows.Count);
        for (var position = 0; position < rows.Count; position++)
        {
            if ((position & 1023) == 0) ct.ThrowIfCancellationRequested();
            var value = PreviewTransform.Cell(source.Rows[rows[position]], rule.Column);
            if (levels) { var level = Level(value); if (level >= 0) _values[rows[position]] = level; }
            else if (rule.Type == "number") { if (PreviewTransform.Numeric(value, culture, out var number)) _values[rows[position]] = number; }
            else if (PreviewTransform.Date(value, culture, out var date)) _values[rows[position]] = date.Ticks;
        }
    }

    public bool IsKnown(int row) => _values?.ContainsKey(row) ?? !string.IsNullOrWhiteSpace(Text(row));
    public int Compare(int left, int right) => _values is null
        ? _culture.CompareInfo.Compare(Text(left), Text(right), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace)
        : _values[left].CompareTo(_values[right]);

    /// <summary>What a click on a column title should compare, from the values the column really holds.</summary>
    public static string DetectType(ExtractionResult source, int column, CultureInfo culture)
    {
        int seen = 0, numbers = 0, dates = 0;
        foreach (var row in source.Rows)
        {
            var value = PreviewTransform.Cell(row, column);
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (PreviewTransform.Numeric(value, culture, out _)) numbers++;
            else if (value.Length <= 40 && PreviewTransform.Date(value, culture, out _)) dates++;
            if (++seen == 200) break;
        }
        // One odd value must not turn a date column into text; it goes last instead.
        return seen == 0 ? "text" : numbers * 10 >= seen * 9 ? "number" : dates * 10 >= seen * 9 ? "date" : "text";
    }

    /// <summary>A leading zero, a sign or more digits than Excel keeps mean a reference (phone, serial number), not a quantity.</summary>
    public static object? ExcelValue(string value, string type, CultureInfo culture)
    {
        if (type == "date") return PreviewTransform.Date(value, culture, out var date) ? date : null;
        if (type != "number" || !PreviewTransform.Numeric(value, culture, out var number)) return null;
        var text = value.Trim();
        return text.Count(char.IsAsciiDigit) > 15 || text.StartsWith('+') || text.Length > 1 && text[0] == '0' && char.IsAsciiDigit(text[1]) ? null : number;
    }

    private string Text(int row) => PreviewTransform.Cell(_source.Rows[row], _column);
    private static int Level(string value) => Array.IndexOf(Levels, SearchText.Fold(value.Trim()));

    /// <summary>Priorities have an order of their own: alphabetical order puts « Basse » before « Haute » before « Moyenne ».</summary>
    private static bool IsLevelColumn(ExtractionResult source, int column)
    {
        var seen = 0;
        foreach (var row in source.Rows)
        {
            var value = PreviewTransform.Cell(row, column);
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (Level(value) < 0) return false;
            if (++seen == 200) break;
        }
        return seen > 0;
    }
}
