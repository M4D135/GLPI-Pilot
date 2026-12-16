using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Filters;
using UglyToad.PdfPig.Tokens;

namespace GlpiPilot.Core;

/// <summary>Reads document bytes, never executes Office content, a formula, a link or a PDF action.</summary>
internal static class RelaisDocumentTextReader
{
    private static readonly XNamespace Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace Relationship = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace OfficeRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static RelaisDocumentExtracted Extract(byte[] bytes, string name, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (bytes.LongLength is 0 or > RelaisDocumentLimits.FileBytes)
            throw new InvalidDataException("Le document est vide ou dépasse 50 Mio. Répartissez les documents plus grands en plusieurs fichiers.");
        name = Path.GetFileName(name);
        if (name.Length is 0 or > 240 || name.Any(c => char.IsControl(c))) throw new InvalidDataException("Le nom du document n’est pas utilisable.");
        var format = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        if (format == "markdown") format = "md";
        var text = new Collector(ct);
        int pages;
        try
        {
            switch (format)
            {
                case "txt": case "md": Text(bytes, text); pages = 0; break;
                case "docx": pages = Docx(bytes, text); break;
                case "xlsx": pages = Xlsx(bytes, text); break;
                case "pdf": pages = Pdf(bytes, text); break;
                default: throw new InvalidDataException("Formats pris en charge : DOCX, PDF, MD, TXT et XLSX.");
            }
        }
        catch (Exception error) when (error is XmlException or FormatException or OverflowException)
        { throw new InvalidDataException("Le document contient une structure ou des valeurs illisibles. Enregistrez-le de nouveau dans son application d’origine.", error); }
        ct.ThrowIfCancellationRequested();
        if (text.Passages.Count == 0) throw new InvalidDataException(format == "pdf"
            ? "Ce PDF ne contient aucun texte lisible. Utilisez « Lire un PDF scanné » pour reconnaître et relire le texte page par page."
            : "Le document ne contient aucun texte ou valeur lisible à indexer.");
        return new(name, format, pages, text.Passages, text.Warnings);
    }

    private sealed class Collector(CancellationToken ct)
    {
        internal List<RelaisDocumentText> Passages { get; } = [];
        internal List<string> Warnings { get; } = [];
        internal void Check() => ct.ThrowIfCancellationRequested();
        private int _characters;
        internal void Add(string location, string body)
        {
            ct.ThrowIfCancellationRequested();
            body = body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();
            if (string.IsNullOrWhiteSpace(body)) return;
            if ((_characters = checked(_characters + body.Length)) > RelaisDocumentLimits.Characters)
                throw new InvalidDataException("Le texte du document dépasse quatre millions de caractères. Répartissez-le en plusieurs fichiers.");
            int position = 0, part = 0;
            while (position < body.Length)
            {
                ct.ThrowIfCancellationRequested();
                int length = Math.Min(RelaisDocumentLimits.PassageCharacters, body.Length - position);
                if (position + length < body.Length)
                {
                    int boundary = body.LastIndexOfAny(['\n', ' ', '\t'], position + length - 1, length);
                    if (boundary > position + length / 2) length = boundary - position + 1;
                    if (char.IsHighSurrogate(body[position + length - 1])) length--;
                }
                if (Passages.Count >= RelaisDocumentLimits.Passages)
                    throw new InvalidDataException("Le document dépasse dix mille passages. Répartissez-le en plusieurs fichiers.");
                var piece = body.Substring(position, length).Trim();
                if (piece.Length > 0) Passages.Add(new(location + (body.Length > RelaisDocumentLimits.PassageCharacters ? " · partie " + ++part : ""), piece));
                position += length;
            }
        }
    }

