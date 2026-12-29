using System.Text.Json;
using GlpiPilot.Core;

// No network access. The picker is replaced with its nullable path result.
object? Pick(string? path)
{
    try { return new { cancelled = path is null, folder = path is null ? "" : SharedUpdateSource.ValidateFolder(path) }; }
    catch (InvalidDataException) { return null; }
}
object? Save(string? path)
{
    string folder = (path ?? "").Trim();
    try { return new { folder = folder.Length == 0 ? "" : SharedUpdateSource.ValidateFolder(folder) }; }
    catch (InvalidDataException) { return null; }
}
var rows = new string?[] { null, "", " ", @"C:\", @"C:\Temp\", @"C:\Temp\..\Test", " C:/Temp/Test/ ",
    @"\\example.invalid\test\", @"\\example.invalid\test\GLPI\", @"C:subdir", "relative", "C:\\Temp\\x\ny", "http://example.invalid" }
    .Select(path => new { path, pick = Pick(path), save = Save(path) });
File.WriteAllText(args.Single(), JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }).Replace("\r\n","\n") + "\n");
