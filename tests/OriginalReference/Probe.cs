using GlpiPilot.Core;
using System.Text.Json;
var defaults = new AppSettings();
defaults.Normalize();
defaults.ExportFolder = "";
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var payload = JsonSerializer.SerializeToUtf8Bytes(new {
    defaults,
    zoom = new[]{-1,74,75,77,78,100,121,125,149,150,151,500}.Select(input=>new {input,output=AppSettings.NormalizeInterfaceZoom(input)})
}, json);
if (System.Text.Encoding.UTF8.GetString(payload).Contains(":\\\\")) throw new InvalidDataException("Local path in reference settings");
// Dashboard widget GUIDs are generated on construction. Keep references
// consistent but reproducible, without using a workstation profile.
var ids = new Dictionary<string,string>();
var text = System.Text.Encoding.UTF8.GetString(payload);
text = System.Text.RegularExpressions.Regex.Replace(text, "[0-9a-f]{32}", m => {
    if (!ids.TryGetValue(m.Value, out string? id))
        ids[m.Value] = id = (ids.Count+1).ToString("x32");
    return id;
});
File.WriteAllText(args[0],text);