    private static void Text(byte[] bytes, Collector result)
    {
        string body;
        try
        {
            if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe, 0, 0 })) body = new UTF32Encoding(false, true, true).GetString(bytes, 4, bytes.Length - 4);
            else if (bytes.AsSpan().StartsWith(new byte[] { 0, 0, 0xfe, 0xff })) body = new UTF32Encoding(true, true, true).GetString(bytes, 4, bytes.Length - 4);
            else if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe })) body = new UnicodeEncoding(false, true, true).GetString(bytes, 2, bytes.Length - 2);
            else if (bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff })) body = new UnicodeEncoding(true, true, true).GetString(bytes, 2, bytes.Length - 2);
            else body = Utf8.GetString(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? bytes.AsSpan(3) : bytes);
        }
        catch (DecoderFallbackException)
        {
            // CP-1252 is the usual legacy Windows text encoding; undefined bytes cannot be silently replaced.
            const string high = "€\u0081‚ƒ„…†‡ˆ‰Š‹Œ\u008dŽ\u008f\u0090‘’“”•–—˜™š›œ\u009džŸ";
            body = new string(bytes.Select(b => b is >= 128 and <= 159 ? high[b - 128] : (char)b).ToArray());
            result.Warnings.Add("Texte lu comme Windows-1252 : le fichier n’est pas un texte UTF-8 valide.");
        }
        if (body.Any(c => c == '\0') || body.Count(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t' or '\f')) > Math.Max(2, body.Length / 500))
            throw new InvalidDataException("Le fichier ne ressemble pas à un texte lisible. Exportez-le en UTF-8.");
        if (body.Length > RelaisDocumentLimits.Characters) throw new InvalidDataException("Le texte dépasse quatre millions de caractères.");
        var lines = body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var block = new StringBuilder(); int first = 1, last = 1;
        void Flush()
        {
            if (block.Length == 0) return;
            result.Add(first == last ? "Ligne " + first : $"Lignes {first}–{last}", block.ToString()); block.Clear();
        }
        for (int i = 0; i < lines.Length; i++)
        {
            result.Check();
            if (block.Length > 0 && block.Length + lines[i].Length + 1 > RelaisDocumentLimits.PassageCharacters) Flush();
            if (block.Length == 0) first = i + 1;
            else block.Append('\n');
            block.Append(lines[i]); last = i + 1;
            if (block.Length >= RelaisDocumentLimits.PassageCharacters || string.IsNullOrWhiteSpace(lines[i])) Flush();
        }
        Flush();
    }

    internal static IReadOnlyList<int> ScannedPages(byte[] bytes, CancellationToken ct)
    {
        if (bytes.LongLength is 0 or > RelaisDocumentLimits.FileBytes) throw new InvalidDataException("PDF vide ou trop volumineux.");
        var pages = new List<int>();
        Pdf(bytes, new Collector(ct), pages);
        return pages;
    }

    private static int Pdf(byte[] bytes, Collector result, List<int>? scanned = null)
    {
        try
        {
            using var input = new PdfInput(bytes, result.Check);
            using var pdf = PdfDocument.Open(input, new ParsingOptions
            {
                MaxStackDepth = 64, UseLenientParsing = false, ClipPaths = false, UseActualText = true,
                FilterProvider = new PdfFilters(input.Check)
            });
            if (pdf.NumberOfPages > RelaisDocumentLimits.Pages) throw new InvalidDataException("Le PDF dépasse mille pages. Répartissez-le en plusieurs fichiers.");
            int blank = 0;
            for (int i = 1; i <= pdf.NumberOfPages; i++)
            {
                result.Check();
                var page = pdf.GetPage(i);
                if (page.Letters.Count > 200000) throw new InvalidDataException("Une page du PDF contient trop de texte ou d’objets. Réexportez le document en PDF texte simplifié.");
                var body = ContentOrderTextExtractor.GetText(page, true);
                if (string.IsNullOrWhiteSpace(body)) { blank++; scanned?.Add(i); }
                else if (scanned is null) result.Add("Page " + i, body);
            }
            if (blank > 0) result.Warnings.Add($"{blank} page(s) ne contiennent pas de texte extractible. Utilisez « Lire un PDF scanné » pour les relire séparément.");
            return pdf.NumberOfPages;
        }
        catch (Exception error) when (error is not (OperationCanceledException or InvalidDataException or OutOfMemoryException))
        { throw new InvalidDataException("Le PDF est illisible ou protégé. Fournissez un PDF lisible sans mot de passe.", error); }
    }

    /// <summary>Checks cancellation and parser work even while PdfPig reads inside one page.</summary>
    private sealed class PdfInput(byte[] bytes, Action cancellation) : MemoryStream(bytes, writable: false)
    {
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private long _read;
        internal void Check()
        {
            cancellation();
            if (_clock.Elapsed > TimeSpan.FromSeconds(60) || _read > 512L * 1024 * 1024)
                throw new InvalidDataException("La lecture de ce PDF dépasse les limites de traitement. Réexportez-le en PDF texte simplifié ou répartissez-le en plusieurs fichiers.");
        }
        public override int Read(byte[] buffer, int offset, int count) { Check(); var read = base.Read(buffer, offset, count); _read += read; return read; }
        public override int Read(Span<byte> buffer) { Check(); var read = base.Read(buffer); _read += read; return read; }
        public override int ReadByte() { Check(); _read++; return base.ReadByte(); }
        public override long Seek(long offset, SeekOrigin origin) { Check(); return base.Seek(offset, origin); }
        public override long Position { get { Check(); return base.Position; } set { Check(); base.Position = value; } }
    }

    /// <summary>Bounds expansion before the common PDF decompressors allocate their result.</summary>
    private sealed class PdfFilters : BaseFilterProvider
    {
        internal PdfFilters(Action check) : base(Create(check)) { }
        private static Dictionary<string, IFilter> Create(Action check)
        {
            var budget = new PdfExpansionBudget(check);
            string[] names = ["FlateDecode", "Fl", "LZWDecode", "LZW", "ASCII85Decode", "A85", "ASCIIHexDecode", "AHx",
                "RunLengthDecode", "RL", "CCITTFaxDecode", "CCF", "DCTDecode", "DCT", "JBIG2Decode", "JPXDecode"];
            return names.ToDictionary(name => name, name => (IFilter)new PdfFilter(DefaultFilterProvider.Instance.GetNamedFilters([NameToken.Create(name)]).Single(), budget));
        }
    }
    private sealed class PdfExpansionBudget(Action check)
    {
        private long _decoded;
        internal void Check() => check();
        internal void Add(int bytes)
        {
            check();
            if ((_decoded += bytes) > RelaisDocumentLimits.ExpandedBytes)
                throw new InvalidDataException("Le contenu décompressé du PDF dépasse 128 Mio. Répartissez-le en plusieurs fichiers.");
        }
    }
    private sealed class PdfFilter(IFilter inner, PdfExpansionBudget budget) : IFilter
    {
        private const long ExpandedLimit = 32L * 1024 * 1024;
        public bool IsSupported => inner.IsSupported;
        public Memory<byte> Decode(Memory<byte> input, DictionaryToken dictionary, IFilterProvider provider, int filterIndex)
        {
            budget.Check();
            Parameters(dictionary, 0);
            if (input.Length > RelaisDocumentLimits.FileBytes) throw Large();
            if (inner is FlateFilter)
            {
                // Preflight the zlib stream with a fixed buffer. PdfPig then applies the PDF predictor to this bounded result.
                using var source = new MemoryStream(input.ToArray(), writable: false);
                using var inflate = new ZLibStream(source, CompressionMode.Decompress);
                var block = new byte[32768]; long total = 0; int read;
                while ((read = inflate.Read(block)) > 0) { budget.Check(); if ((total += read) > ExpandedLimit) throw Large(); }
            }
            else if (inner is RunLengthFilter)
            {
                long total = 0; var source = input.Span;
                for (int i = 0; i < source.Length;)
                {
                    budget.Check(); int count = source[i++]; if (count == 128) break;
                    total += count < 128 ? count + 1 : 257 - count;
                    i += count < 128 ? count + 1 : 1;
                    if (i > source.Length || total > ExpandedLimit) throw Large();
                }
            }
            else if (inner is LzwFilter && input.Length * 4096L > ExpandedLimit)
                // A code of at least nine bits expands to at most 4096 bytes; this conservative bound avoids a second LZW implementation.
                throw new InvalidDataException("Ce PDF emploie une compression LZW trop volumineuse. Réenregistrez-le dans un lecteur PDF récent avant de l’importer.");
            var decoded = inner.Decode(input, dictionary, provider, filterIndex);
            budget.Check(); if (decoded.Length > ExpandedLimit) throw Large(); budget.Add(decoded.Length);
            return decoded;
        }
        private static void Parameters(IToken token, int depth)
        {
            if (depth > 8) throw Large();
            if (token is DictionaryToken map)
            {
                foreach (var pair in map.Data)
                {
                    if (pair.Value is NumericToken number &&
                        (pair.Key == "Columns" && (number.Double < 1 || number.Double > 1000000)
                        || pair.Key == "Colors" && (number.Double < 1 || number.Double > 32)
                        || pair.Key == "BitsPerComponent" && (number.Double < 1 || number.Double > 16))) throw Large();
                    if (pair.Value is DictionaryToken or ArrayToken) Parameters(pair.Value, depth + 1);
                }
            }
            else if (token is ArrayToken array) foreach (var value in array.Data) if (value is DictionaryToken or ArrayToken) Parameters(value, depth + 1);
        }
        private static InvalidDataException Large() => new("Un composant décompressé du PDF dépasse 32 Mio. Réexportez le document en PDF texte simplifié.");
    }

    private static ZipArchive Office(byte[] bytes, out MemoryStream stream)
    {
        stream = new(bytes, writable: false);
        try
        {
            var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            try
            {
                if (zip.Entries.Count > RelaisDocumentLimits.ArchiveEntries) throw new InvalidDataException("Le document Office contient trop de composants.");
                long expanded = 0; var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in zip.Entries)
                {
                    if (!names.Add(entry.FullName) || entry.FullName.Contains('\\') || entry.FullName.StartsWith('/')
                        || entry.FullName.Split('/').Any(s => s is ".." or ".") || entry.FullName.Any(char.IsControl))
                        throw new InvalidDataException("Le document Office contient des chemins internes ambigus ou invalides.");
                    expanded = checked(expanded + entry.Length);
                    if (expanded > RelaisDocumentLimits.ExpandedBytes) throw new InvalidDataException("Le document Office décompressé dépasse 128 Mio.");
                }
                return zip;
            }
            catch { zip.Dispose(); throw; }
        }
        catch { stream.Dispose(); throw; }
    }

    private static XmlReader Reader(Stream stream) => XmlReader.Create(stream, new()
    {
        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = RelaisDocumentLimits.ExpandedBytes,
        IgnoreComments = true, IgnoreProcessingInstructions = true
    });
    private static XDocument Load(ZipArchive zip, string path)
    {
        using var stream = (zip.GetEntry(path) ?? throw new InvalidDataException("Un composant interne du document Office est absent.")).Open();
        using var xml = Reader(stream); return XDocument.Load(xml);
    }

    private static int Docx(byte[] bytes, Collector result)
    {
        using var zip = Office(bytes, out var input); using var owned = input;
        var document = Load(zip, "word/document.xml");
        if (document.Root?.Name != Word + "document") throw new InvalidDataException("Le fichier n’est pas un document DOCX reconnu.");
        Read(document, "");
        foreach (var entry in zip.Entries.Where(e => Regex.IsMatch(e.FullName, @"^word/(?:header\d+|footer\d+|footnotes|endnotes)\.xml$", RegexOptions.CultureInvariant)).OrderBy(e => e.FullName, StringComparer.Ordinal))
        {
            var label = entry.FullName.Contains("header", StringComparison.Ordinal) ? "En-tête"
                : entry.FullName.Contains("footer", StringComparison.Ordinal) ? "Pied de page"
                : entry.FullName.Contains("footnotes", StringComparison.Ordinal) ? "Notes de bas de page" : "Notes de fin";
            Read(Load(zip, entry.FullName), label + " · ");
        }
        if (zip.Entries.Any(e => e.FullName.StartsWith("word/media/", StringComparison.Ordinal)))
            result.Warnings.Add("Les images du document Word ne sont pas reconnues par OCR ; leur texte éventuel n’est pas indexé.");
        return 0; // DOCX pagination depends on the Word layout, which is not executed here.

        void Read(XDocument xml, string prefix)
        {
            var cells = new Dictionary<XElement, string>(); int tableIndex = 0;
            foreach (var table in xml.Descendants(Word + "tbl"))
            {
                tableIndex++; int rowIndex = 0;
                foreach (var row in table.Elements(Word + "tr"))
                {
                    rowIndex++; int cellIndex = 0;
                    foreach (var cell in row.Elements(Word + "tc")) cells[cell] = $"Tableau {tableIndex}, ligne {rowIndex}, cellule {++cellIndex}";
                }
            }
            int paragraph = 0;
            foreach (var p in xml.Descendants(Word + "p"))
            {
                result.Check();
                paragraph++;
                var text = new StringBuilder();
                foreach (var node in p.Descendants().Where(n => n.Ancestors(Word + "p").FirstOrDefault() == p))
                {
                    if (node.Ancestors(Word + "del").Any()) continue;
                    if (node.Name == Word + "t") text.Append(node.Value);
                    else if (node.Name == Word + "tab") text.Append('\t');
                    else if (node.Name == Word + "br" || node.Name == Word + "cr") text.Append('\n');
                    if (text.Length > RelaisDocumentLimits.Characters) throw new InvalidDataException("Un paragraphe Word dépasse les limites de lecture.");
                }
                var location = prefix + "Paragraphe " + paragraph;
                if (p.Ancestors(Word + "tc").FirstOrDefault() is { } parent && cells.TryGetValue(parent, out var coordinates))
                    location = prefix + coordinates + " · paragraphe " + paragraph;
                result.Add(location, text.ToString());
            }
        }
    }

    private static int Xlsx(byte[] bytes, Collector result)
    {
        using var zip = Office(bytes, out var input); using var owned = input;
        var workbook = Load(zip, "xl/workbook.xml");
        if (workbook.Root?.Name != Sheet + "workbook") throw new InvalidDataException("Le fichier n’est pas un classeur XLSX reconnu.");
        var sheets = workbook.Descendants(Sheet + "sheet").ToList();
        if (sheets.Count is 0 or > RelaisDocumentLimits.Sheets) throw new InvalidDataException("Le classeur doit contenir entre une et cent feuilles.");
        if (sheets.Select(s => (string?)s.Attribute("name") ?? "").Distinct(StringComparer.OrdinalIgnoreCase).Count() != sheets.Count)
            throw new InvalidDataException("Le classeur contient des noms de feuilles ambigus.");
        var links = Load(zip, "xl/_rels/workbook.xml.rels");
        var shared = SharedStrings(zip, result);
        var (styles, formats) = Styles(zip);
        bool epoch1904 = (string?)workbook.Root.Element(Sheet + "workbookPr")?.Attribute("date1904") is "1" or "true";
        int formulas = 0, missing = 0, hidden = 0;
        foreach (var sheet in sheets)
        {
            result.Check();
            var name = (string?)sheet.Attribute("name") ?? "";
            if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || name.Any(char.IsControl)) throw new InvalidDataException("Le nom d’une feuille du classeur est invalide.");
            var id = (string?)sheet.Attribute(OfficeRelationship + "id");
            var relation = links.Descendants(Relationship + "Relationship").Where(r => (string?)r.Attribute("Id") == id).ToList();
            if (id is null || relation.Count != 1 || (string?)relation[0].Attribute("TargetMode") == "External")
                throw new InvalidDataException("Une feuille du classeur n’est pas un composant interne reconnu.");
            var target = (string?)relation[0].Attribute("Target") ?? "";
            var path = target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
            if (!path.StartsWith("xl/worksheets/", StringComparison.Ordinal) || path.Contains('\\') || path.Split('/').Any(s => s is ".." or "."))
                throw new InvalidDataException("Le chemin d’une feuille du classeur est invalide.");
            bool masked = (string?)sheet.Attribute("state") is "hidden" or "veryHidden"; if (masked) hidden++;
            using var stream = (zip.GetEntry(path) ?? throw new InvalidDataException("Une feuille du classeur est absente.")).Open();
            using var reader = Reader(stream);
            reader.MoveToContent();
            if (reader.LocalName != "worksheet" || reader.NamespaceURI != Sheet.NamespaceName) throw new InvalidDataException("Une feuille du classeur possède une structure illisible.");
            var group = new StringBuilder(); string first = "", last = "", context = "", contextLocation = "";
            bool contextDecided = false, hasContext = false; int previousRow = 0, rows = 0;
            void Flush()
            {
                if (group.Length == 0) return;
                result.Add($"Feuille « {name} »{(masked ? " (masquée)" : "")} · {first}{(first == last ? "" : ":" + last)}"
                    + (hasContext ? " · contexte " + contextLocation : ""), group.ToString());
                group.Clear(); first = last = ""; hasContext = false;
            }
            while (!reader.EOF)
            {
                result.Check();
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "row" || reader.NamespaceURI != Sheet.NamespaceName) { reader.Read(); continue; }
                var row = (XElement)XNode.ReadFrom(reader);
                int rowNumber = (int?)row.Attribute("r") ?? previousRow + 1;
                if (rowNumber <= previousRow || rowNumber > 1048576 || ++rows > 200000) throw new InvalidDataException("Les lignes du classeur dépassent les limites ou sont ambiguës.");
                previousRow = rowNumber; var cells = new List<(string Address, string Text)>(); var addresses = new HashSet<string>(StringComparer.Ordinal); long rowCharacters = 0;
                int nextColumn = 0;
                foreach (var cell in row.Elements(Sheet + "c"))
                {
                    var address = (string?)cell.Attribute("r") ?? ColumnName(nextColumn) + rowNumber;
                    var match = Regex.Match(address, @"^([A-Z]{1,3})([1-9][0-9]{0,6})$", RegexOptions.CultureInvariant);
                    if (!match.Success || !int.TryParse(match.Groups[2].Value, out var cellRow) || cellRow != rowNumber || Column(match.Groups[1].Value) >= 16384 || !addresses.Add(address))
                        throw new InvalidDataException("Une adresse de cellule du classeur est invalide ou dupliquée.");
                    nextColumn = Column(match.Groups[1].Value) + 1;
                    var type = (string?)cell.Attribute("t"); var cached = cell.Element(Sheet + "v"); var value = cached?.Value ?? "";
                    if (cell.Element(Sheet + "f") is not null)
                    {
                        formulas++;
                        if (cached is null || string.IsNullOrWhiteSpace(value) && type is not ("str" or "inlineStr"))
                        { missing++; cells.Add((address, address + " : [formule sans résultat enregistré]")); rowCharacters += 64; continue; }
                    }
                    if (type == "s")
                    {
                        if (!int.TryParse(value, out var index) || index < 0 || index >= shared.Count) throw new InvalidDataException("Une chaîne partagée du classeur est absente.");
                        value = shared[index];
                    }
                    else if (type == "inlineStr") value = Decode(string.Concat(cell.Element(Sheet + "is")?.Descendants(Sheet + "t").Select(t => t.Value) ?? []));
                    else if (type == "b") value = value switch { "1" => "Vrai", "0" => "Faux", _ => value };
                    else if (type is null or "n")
                    {
                        int style = (int?)cell.Attribute("s") ?? 0;
                        int formatId = style >= 0 && style < styles.Count ? styles[style] : 0;
                        value = Number(value, formatId, formats.GetValueOrDefault(formatId, ""), epoch1904);
                    }
                    else value = Decode(value);
                    if (cell.Element(Sheet + "f") is not null && !string.IsNullOrWhiteSpace(value)) value += " [valeur enregistrée, formule non recalculée]";
                    if (value.Length > RelaisDocumentLimits.Characters) throw new InvalidDataException("Une cellule du classeur est trop longue.");
                    if ((rowCharacters += value.Length + address.Length + 3) > RelaisDocumentLimits.Characters) throw new InvalidDataException("Une ligne du classeur dépasse les limites de lecture.");
                    if (!string.IsNullOrWhiteSpace(value)) cells.Add((address, address + " : " + value));
                }
                foreach (var cell in cells)
                {
                    if (group.Length > 0 && group.Length + cell.Text.Length + 3 > RelaisDocumentLimits.PassageCharacters) Flush();
                    if (group.Length == 0)
                    {
                        first = cell.Address;
                        if (context.Length > 0 && context.Length + cell.Text.Length + 1 <= RelaisDocumentLimits.PassageCharacters)
                        { group.Append(context).Append('\n'); hasContext = true; }
                    }
                    else group.Append("\n");
                    group.Append(cell.Text); last = cell.Address;
                    if (group.Length >= RelaisDocumentLimits.PassageCharacters) Flush();
                }
                // Repeat a short first source row as context, without assuming that it is an Excel header.
                // Its original cell addresses remain visible, and the locator distinguishes it from this block's cells.
                if (!contextDecided && cells.Count > 0)
                {
                    contextDecided = true;
                    if (cells.Sum(cell => cell.Text.Length + 1) <= 350)
                    {
                        context = string.Join('\n', cells.Select(cell => cell.Text));
                        contextLocation = cells[0].Address + (cells.Count > 1 ? ":" + cells[^1].Address : "");
                    }
                }
            }
            Flush();
        }
        if (formulas > 0) result.Warnings.Add($"{formulas} formule(s) : seules les valeurs enregistrées ont été lues, sans recalcul.");
        if (missing > 0) result.Warnings.Add($"{missing} formule(s) sans résultat enregistré : leurs valeurs restent inconnues. Recalculez puis enregistrez le classeur dans Excel pour les fournir.");
        if (hidden > 0) result.Warnings.Add($"{hidden} feuille(s) masquée(s) sont incluses et identifiées dans les passages.");
        if (zip.Entries.Any(e => e.FullName.StartsWith("xl/externalLinks/", StringComparison.Ordinal))) result.Warnings.Add("Les liens externes du classeur n’ont pas été ouverts.");
        return sheets.Count;
    }

    private static List<string> SharedStrings(ZipArchive zip, Collector result)
    {
        var items = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") is not { } entry) return items;
        using var stream = entry.Open(); using var reader = Reader(stream); int characters = 0;
        while (!reader.EOF)
        {
            result.Check();
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "si" || reader.NamespaceURI != Sheet.NamespaceName) { reader.Read(); continue; }
            var element = (XElement)XNode.ReadFrom(reader);
            var text = Decode(string.Concat(element.Descendants(Sheet + "t").Select(t => t.Value)));
            characters = checked(characters + text.Length);
            if (characters > RelaisDocumentLimits.Characters || items.Count >= 200000) throw new InvalidDataException("Les textes partagés du classeur dépassent les limites d’import.");
            items.Add(text);
        }
        return items;
    }

    private static (List<int> Styles, Dictionary<int, string> Formats) Styles(ZipArchive zip)
    {
        if (zip.GetEntry("xl/styles.xml") is null) return ([], []);
        var xml = Load(zip, "xl/styles.xml"); var formats = new Dictionary<int, string>();
        foreach (var format in xml.Descendants(Sheet + "numFmt"))
            if (int.TryParse((string?)format.Attribute("numFmtId"), out var id)) formats[id] = (string?)format.Attribute("formatCode") ?? "";
        return (xml.Root?.Element(Sheet + "cellXfs")?.Elements(Sheet + "xf").Select(e => (int?)e.Attribute("numFmtId") ?? 0).ToList() ?? [], formats);
    }

    private static string Number(string value, int id, string format, bool epoch1904)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) return value;
        var visible = Regex.Replace(format, "\"[^\"]*\"|\\\\.|\\[[^\\]]*\\]", "");
        bool date = id is >= 14 and <= 17 or 22 || Regex.IsMatch(visible, "[yd]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (date)
        {
            if (!epoch1904 && number >= 60 && number < 61) return "1900-02-29 (date historique Excel)";
            try { return DateTime.FromOADate(number + (epoch1904 ? 1462 : number < 60 ? 1 : 0)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); }
            catch (ArgumentException) { return value; }
        }
        if (id is 9 or 10 || visible.Contains('%')) return (number * 100).ToString("G15", CultureInfo.InvariantCulture) + " %";
        if (Regex.IsMatch(format, "^0{2,32}$", RegexOptions.CultureInvariant) && ulong.TryParse(value, out var padded)) return padded.ToString(new string('0', format.Length), CultureInfo.InvariantCulture);
        return value;
    }
    private static string Decode(string text) => Regex.Replace(text, "_x([0-9A-Fa-f]{4})_", m => ((char)int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString());
    private static int Column(string letters) { int value = 0; foreach (char letter in letters) value = value * 26 + letter - 'A' + 1; return value - 1; }
    private static string ColumnName(int column)
    {
        if (column >= 16384) throw new InvalidDataException("La ligne dépasse les colonnes d’un classeur Excel.");
        var name = ""; for (int n = column + 1; n > 0; n = (n - 1) / 26) name = (char)('A' + (n - 1) % 26) + name; return name;
    }
}
