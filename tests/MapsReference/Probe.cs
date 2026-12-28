// The original operation is inserted by Prepare.ps1. The host captures text in memory.
using System.Text.Json;
using GlpiPilot.Core;
var city = new CityDefinition { Id="C", Name="Commune", PostalCode="01000", Latitude=1, Longitude=2 };
var points = new[]{
    EmbeddedMapsService.ForCity(city),
    EmbeddedMapsService.ForSite(new SiteDefinition { Id="S", Name="Annexe", CityId="C" }, city),
    EmbeddedMapsService.ForSite(new SiteDefinition { Id="Z", Name="Agence", CityId="C", Address="3 rue Test", Latitude=-90, Longitude=180 }, city),
    EmbeddedMapsService.ForSite(new SiteDefinition { Id="N", Name="Bureau" }, null)
};
var operations = new List<object>();
foreach (var key in new[] {"", "PAR", "LYO", "NUL", "EXT", "CANCEL"}) {
    var probe=new MapCapture();
    object? result=null;
    string? failure=null;
    try { result=await probe.Copy(key); }
    catch (InvalidDataException e) { failure=e.Message; }
    catch (OperationCanceledException) { failure="cancelled"; }
    operations.Add(new {key,result,failure,text=probe.Host.Result});
}
File.WriteAllText(args.Single(), JsonSerializer.Serialize(new {points,operations}));
sealed class MapCapture
{
    internal sealed record Ticket(string Id,string PlaceKey);
    internal sealed record Location(string Key);
    internal sealed record View(Ticket[] Tickets,Location[] Locations);
    private static View MapWorkspaceRequire(JsonElement _) => new(
        [new("42","PAR"),new("","PAR"),new("75","LYO"),new("42","PAR"),new("","NUL"),new("81","")],
        [new("PAR"),new("LYO"),new("NUL")]);
    private static string Text(JsonElement args,string field,int length) => args.GetProperty(field).GetString()!;
    public sealed class Clipboard {
        public string? Result;
        public Task SetClipboardAsync(string text) { Result=text;return Task.CompletedTask; }
    }
    public Clipboard Host { get; }=new();
    public Task<object?> Copy(string key) => MapWorkspaceCopyIdsAsync(
        JsonSerializer.SerializeToElement(new {placeKey=key=="CANCEL"?"":key}),new CancellationToken(key=="CANCEL"));
    // INSERT_ORIGINAL_OPERATION
}
