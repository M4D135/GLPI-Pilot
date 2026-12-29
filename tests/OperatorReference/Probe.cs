// Static profile choices only, never inspect or modify the test account's registry.
using GlpiPilot.Core;
using System.Text.Json;
var results=new[]{"admin","tech","user"}.Select(ceiling=>new{ceiling,choices=AdministrationCapabilities.Choices(ceiling)});
File.WriteAllText(args.Single(),JsonSerializer.Serialize(results,new JsonSerializerOptions(JsonSerializerDefaults.Web){WriteIndented=true}).Replace("\r\n","\n")+"\n");
