using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace GlpiPilot.Core;

/// <summary>A bounded, value-only copy. No file name, archive member, metadata or formula is retained for export.</summary>
internal sealed class RelaisFileTable
{
    private const int MaxInput = 16 * 1024 * 1024, MaxCells = 1_000_000, MaxRows = 100_000, MaxColumns = 256, MaxCell = 32767;
    private const string SheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string OfficeNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string TooLarge = "Limites de la copie dépassées. Maximum 16 Mio en entrée, 100 000 lignes, 256 colonnes, un million de cellules et 32 767 caractères par cellule.";
    private const string BadBook = "Ce classeur n’est pas un XLSX pris en charge. Vérifiez la feuille visible et les limites de taille.";
    private const string BadText = "Texte illisible ou tableau mal formé. Vérifiez le séparateur, les guillemets et l’encodage.";
    private readonly string[][] _rows;
    private readonly string[] _headers;
    internal string[] Headers => (string[])_headers.Clone();
    internal int RowCount => _rows.Length;
    internal int[] SuggestedColumns { get; }
    internal bool Tabular { get; }
    internal string[] Warnings { get; }

    private sealed class Data
    {
        internal readonly List<string[]> Rows = [];
        internal readonly List<string> Notices = [];
        internal int Width;
        private int _characters;
        internal void Add(string[] row)
        {
            Width = Math.Max(Width, row.Length);
            if (Width > MaxColumns || Rows.Count > MaxRows || (Rows.Count + 1) * Width > MaxCells)
                throw new InvalidDataException(TooLarge);
            foreach (var value in row)
            {
                if (value.Length > MaxCell || (_characters += value.Length) > MaxInput) throw new InvalidDataException(TooLarge);
                XmlConvert.VerifyXmlChars(value);
            }
            Rows.Add(row);
        }
    }

    private RelaisFileTable(Data data, bool tabular, CancellationToken ct)
    {
        Tabular = tabular;
        if (data.Rows.Count == 0 || data.Width == 0) throw new InvalidDataException("Aucune donnée lisible dans cette entrée.");
        if (!tabular && data.Rows.Count > MaxRows) throw new InvalidDataException(TooLarge);
        _headers = tabular ? Enumerable.Range(0, data.Width).Select(i =>
            i < data.Rows[0].Length && !string.IsNullOrWhiteSpace(data.Rows[0][i]) ? data.Rows[0][i] : ColumnName(i)).ToArray() : ["Texte"];
        _rows = data.Rows.Skip(tabular ? 1 : 0).ToArray();
        if (tabular) data.Notices.Add("La première ligne sert d’en-tête. Les colonnes masquées sont vidées et renommées dans la copie.");
        data.Notices.Add("La détection des coordonnées et identifiants est indicative. Les noms, adresses et détails indirectement identifiants peuvent subsister dans le texte libre. Vérifiez la copie.");
        Warnings = data.Notices.ToArray();
        var suggested = new List<int>();
        for (var c = 0; c < data.Width; c++)
        {
            ct.ThrowIfCancellationRequested();
            var name = new string(_headers[c].Normalize(NormalizationForm.FormD).Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray());
            if (SensitiveHeader.IsMatch(name) || HasPrivateText(_headers[c]) ||
                tabular && _rows.Take(100).Any(row => c < row.Length && HasPrivateText(row[c]))) suggested.Add(c);
        }
        SuggestedColumns = suggested.ToArray();
    }

