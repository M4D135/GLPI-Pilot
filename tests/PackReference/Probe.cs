using GlpiPilot.Core;
using System.Text.Json;
var root = Directory.CreateTempSubdirectory("GLPI-Pilot-Checks-");
try
{
    Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE","1");
    Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",root.FullName);
    var app = Directory.CreateDirectory(Path.Combine(root.FullName,"Client")).FullName;
    var file = DeploymentConfigurationService.FileName;
    var cases = new List<object>();
    var files = new List<string>();
    void Run(string relative="", string content=""){
        if(relative.Length>0) {
            var path = Path.Combine(app,relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,content);
            files.Add(relative);
        }
        var state=DeploymentConfigurationInitializer.State(app,AppPaths.DataRoot,"6.4.0");
        var components=PackComponents.Known.Select(id=>PackComponents.Status(id,app)).ToArray();
        cases.Add(new {files=files.ToArray(),known=components, path=Path.GetRelativePath(app,state.SeedPath).Replace('\\','/'),
            state.SeedStatus,state.DefaultSha256,state.FileName,offer=state.Offer.Available});
    }
    Run();
    Run("wad/.playwright/node/win32_x64/node.exe");
    Run("wad/.playwright/package/cli.js");
    Run("wad/runtime/webview2/msedgewebview2.exe");
    Run("wad/.local-browsers/firefox-123/firefox/firefox.exe");
    Run(file,"{}");
    Run("wad/"+file,"{}");
    File.WriteAllBytes(args[0],JsonSerializer.SerializeToUtf8Bytes(cases,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
}
finally {root.Delete(true);}
