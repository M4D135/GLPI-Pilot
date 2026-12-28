using System.Text;
using System.Text.Json;
using GlpiPilot.Core;

// Value-only inputs. Neither the system clipboard nor user documents are opened.
var cases = new List<object>();
var ct = CancellationToken.None;
var dir = Directory.CreateTempSubdirectory("pilot-copy-");
try
{
    void Sample(string text, string ext = "", Encoding? encoding = null)
    {
        byte[]? body = null;
        try
        {
            RelaisFileTable table;
            if (ext == "") table = RelaisFileTable.Paste(text, ct);
            else
            {
                var path = Path.Combine(dir.FullName, "sample." + ext);
                var codec = encoding ?? new UTF8Encoding(false);
                body = [.. codec.GetPreamble(), .. codec.GetBytes(text)];
                File.WriteAllBytes(path, body);
                table = RelaisFileTable.Load(path, ct);
            }
            var plans = new List<object>();
            foreach (var (columns,scrub) in new (int[],bool)[] { (table.SuggestedColumns,true), ([],true), ([0],false), ([],false) })
            {
                var preview = table.Preview(columns, scrub, ct);
                var copies = new[] { "csv", "tsv", "txt", "md" }.ToDictionary(x => x, x => table.Export(x, columns, scrub, ct));
                plans.Add(new { columns, scrub, preview, copies });
            }
            cases.Add(new { text, ext, body, table.Headers, table.RowCount, table.Tabular, table.SuggestedColumns, table.Warnings, plans });
        }
        catch (InvalidDataException ex) { cases.Add(new { text, ext, body, error = ex.Message }); }
    }
    Sample("Nom;Équipe;Téléphone;Notes\r\nExemple;A;01 02 03 04 05;test@example.invalid\r\n");
    Sample("sep=,\r\nA,B,\r\n\"x,\"\"y\"\"\",\"ligne\r\nsuivante\",OK\r\ncourt\r\n\r\n");
    Sample("exemple, avec ponctuation\ntexte libre\n");
    Sample("a\tb\nun\tdeux\r\n\t3\t4");
    Sample("Sujet;Détail\n=test; @test\n'valeur;＋test\n-12;\u200B－4\n+3;\"\"\"alpha\"\"\"\n5;@autre\n6;fin");
    Sample("extraits\n<é>&'\" [ok] *b_d* \u0060e\u0060 \\ | 🌍", "md");
    Sample("idx;donnée\n1;2001:db8::1\n2;192.0.2.1\n3;AA:BB:CC:DD:EE:FF\n4;note dans C:\\Users\\Fictif\\Documents");
    Sample("foo;bar\r\n1;FR76 0000 0000 0000 0000 0000 000\r\n2;u+x@example.invalid","csv");
    Sample("Prénom\tLibellé\tHeure\nZéro\tà\t12:45:00","tsv", Encoding.Unicode);
    Sample("Informations\tRésumé\n☃\tréglage", "tsv", Encoding.BigEndianUnicode);
    Sample("Étape;Coût\nVérifier;4 €","csv",CodePagesEncodingProvider.Instance.GetEncoding(1252));
    Sample("Colonne simple\nLigne","csv");
    Sample("Une;autre\nDonnée;la suite","txt");
    Sample("A;B\n\"un;deux\";fin","csv");
    Sample("abc,\"non fermé", "csv");
    Sample("a,b\n\"valeur\"x,suite","csv");
    Sample("a\tb\nab\"c\td");
    Sample("abc\0def");
    Sample("  ");
    Sample("sep=;\n");
    Sample("\uFEFFObjet\tDate");
    Sample(string.Join(";",Enumerable.Repeat("x",257)),"csv");
    Sample("Col1;Col2\r\n" + string.Concat(Enumerable.Repeat("1;ok\r\n",100)) + "2;apres@example.invalid","csv");
    File.WriteAllText(args.Single(), JsonSerializer.Serialize(cases, new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
}
finally { dir.Delete(true); }