    private static string ColumnName(int i) => "Colonne " + (i + 1).ToString(CultureInfo.InvariantCulture);
    private static Regex Pattern(string expression) => new(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(300));
    private static readonly Regex SensitiveHeader = Pattern(@"(?:^|[^\p{L}\d])(?:nom|prenom|name|full\s*name|first\s*name|last\s*name|surname|identite|demandeur|requester|utilisateur|username|user|login|auteur|author|client|contact|technicien|matricule|identifiant|adresse|address|rue|ville|code postal|postal code|telephone|tel|mobile|portable|phone|fax|courriel|e[- ]?mail|mail|ip[v46]?|mac|hostname|poste|numero de serie|serial|password|mot de passe|secret|token|jeton|iban|nir|securite sociale|date de naissance|birthdate)(?:$|[^\p{L}\d])");
    private static readonly Regex PrivateText = Pattern(
        @"(?<![\p{L}\p{N}._%+!-])[\p{L}\p{N}._%+!'-]{1,256}@[\p{L}\p{N}._-]{1,255}" +
        @"|\b[A-Z]{2}\d{2}(?:[ -]?[A-Z0-9]){11,30}\b" +
        @"|(?<![\dA-F])(?:[\dA-F]{2}[:-]){5}[\dA-F]{2}(?![\dA-F])" +
        @"|(?<!\d)(?:\d{1,3}\.){3}\d{1,3}(?!\d)" +
        @"|(?<!\d)(?:\+|00)?(?:\d[ \u00a0\u202f()./-]{0,3}){7,18}\d(?!\d)" +
        @"|[A-Z]:[\\/](?:Users|Utilisateurs)[\\/][^\\/\r\n]+" +
        @"|\b(?:password|mot de passe|secret|token|jeton|api[_ -]?key)\s*[:=]\s*[^\s;,]+");
    private static readonly Regex Ip6 = Pattern(@"(?<![\da-f:])[\da-f:]{2,45}(?:%[\w.-]+)?(?![\da-f:])");
    private static bool IsIp6(string text) => text.Contains(':') && IPAddress.TryParse(text, out var address)
        && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6;
    private static bool HasPrivateText(string text) => PrivateText.IsMatch(text) ||
        text.Contains(':') && Ip6.Matches(text).Any(match => IsIp6(match.Value));
    private static string Clean(string text)
    {
        if (text.Contains(':')) text = Ip6.Replace(text, match => IsIp6(match.Value) ? "[masqué]" : match.Value);
        return PrivateText.Replace(text, "[masqué]");
    }

