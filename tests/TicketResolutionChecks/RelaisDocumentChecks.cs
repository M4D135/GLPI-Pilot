using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using GlpiPilot.Core;

internal static class RelaisDocumentChecks
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string X = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string P = "http://schemas.openxmlformats.org/package/2006/relationships";

    internal static async Task RunAsync(string root)
    {
        var folder = Path.Combine(root, "documents-checks"); Directory.CreateDirectory(folder);
        Text(); Office(); Pdf();
        await StorageAsync(folder);
    }

    private static void Text()
    {
        var read = Extract(Encoding.UTF8.GetBytes("# VPN\n\nLa passerelle Atlas utilise le port 443.\nNe pas ouvrir le port 80.\n"), "guide.md");
        Require(read.Format == "md" && read.Passages.Any(p => p.Text == "# VPN") && read.Passages.Any(p => p.Location.Contains("3") && p.Text.Contains("port 443")), "Markdown original et lignes");
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("Procédure de réparation\nCafé français")).ToArray();
        Require(Extract(utf16, "guide.txt").Passages.Any(p => p.Text.Contains("Café français")), "BOM UTF-16");
        var legacy = Extract([0x43, 0x61, 0x66, 0xe9], "ancien.txt");
        Require(legacy.Passages.Single().Text == "Café" && legacy.Warnings.Single().Contains("Windows-1252"), "texte Windows avec encodage annoncé");
        var longLine = new string('a', 898) + "😀" + new string('b', 910);
        var chunks = Extract(Encoding.UTF8.GetBytes(longLine), "long.txt").Passages;
        Require(chunks.Count == 3 && chunks.All(c => c.Text.Length <= RelaisDocumentLimits.PassageCharacters) && string.Concat(chunks.Select(c => c.Text)) == longLine, "aucune coupure de paire UTF-16, aucun caractère perdu");
        Refused<InvalidDataException>(() => Extract([0, 0, 0, 0, 1, 2, 3], "binaire.txt"), "binaire nommé texte");
        Refused<InvalidDataException>(() => Extract(Encoding.UTF8.GetBytes("bonjour"), "fichier.exe"), "format inconnu");
        Refused<InvalidDataException>(() => Extract(Encoding.UTF8.GetBytes(" \n\t"), "vide.txt"), "texte vide");
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        Refused<OperationCanceledException>(() => RelaisDocumentTextReader.Extract(Encoding.UTF8.GetBytes("texte"), "texte.txt", cancel.Token), "lecture annulée");
    }

    private static void Office()
    {
        var docx = Archive(new Dictionary<string, string>
        {
            ["word/document.xml"] = $"""
                <w:document xmlns:w="{W}"><w:body>
                  <w:p><w:r><w:t>Procédure Atlas</w:t></w:r></w:p>
                  <w:p><w:r><w:t>Ouvrir </w:t></w:r><w:hyperlink><w:r><w:t>la console</w:t></w:r></w:hyperlink><w:r><w:tab/><w:t>locale.</w:t></w:r><w:del><w:r><w:delText>instruction supprimée</w:delText></w:r></w:del></w:p>
                  <w:tbl><w:tr><w:tc><w:p><w:r><w:t>Erreur E42</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Remplacer le galet</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
                </w:body></w:document>
                """,
            ["word/header1.xml"] = $"<w:hdr xmlns:w=\"{W}\"><w:p><w:r><w:t>Service informatique</w:t></w:r></w:p></w:hdr>"
        });
        var word = Extract(docx, "procédure.docx");
        Require(word.Passages.Any(p => p.Text.Contains("Ouvrir la console\tlocale.")) && word.Passages.All(p => !p.Text.Contains("instruction supprimée")), "Word texte, tabulation, lien affiché et suppression");
        Require(word.Passages.Any(p => p.Location.Contains("Tableau 1, ligne 1, cellule 2") && p.Text == "Remplacer le galet"), "Word coordonnées tableau");
        Require(word.Passages.Any(p => p.Location.Contains("En-tête") && p.Text == "Service informatique") && word.Pages == 0, "Word en-tête et absence de pagination inventée");

        var xlsx = Workbook(); var excel = Extract(xlsx, "procédures.xlsx");
        var body = string.Join('\n', excel.Passages.Select(p => p.Text));
        Require(excel.Pages == 2 && body.Contains("A1 : Intervention") && body.Contains("B2 : 7") && body.Contains("C2 : [formule sans résultat enregistré]"), "Excel valeurs et formule sans résultat distinguées");
        Require(body.Contains("D2 : 2022-01-01") && body.Contains("E2 : 12.5 %") && body.Contains("A3 : Vrai"), "Excel dates, pourcentages et booléens");
        Require(excel.Warnings.Any(w => w.Contains("sans résultat")) && excel.Warnings.Any(w => w.Contains("masquée")) && excel.Passages.Any(p => p.Location.Contains("Annexe") && p.Location.Contains("masquée") && p.Text.Contains("Donnée annexe")), "Excel feuilles et limites explicites");
        Require(!body.Contains("WEBSERVICE") && !body.Contains("http"), "formule et lien externe jamais évalués ni copiés comme valeur");
        var largeTable = Extract(Archive(new()
        {
            ["xl/workbook.xml"] = $"<workbook xmlns=\"{X}\" xmlns:r=\"{R}\"><sheets><sheet name=\"Équipe\" r:id=\"r1\"/></sheets></workbook>",
            ["xl/_rels/workbook.xml.rels"] = $"<Relationships xmlns=\"{P}\"><Relationship Id=\"r1\" Target=\"worksheets/sheet1.xml\"/></Relationships>",
            ["xl/worksheets/sheet1.xml"] = $"<worksheet xmlns=\"{X}\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>Technicien</t></is></c><c r=\"B1\" t=\"inlineStr\"><is><t>Compétences</t></is></c></row>"
                + string.Concat(Enumerable.Range(2, 20).Select(i => $"<row r=\"{i}\"><c r=\"A{i}\" t=\"inlineStr\"><is><t>Personne {i}</t></is></c><c r=\"B{i}\" t=\"inlineStr\"><is><t>{new string('a', 100)}</t></is></c></row>")) + "</sheetData></worksheet>"
        }), "équipe.xlsx");
        Require(largeTable.Passages.Count > 1 && largeTable.Passages.Skip(1).All(p => p.Text.Contains("A1 : Technicien") && p.Text.Contains("B1 : Compétences") && p.Location.Contains("contexte A1:B1")), "Excel conserve les libellés originaux lors du découpage des grands tableaux");
        Refused<InvalidDataException>(() => Extract(Workbook(external: true), "extérieur.xlsx"), "feuille externe refusée");
        Refused<InvalidDataException>(() => Extract(Archive(new() { ["../word/document.xml"] = "x" }), "dangereux.docx"), "chemin Office ambigu");
        Refused<InvalidDataException>(() => Extract(Archive(new() { ["word/document.xml"] = $"<!DOCTYPE x [<!ENTITY e SYSTEM 'file:///etc/passwd'>]><w:document xmlns:w=\"{W}\"><w:body><w:p><w:r><w:t>&e;</w:t></w:r></w:p></w:body></w:document>" }), "entité.docx"), "entité XML interdite");
        Refused<InvalidDataException>(() => Extract(Encoding.ASCII.GetBytes("not a zip"), "endommagé.docx"), "archive endommagée");
        var repeat = new string('a', 1_000_000);
        Refused<InvalidDataException>(() => Extract(Archive(new()
        {
            ["xl/workbook.xml"] = $"<workbook xmlns=\"{X}\" xmlns:r=\"{R}\"><sheets><sheet name=\"Test\" r:id=\"r1\"/></sheets></workbook>",
            ["xl/_rels/workbook.xml.rels"] = $"<Relationships xmlns=\"{P}\"><Relationship Id=\"r1\" Target=\"worksheets/sheet1.xml\"/></Relationships>",
            ["xl/sharedStrings.xml"] = $"<sst xmlns=\"{X}\"><si><t>{repeat}</t></si></sst>",
            ["xl/worksheets/sheet1.xml"] = $"<worksheet xmlns=\"{X}\"><sheetData><row r=\"1\">" + string.Concat("ABCDEFGH".Select(c => $"<c r=\"{c}1\" t=\"s\"><v>0</v></c>")) + "</row></sheetData></worksheet>"
        }), "répétitions.xlsx"), "la répétition de chaînes partagées ne peut amplifier une ligne sans limite");
    }

    private static void Pdf()
    {
        var read = Extract(PdfBytes("Page one VPN Atlas port 443", "Page two replace the cable"), "guide.pdf");
        Require(read.Pages == 2 && read.Passages.Any(p => p.Location == "Page 1" && p.Text.Contains("VPN Atlas")) && read.Passages.Any(p => p.Location == "Page 2" && p.Text.Contains("replace the cable")), "PDF vraies pages et texte");
        using (var compressed = new MemoryStream())
        {
            using (var zip = new ZLibStream(compressed, CompressionLevel.Fastest, true)) zip.Write(Encoding.ASCII.GetBytes("BT /F1 12 Tf 25 700 Td (Compressed VPN text) Tj ET"));
            Require(Extract(PdfStreams((compressed.ToArray(), " /Filter /FlateDecode")), "compressé.pdf").Passages.Single().Text.Contains("Compressed VPN text"), "PDF Flate standard lu par les filtres bornés");
        }
        using (var compressed = new MemoryStream())
        {
            using (var zip = new ZLibStream(compressed, CompressionLevel.Fastest, true))
            {
                var block = Enumerable.Repeat((byte)' ', 1024 * 1024).ToArray();
                for (int i = 0; i < 33; i++) zip.Write(block);
            }
            Refused<InvalidDataException>(() => Extract(PdfStreams((compressed.ToArray(), " /Filter /FlateDecode")), "expansion.pdf"), "décompression PDF bornée avant allocation du résultat");
        }
        Refused<InvalidDataException>(() => Extract(PdfBytes(""), "scan.pdf"), "PDF sans texte nécessite OCR");
        Refused<InvalidDataException>(() => Extract(Encoding.ASCII.GetBytes("%PDF-1.4 broken"), "endommagé.pdf"), "PDF endommagé");
    }

    private static async Task StorageAsync(string folder)
    {
        var path = Path.Combine(folder, "guide.md");
        var original = Encoding.UTF8.GetBytes("# Atlas\n\nPour réparer le VPN Neptune, remplacer le câble violet.\n\nFORGET_PRIVATE_SENTINEL_64952");
        await File.WriteAllBytesAsync(path, original);
        var database = Path.Combine(folder, "Documents", RelaisDocumentStore.FileName); var store = new RelaisDocumentStore(database);
        var imported = await store.ImportAsync(path, default); var item = imported.Item;
        Require(!imported.AlreadyKnown && item.Format == "md" && item.PassageCount == 3 && item.EmbeddedPassages == 0 && item.AnalysisState == "pending", "import atomique et progression initiale");
        Require(item.ContentHash == Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant(), "empreinte des octets originaux");
        Require((await store.OriginalAsync(item.Id, default))!.Bytes.SequenceEqual(original), "original conservé sans transformation");
        var renamed = Path.Combine(folder, "copie.md"); await File.WriteAllBytesAsync(renamed, original);
        Require((await store.ImportAsync(renamed, default)) is { AlreadyKnown: true, Item.Id: var same } && same == item.Id && (await store.ListAsync(default)).Count == 1, "réimport identique dédupliqué");
        var passages = await store.PassagesAsync(item.Id, default);
        var found = await store.SearchAsync("Neptune câble", 10, default);
        Require(found.Count == 1 && found[0].Passage.Text.Contains("câble violet") && found[0].Document.Id == item.Id, "recherche plein texte citant le passage source");
        Require((await store.ReadPassageAsync(found[0].Passage.Id, default))!.Passage.ContentHash == found[0].Passage.ContentHash, "lecture du passage et empreinte");
        await store.AnalysisAsync(item.Id, item.ContentHash, "qwen-test", "SUMMARY_ONLY_GALACTIQUE", default, 1, "partial", "Un passage analysé");
        Require((await store.GetAsync(item.Id, default)) is { AnalyzedPassages: 1, AnalysisState: "partial" }, "analyse partielle reprise");
        Require((await store.SearchAsync("GALACTIQUE", 10, default)).Count == 0, "résumé généré jamais indexé comme source originale");
        await RefusedAsync<InvalidDataException>(() => store.AnalysisAsync(item.Id, item.ContentHash, "qwen-test", "incomplet", default, 1, "ready"), "analyse incomplète déclarée prête refusée");
        await RefusedAsync<InvalidOperationException>(() => store.AnalysisAsync(item.Id, new string('0', 64), "qwen-test", "périmé", default), "écriture d’une analyse périmée refusée");
        await store.SaveVectorsAsync(item.Id, item.ContentHash, RelaisVectors.Model, [new(passages[0].Id, passages[0].ContentHash, [127, 0, 5])], default);
        Require((await store.GetAsync(item.Id, default))!.EmbeddedPassages == 1 && (await store.MissingVectorsAsync(item.Id, RelaisVectors.Model, default)).Count == 2, "index partiel et reprise du travail restant");
        var vectors = await store.VectorsAsync(RelaisVectors.Model, default);
        Require(vectors.Count == 1 && vectors[0].DocumentHash == item.ContentHash && vectors[0].Passage.Id == passages[0].Id && vectors[0].Vector.SequenceEqual(new byte[] { 127, 0, 5 }), "vecteur lié au document et passage exacts");
        await RefusedAsync<InvalidDataException>(() => store.IndexStateAsync(item.Id, item.ContentHash, "ready", "", default), "index partiel déclaré prêt refusé");
        await RefusedAsync<InvalidOperationException>(() => store.SaveVectorsAsync(item.Id, item.ContentHash, RelaisVectors.Model, [new(passages[1].Id, new string('0', 64), [127, 1, 1])], default), "vecteur périmé refusé");
        await RefusedAsync<InvalidDataException>(() => store.SaveVectorsAsync(item.Id, item.ContentHash, RelaisVectors.Model, [new(passages[1].Id, passages[1].ContentHash, [0, 0, 0])], default), "vecteur nul refusé");
        await store.SaveVectorsAsync(item.Id, item.ContentHash, RelaisVectors.Model, passages.Skip(1).Select(p => new RelaisDocumentVector(p.Id, p.ContentHash, [1, 127, 0])).ToArray(), default);
        await store.IndexStateAsync(item.Id, item.ContentHash, "ready", "Tous les passages indexés", default);
        await store.AnalysisAsync(item.Id, item.ContentHash, "qwen-test", "Analyse terminée, distincte de la source.", default);
        Require((await new RelaisDocumentStore(database).GetAsync(item.Id, default)) is { EmbeddedPassages: 3, IndexState: "ready", AnalyzedPassages: 3, AnalysisState: "ready" }, "résultats conservés après réouverture");
        await store.EnabledAsync(item.Id, false, default);
        Require((await store.SearchAsync("Neptune", 10, default)).Count == 0 && (await store.VectorsAsync(RelaisVectors.Model, default)).Count == 0 && await store.ReadPassageAsync(passages[0].Id, default) is null, "document désactivé absent de toute recherche");
        Require(await store.ReadPassageAsync(passages[0].Id, default, enabledOnly: false) is not null && !await store.CurrentAsync(item.Id, item.ContentHash, passages[0].Id, passages[0].ContentHash, default), "aperçu explicite possible mais citation désactivée invalide");
        await store.EnabledAsync(item.Id, true, default);
        Require(await store.CurrentAsync(item.Id, item.ContentHash, passages[0].Id, passages[0].ContentHash, default), "réactivation conserve source et index");
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            await RefusedAsync<OperationCanceledException>(() => store.ImportAsync(path, cancellation.Token), "import annulé");
            await RefusedAsync<OperationCanceledException>(() => store.RemoveAsync(item.Id, cancellation.Token), "retrait annulé sans perte");
        }
        var bad = Path.Combine(folder, "bad.pdf"); await File.WriteAllBytesAsync(bad, Encoding.ASCII.GetBytes("broken"));
        await RefusedAsync<InvalidDataException>(() => store.ImportAsync(bad, default), "import invalide sans perte");
        Require((await store.ListAsync(default)).Count == 1, "les erreurs préservent les documents existants");
        Require(await store.RemoveAsync(item.Id, default) && !await store.RemoveAsync(item.Id, default), "retrait complet idempotent");
        Require((await store.ListAsync(default)).Count == 0 && (await store.SearchAsync("Neptune", 10, default)).Count == 0 && (await store.VectorsAsync(RelaisVectors.Model, default)).Count == 0 && await store.OriginalAsync(item.Id, default) is null, "source, index, analyse et vecteurs retirés ensemble");
        Require(!Encoding.UTF8.GetString(await File.ReadAllBytesAsync(database)).Contains("FORGET_PRIVATE_SENTINEL_64952", StringComparison.Ordinal), "texte supprimé purgé des pages SQLite et segments FTS");
        await RefusedAsync<InvalidDataException>(() => store.GetAsync("../../outside", default), "identifiant opaque uniquement");
    }

    private static byte[] Workbook(bool external = false) => Archive(new Dictionary<string, string>
    {
        ["xl/workbook.xml"] = $"<workbook xmlns=\"{X}\" xmlns:r=\"{R}\"><sheets><sheet name=\"Procédures\" sheetId=\"1\" r:id=\"r1\"/><sheet name=\"Annexe\" sheetId=\"2\" state=\"hidden\" r:id=\"r2\"/></sheets></workbook>",
        ["xl/_rels/workbook.xml.rels"] = $"<Relationships xmlns=\"{P}\"><Relationship Id=\"r1\" Target=\"{(external ? "https://invalid.example/sheet.xml" : "worksheets/sheet1.xml")}\"{(external ? " TargetMode=\"External\"" : "")}/><Relationship Id=\"r2\" Target=\"worksheets/sheet2.xml\"/></Relationships>",
        ["xl/sharedStrings.xml"] = $"<sst xmlns=\"{X}\"><si><r><t>Inter</t></r><r><t>vention</t></r></si></sst>",
        ["xl/styles.xml"] = $"<styleSheet xmlns=\"{X}\"><cellXfs count=\"3\"><xf numFmtId=\"0\"/><xf numFmtId=\"14\"/><xf numFmtId=\"9\"/></cellXfs></styleSheet>",
        ["xl/worksheets/sheet1.xml"] = $"""
            <worksheet xmlns="{X}"><sheetData>
              <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="inlineStr"><is><t>Valeur</t></is></c></row>
              <row r="2"><c r="A2" t="inlineStr"><is><t>VPN Atlas</t></is></c><c r="B2"><f>3+4</f><v>7</v></c><c r="C2"><f>WEBSERVICE("https://invalid.example/")</f></c><c r="D2" s="1"><v>44562</v></c><c r="E2" s="2"><v>0.125</v></c></row>
              <row r="3"><c r="A3" t="b"><v>1</v></c></row>
            </sheetData></worksheet>
            """,
        ["xl/worksheets/sheet2.xml"] = $"<worksheet xmlns=\"{X}\"><sheetData><row r=\"8\"><c r=\"C8\" t=\"inlineStr\"><is><t>Donnée annexe</t></is></c></row></sheetData></worksheet>"
    });

    private static byte[] Archive(Dictionary<string, string> files)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            foreach (var file in files) { using var writer = new StreamWriter(zip.CreateEntry(file.Key).Open(), new UTF8Encoding(false)); writer.Write(file.Value); }
        return output.ToArray();
    }
    private static byte[] PdfBytes(params string[] pages) => PdfStreams(pages.Select(text =>
    {
        var content = text.Length == 0 ? "" : "BT /F1 12 Tf 25 700 Td (" + text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)") + ") Tj ET";
        return (Encoding.ASCII.GetBytes(content), "");
    }).ToArray());

    private static byte[] PdfStreams(params (byte[] Bytes, string Filter)[] pages)
    {
        // A genuine, minimal PDF with xref offsets; no external fixture or office application is needed.
        var objects = new List<string> { "<< /Type /Catalog /Pages 2 0 R >>", "" , "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>" };
        var pageIds = new List<int>();
        foreach (var content in pages)
        {
            int page = objects.Count + 1, contents = page + 1; pageIds.Add(page);
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> /Contents {contents} 0 R >>");
            objects.Add($"<< /Length {content.Bytes.Length}{content.Filter} >>\nstream\n{Encoding.Latin1.GetString(content.Bytes)}\nendstream");
        }
        objects[1] = "<< /Type /Pages /Count " + pages.Length + " /Kids [" + string.Join(' ', pageIds.Select(id => id + " 0 R")) + "] >>";
        var output = new StringBuilder("%PDF-1.4\n"); var offsets = new List<int>();
        for (int i = 0; i < objects.Count; i++) { offsets.Add(Encoding.Latin1.GetByteCount(output.ToString())); output.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n"); }
        int xref = Encoding.Latin1.GetByteCount(output.ToString());
        output.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (int offset in offsets) output.Append(offset.ToString("D10")).Append(" 00000 n \n");
        output.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.Latin1.GetBytes(output.ToString());
    }
    private static RelaisDocumentExtracted Extract(byte[] bytes, string name) => RelaisDocumentTextReader.Extract(bytes, name, default);
    private static void Require(bool good, string why) { if (!good) throw new InvalidOperationException("Documents : " + why); }
    private static void Refused<T>(Action action, string why) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidOperationException("Documents : " + why + " n’a pas été refusé.");
    }
    private static async Task RefusedAsync<T>(Func<Task> action, string why) where T : Exception
    {
        try { await action(); } catch (T) { return; }
        throw new InvalidOperationException("Documents : " + why + " n’a pas été refusé.");
    }
}