    internal static RelaisFileTable Load(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".xlsx" or ".csv" or ".tsv" or ".txt" or ".log" or ".md" or ".pdf" or ".docx"))
            throw new InvalidDataException("Formats pris en charge en lecture : XLSX, CSV, TSV, TXT, LOG, MD, PDF et DOCX.");
        try
        {
            using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            if (source.Length > MaxInput) throw new InvalidDataException(TooLarge);
            if (source.Length == 0) throw new InvalidDataException("Le fichier est vide.");
            if (extension == ".xlsx") return Book(source, ct);
            var bytes = new byte[(int)source.Length];
            for (int i = 0; i < bytes.Length; i += 65536)
            {
                ct.ThrowIfCancellationRequested();
                source.ReadExactly(bytes.AsSpan(i, Math.Min(65536, bytes.Length - i)));
            }
            var data = new Data();
            if (extension is ".docx" or ".pdf")
            {
                var document = RelaisDocumentTextReader.Extract(bytes, "document" + extension, ct);
                data.Notices.Add("Seul le texte extractible est repris. Les images, la pagination et la disposition d’origine sont perdues. Des passages peuvent être séparés.");
                if (document.Warnings.Count > 0) data.Notices.Add("Certains éléments n’ont pas pu être lus, notamment les images ou pages sans texte.");
                return ReadText(string.Join("\n", document.Passages.Select(p => p.Text)), ".txt", data, ct);
            }
            return ReadText(Decode(bytes, data), extension, data, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException ex) when (ex.Message == TooLarge) { throw; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or ArgumentException or
            UnauthorizedAccessException or NotSupportedException or OverflowException or FormatException or RegexMatchTimeoutException)
        { throw new InvalidDataException(extension == ".xlsx" ? BadBook : extension is ".docx" or ".pdf"
            ? "Document illisible, protégé ou sans texte extractible. Les PDF scannés nécessitent une reconnaissance préalable." : BadText); }
    }

    internal static RelaisFileTable Paste(string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (text.Length > MaxInput) throw new InvalidDataException(TooLarge);
        try { return ReadText(text.TrimStart('\uFEFF'), "", new(), ct); }
        catch (Exception ex) when (ex is XmlException or ArgumentException or RegexMatchTimeoutException)
        { throw new InvalidDataException(BadText); }
    }

    private static string Decode(byte[] bytes, Data data)
    {
        if (bytes is [0xff, 0xfe, ..]) return new UnicodeEncoding(false, false, true).GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xfe, 0xff, ..]) return new UnicodeEncoding(true, false, true).GetString(bytes, 2, bytes.Length - 2);
        var utf8 = new UTF8Encoding(false, true);
        if (bytes is [0xef, 0xbb, 0xbf, ..]) return utf8.GetString(bytes, 3, bytes.Length - 3);
        try { return utf8.GetString(bytes); }
        catch (DecoderFallbackException)
        {
            data.Notices.Add("Texte lu en Windows-1252. Vérifiez les accents.");
            return CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes);
        }
    }

    private static RelaisFileTable ReadText(string text, string extension, Data data, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException("Le texte est vide.");
        var start = 0;
        var separator = extension == ".tsv" ? '\t' : '\0';
        if (extension is ".csv" or "")
        {
            if (text.Length > 5 && text.StartsWith("sep=", StringComparison.OrdinalIgnoreCase)
                && text[4] is (';' or ',' or '\t') && text[5] is ('\r' or '\n'))
            {
                separator = text[4];
                start = text[5] == '\r' && text.Length > 6 && text[6] == '\n' ? 7 : 6;
            }
            else
            {
                var counts = new int[3];
                var quoted = false;
                for (int i = 0; i < text.Length && i < MaxInput; i++)
                {
                    if ((i & 8191) == 0) ct.ThrowIfCancellationRequested();
                    if (text[i] == '"') quoted = !quoted;
                    if (quoted) continue;
                    if (text[i] is '\r' or '\n') break;
                    int pos = "\t;,".IndexOf(text[i]);
                    if (pos >= 0) counts[pos]++;
                }
                var best = Array.IndexOf(counts, counts.Max());
                if (counts[best] > 0) separator = "\t;,"[best];
                if (extension == "" && separator is ',' or ';')
                {
                    using var lines = new StringReader(text);
                    _ = lines.ReadLine();
                    if (lines.ReadLine() is not { } next || next.Count(c => c == separator) != counts[best]) separator = '\0';
                }
            }
        }
        if (separator == '\0' && extension != ".csv")
        {
            using var lines = new StringReader(text);
            while (lines.ReadLine() is { } line) { ct.ThrowIfCancellationRequested(); data.Add([line]); }
            return new(data, false, ct);
        }
        if (separator == '\0') separator = ';';
        var fields = new List<string>();
        var value = new StringBuilder();
        bool inside = false, closed = false;
        void EndField()
        {
            if (fields.Count >= MaxColumns) throw new InvalidDataException(TooLarge);
            fields.Add(value.ToString()); value.Clear(); closed = false;
        }
        void EndRow()
        {
            EndField();
            if (fields.Count > 1 || fields[0].Length > 0) data.Add(fields.ToArray());
            fields.Clear();
        }
        for (int i = start; i < text.Length; i++)
        {
            if ((i & 8191) == 0) ct.ThrowIfCancellationRequested();
            var ch = text[i];
            if (inside)
            {
                if (ch != '"') value.Append(ch);
                else if (i + 1 < text.Length && text[i + 1] == '"') { value.Append('"'); i++; }
                else { inside = false; closed = true; }
            }
            else if (ch == separator) EndField();
            else if (ch is '\n' or '\r')
            {
                EndRow();
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            }
            else if (ch == '"' && value.Length == 0 && !closed) inside = true;
            else if (closed || ch is '"' or '\0') throw new InvalidDataException(BadText);
            else value.Append(ch);
            if (value.Length > MaxCell) throw new InvalidDataException(TooLarge);
        }
        if (inside) throw new InvalidDataException(BadText);
        if (fields.Count > 0 || closed || value.Length > 0) EndRow();
        if (data.Rows.Any(row => row.Length != data.Width))
            data.Notices.Add("Lignes de longueurs différentes. Les cases absentes sont laissées vides.");
        return new(data, true, ct);
    }


    private static readonly Regex EncodedExcel = Pattern(@"_x([0-9a-f]{4})_");
    private static string ExcelValue(string value) => value.Contains("_x", StringComparison.OrdinalIgnoreCase)
        ? EncodedExcel.Replace(value, match => ((char)int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString()) : value;

    private static RelaisFileTable Book(Stream input, CancellationToken ct)
    {
        using var zip = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > 4096) throw new InvalidDataException(BadBook);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var e in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (e.FullName.Length > 512 || !names.Add(e.FullName) || e.FullName.StartsWith('/') ||
                e.FullName.IndexOfAny(['\\', ':', '\0']) >= 0 || e.FullName.Split('/').Any(s => s is "." or "..") ||
                e.Length > 64L * 1024 * 1024 || (total += e.Length) > 96L * 1024 * 1024) throw new InvalidDataException(BadBook);
        }
        XmlReader Open(string name, int maximum = 64 * 1024 * 1024)
        {
            var part = zip.GetEntry(name) ?? throw new InvalidDataException(BadBook);
            if (part.Length > maximum) throw new InvalidDataException(BadBook);
            return XmlReader.Create(part.Open(), new XmlReaderSettings
            {
                CloseInput = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = maximum,
                IgnoreComments = true, IgnoreProcessingInstructions = true
            });
        }
        XElement Metadata(string name)
        {
            using var xml = Open(name, 1024 * 1024);
            return XElement.Load(xml);
        }
        var workbook = Metadata("xl/workbook.xml");
        XNamespace ns = workbook.Name.Namespace;
        if (ns.NamespaceName is not (SheetNs or "http://purl.oclc.org/ooxml/spreadsheetml/main") || workbook.Name.LocalName != "workbook")
            throw new InvalidDataException(BadBook);
        var sheets = workbook.Element(ns + "sheets")?.Elements(ns + "sheet").ToArray() ?? [];
        var sheet = sheets.FirstOrDefault(e => (string?)e.Attribute("state") is null or "visible") ?? throw new InvalidDataException(BadBook);
        var id = (string?)sheet.Attribute(XName.Get("id", OfficeNs)) ?? (string?)sheet.Attribute(XName.Get("id", "http://purl.oclc.org/ooxml/officeDocument/relationships"));
        var links = Metadata("xl/_rels/workbook.xml.rels").Elements(XName.Get("Relationship", PackageNs)).Where(e => (string?)e.Attribute("Id") == id).ToArray();
        if (string.IsNullOrEmpty(id) || links.Length != 1 || (string?)links[0].Attribute("TargetMode") is not (null or "Internal")
            || (string?)links[0].Attribute("Type") is not ("http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" or "http://purl.oclc.org/ooxml/officeDocument/relationships/worksheet"))
            throw new InvalidDataException(BadBook);
        var partName = (string?)links[0].Attribute("Target") ?? "";
        partName = partName.StartsWith('/') ? partName[1..] : "xl/" + partName;
        if (!Regex.IsMatch(partName, @"\Axl/worksheets/[\p{L}\d_.-]+\.xml\z")) throw new InvalidDataException(BadBook);
        var data = new Data();
        data.Notices.Add("Excel est lu en valeurs brutes. Les dates peuvent apparaître en numéros. La copie exclut mise en forme, macros, liens actifs et commentaires.");
        if (sheets.Length > 1) data.Notices.Add("Seule la première feuille visible est reprise. Toutes les autres feuilles sont exclues.");
        var shared = new List<string>();
        var formulas = false;
        int scanned = 0;
        string ReadValue(XmlReader element, string type)
        {
            using var cell = element.ReadSubtree();
            int capture = -1, run = -1;
            var text = new StringBuilder();
            bool formula = false;
            while (cell.Read())
            {
                if (cell.Depth > 40) throw new InvalidDataException(BadBook);
                if (cell.NodeType == XmlNodeType.Element && cell.NamespaceURI == ns.NamespaceName)
                {
                    if (cell.LocalName == "f") formula = formulas = true;
                    if (cell.IsEmptyElement) continue;
                    if (cell.LocalName == "r") run = cell.Depth;
                    if (type is "inlineStr" or "shared")
                    {
                        if (cell.LocalName == "t" && (cell.Depth == (type == "shared" ? 1 : 2) || run >= 0 && cell.Depth == run + 1))
                            capture = cell.Depth;
                    }
                    else if (cell.Depth == 1 && cell.LocalName == "v") capture = cell.Depth;
                }
                else if (cell.NodeType == XmlNodeType.EndElement)
                {
                    if (cell.Depth == capture) capture = -1;
                    if (cell.Depth == run) run = -1;
                }
                else if (capture >= 0 && cell.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
                {
                    if (text.Length + cell.Value.Length > MaxCell) throw new InvalidDataException(TooLarge);
                    text.Append(cell.Value);
                }
            }
            if (formula) return "";
            var result = text.ToString();
            if (type == "s")
            {
                if (!int.TryParse(result, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index >= shared.Count)
                    throw new InvalidDataException(BadBook);
                return shared[index];
            }
            return ExcelValue(result);
        }
        if (zip.GetEntry("xl/sharedStrings.xml") != null)
        {
            using var xml = Open("xl/sharedStrings.xml", 32 * 1024 * 1024);
            int size = 0;
            while (xml.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (xml.Depth > 40) throw new InvalidDataException(BadBook);
                if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "si" || xml.NamespaceURI != ns.NamespaceName) continue;
                var value = ReadValue(xml, "shared");
                if (shared.Count >= MaxCells || (size += value.Length) > MaxInput) throw new InvalidDataException(TooLarge);
                shared.Add(value);
            }
        }
        var hidden = new HashSet<int>();
        bool hiddenContent = false, started = false, inRows = false;
        using var reader = Open(partName);
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "worksheet" || reader.NamespaceURI != ns.NamespaceName)
            throw new InvalidDataException(BadBook);
        int lastRow = 0;
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (reader.Depth > 40) throw new InvalidDataException(BadBook);
            if (reader.NamespaceURI != ns.NamespaceName) continue;
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == 1 && reader.LocalName == "sheetData") inRows = false;
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (reader.LocalName == "sheetFormatPr" && reader.GetAttribute("zeroHeight") is "1" or "true") throw new InvalidDataException(BadBook);
            if (reader.LocalName == "col" && (reader.GetAttribute("hidden") is "1" or "true" || Zero(reader.GetAttribute("width"))))
            {
                if (started || !int.TryParse(reader.GetAttribute("min"), out var first) || !int.TryParse(reader.GetAttribute("max"), out var last)
                    || first < 1 || first > last || last > 16384) throw new InvalidDataException(BadBook);
                for (int c = first - 1; c < Math.Min(last, MaxColumns); c++) hidden.Add(c);
                hiddenContent = true;
            }
            if (reader.Depth == 1 && reader.LocalName == "sheetData")
            {
                if (started) throw new InvalidDataException(BadBook);
                started = inRows = true;
            }
            if (!inRows || reader.Depth != 2 || reader.LocalName != "row") continue;
            int number = reader.GetAttribute("r") is { } ordinal ? int.Parse(ordinal, NumberStyles.None, CultureInfo.InvariantCulture) : lastRow + 1;
            if (number <= lastRow || number > 1048576) throw new InvalidDataException(BadBook);
            lastRow = number;
            if (reader.GetAttribute("hidden") is "1" or "true" || Zero(reader.GetAttribute("ht"))) { hiddenContent = true; continue; }
            var values = new List<string>();
            using var row = reader.ReadSubtree();
            while (row.Read())
            {
                if (row.Depth > 40) throw new InvalidDataException(BadBook);
                if (row.NodeType != XmlNodeType.Element || row.Depth != 1 || row.LocalName != "c" || row.NamespaceURI != ns.NamespaceName) continue;
                ct.ThrowIfCancellationRequested();
                if (++scanned > MaxCells) throw new InvalidDataException(TooLarge);
                int column = row.GetAttribute("r") is { } address ? Column(address, number) : values.Count;
                if (column < values.Count) throw new InvalidDataException(BadBook);
                if (column >= MaxColumns) throw new InvalidDataException(TooLarge);
                while (values.Count < column) values.Add("");
                values.Add(hidden.Contains(column) ? "" : ReadValue(row, row.GetAttribute("t") ?? "n"));
            }
            var visible = values.Where((_, i) => !hidden.Contains(i)).ToArray();
            if (visible.Any(value => value.Length > 0)) data.Add(visible);
        }
        if (formulas) data.Notices.Add("Les formules et leurs résultats en cache sont exclus. Les cellules correspondantes restent vides.");
        if (hiddenContent) data.Notices.Add("Les lignes et les colonnes masquées sont exclues.");
        return new(data, true, ct);

        static bool Zero(string? value) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) && size == 0;
        static int Column(string address, int row)
        {
            int i = 0, col = 0;
            while (i < address.Length && address[i] is >= 'A' and <= 'Z')
            {
                col = checked(col * 26 + address[i++] - 'A' + 1);
                if (col > MaxColumns) throw new InvalidDataException(TooLarge);
            }
            if (col == 0 || !int.TryParse(address.AsSpan(i), NumberStyles.None, CultureInfo.InvariantCulture, out var r) || r != row)
                throw new InvalidDataException(BadBook);
            return col - 1;
        }
    }


    private IEnumerable<string[]> Render(int[] maskedColumns, bool scrub, bool includeHeaders, int columns, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(maskedColumns);
        if (maskedColumns.Any(i => i < 0 || i >= _headers.Length))
            throw new InvalidDataException("La sélection de colonnes ne correspond pas à ce fichier.");
        var hidden = maskedColumns.ToHashSet();
        int remaining = MaxInput * 2;
        for (int r = includeHeaders && Tabular ? -1 : 0; r < RowCount; r++)
        {
            ct.ThrowIfCancellationRequested();
            var source = r < 0 ? _headers : _rows[r];
            var row = new string[Math.Min(_headers.Length, columns)];
            for (int c = 0; c < row.Length; c++)
            {
                if (hidden.Contains(c)) row[c] = r < 0 ? ColumnName(c) : "";
                else
                {
                    var value = c < source.Length ? source[c] : "";
                    try { row[c] = scrub && value.Length != 0 ? Clean(value) : value; }
                    catch (RegexMatchTimeoutException) { throw new InvalidDataException("Le nettoyage n’a pas abouti. Aucune copie n’a été produite."); }
                }
                if ((remaining -= row[c].Length) < 0 || row[c].Length > MaxCell) throw new InvalidDataException(TooLarge);
            }
            yield return row;
        }
    }

    internal string[][] Preview(int[] maskedColumns, bool scrub, CancellationToken ct) =>
        Render(maskedColumns, scrub, false, 20, ct).Take(5).ToArray();

    internal byte[] Export(string format, int[] maskedColumns, bool scrub, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        format = format.TrimStart('.').ToLowerInvariant();
        var rows = Render(maskedColumns, scrub, true, MaxColumns, ct);
        if (format is "xlsx" or "docx") return WriteOffice(format == "xlsx", rows, ct);
        if (format == "pdf") return RelaisFilePdf.Export(Lines(rows), ct);
        if (format is not ("csv" or "tsv" or "txt" or "md")) throw new InvalidDataException("Format de sortie non pris en charge.");
        using var buffer = new CopyBuffer();
        using (var output = new StreamWriter(buffer, new UTF8Encoding(format is "csv" or "tsv", true), 65536, true) { NewLine = "\r\n" })
        {
            int number = 0;
            foreach (var row in rows)
            {
                if (format == "md")
                {
                    if (Tabular)
                    {
                        output.WriteLine("| " + string.Join(" | ", row.Select(Markdown)) + " |");
                        if (number++ == 0) output.WriteLine("|" + string.Concat(Enumerable.Repeat(" --- |", row.Length)));
                    }
                    else output.WriteLine("    " + row[0]);
                }
                else if (format == "txt") output.WriteLine(Tabular ? string.Join('\t', row.Select(Flat)) : row[0]);
                else output.WriteLine(string.Join(format == "csv" ? ';' : '\t', row.Select(cell => Quoted(format == "tsv" ? Flat(cell) : cell))));
            }
        }
        ct.ThrowIfCancellationRequested();
        return buffer.ToArray();
    }

    private static string Flat(string value) => value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
    private static string Markdown(string value) => WebUtility.HtmlEncode(Flat(value)).Replace("\\", "\\\\").Replace("|", "&#124;")
        .Replace("[", "&#91;").Replace("]", "&#93;").Replace("*", "&#42;").Replace("_", "&#95;").Replace(((char)96).ToString(), "&#96;");

    // Quoting alone does not stop spreadsheets from interpreting a field as a formula.
    private static string Quoted(string value)
    {
        var i = 0;
        while (i < value.Length && (char.IsWhiteSpace(value[i]) || char.IsControl(value[i]) ||
            char.GetUnicodeCategory(value[i]) == UnicodeCategory.Format)) i++;
        if (i < value.Length && value[i] is ('=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠') ||
            value.Length > 0 && value[0] is ('\t' or '\r' or '\n')) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private IEnumerable<string> Lines(IEnumerable<string[]> rows)
    {
        string[]? labels = null;
        int n = 0, remaining = MaxInput * 2;
        foreach (var row in rows)
        {
            if (!Tabular) { yield return row[0]; continue; }
            if (labels is null)
            {
                labels = row.Select(Flat).ToArray();
                if (RowCount == 0) foreach (var label in labels) yield return label;
                continue;
            }
            yield return "Ligne " + (++n).ToString(CultureInfo.InvariantCulture);
            for (int c = 0; c < row.Length; c++)
            {
                if ((remaining -= labels[c].Length + 3 + row[c].Length) < 0)
                    throw new InvalidDataException("Le texte développé est trop volumineux. Choisissez Excel, CSV ou TSV.");
                yield return labels[c] + " : " + Flat(row[c]);
            }
            yield return "";
        }
    }

    private sealed class CopyBuffer : MemoryStream
    {
        private void Reserve(int length)
        {
            if (Position + length > 64L * 1024 * 1024) throw new InvalidDataException("La copie dépasse 64 Mio. Réduisez le document.");
        }
        public override void Write(byte[] buffer, int offset, int count) { Reserve(count); base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Reserve(buffer.Length); base.Write(buffer); }
        public override void WriteByte(byte value) { Reserve(1); base.WriteByte(value); }
    }

    private byte[] WriteOffice(bool excel, IEnumerable<string[]> rows, CancellationToken ct)
    {
        using var buffer = new CopyBuffer();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            void Part(string name, string content)
            {
                using var part = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                part.Write(Encoding.UTF8.GetBytes(content));
            }
            var root = excel ? "xl/workbook.xml" : "word/document.xml";
            const string types = "application/vnd.openxmlformats-officedocument.";
            var main = excel ? "spreadsheetml.sheet.main+xml" : "wordprocessingml.document.main+xml";
            Part("[Content_Types].xml",
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                $"<Override PartName=\"/{root}\" ContentType=\"{types}{main}\"/>" +
                (excel ? $"<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"{types}spreadsheetml.worksheet+xml\"/>" : "") + "</Types>");
            Part("_rels/.rels", $"<Relationships xmlns=\"{PackageNs}\"><Relationship Id=\"rId1\" Type=\"{OfficeNs}/officeDocument\" Target=\"{root}\"/></Relationships>");
            if (excel)
            {
                Part("xl/workbook.xml", $"<workbook xmlns=\"{SheetNs}\" xmlns:r=\"{OfficeNs}\"><sheets><sheet name=\"Données\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
                Part("xl/_rels/workbook.xml.rels", $"<Relationships xmlns=\"{PackageNs}\"><Relationship Id=\"rId1\" Type=\"{OfficeNs}/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            }
            using var stream = zip.CreateEntry(excel ? "xl/worksheets/sheet1.xml" : root, CompressionLevel.Fastest).Open();
            using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false, true), NewLineHandling = NewLineHandling.Entitize });
            writer.WriteStartDocument();
            if (excel)
            {
                writer.WriteStartElement("worksheet", SheetNs);
                writer.WriteStartElement("sheetData", SheetNs);
                int number = 0;
                foreach (var row in rows)
                {
                    var n = (++number).ToString(CultureInfo.InvariantCulture);
                    writer.WriteStartElement("row", SheetNs);
                    writer.WriteAttributeString("r", n);
                    for (int c = 0; c < row.Length; c++)
                    {
                        writer.WriteStartElement("c", SheetNs);
                        writer.WriteAttributeString("r", Letters(c) + n);
                        writer.WriteAttributeString("t", "inlineStr");
                        writer.WriteStartElement("is", SheetNs);
                        writer.WriteStartElement("t", SheetNs);
                        writer.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
                        writer.WriteString(row[c].Contains("_x", StringComparison.OrdinalIgnoreCase)
                            ? EncodedExcel.Replace(row[c], m => "_x005F_" + m.Value[1..]) : row[c]);
                        writer.WriteEndElement(); writer.WriteEndElement(); writer.WriteEndElement();
                    }
                    writer.WriteEndElement();
                }
            }
            else
            {
                const string word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
                writer.WriteStartElement("w", "document", word);
                writer.WriteStartElement("w", "body", word);
                foreach (var line in Lines(rows))
                {
                    ct.ThrowIfCancellationRequested();
                    writer.WriteStartElement("w", "p", word);
                    writer.WriteStartElement("w", "r", word);
                    writer.WriteStartElement("w", "t", word);
                    writer.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
                    writer.WriteString(line);
                    writer.WriteEndElement(); writer.WriteEndElement(); writer.WriteEndElement();
                }
            }
            writer.WriteEndElement(); writer.WriteEndElement(); writer.WriteEndDocument();
        }
        ct.ThrowIfCancellationRequested();
        return buffer.ToArray();

        static string Letters(int index)
        {
            string value = "";
            for (int n = index + 1; n > 0; n = (n - 1) / 26) value = (char)('A' + (n - 1) % 26) + value;
            return value;
        }
    }
}
