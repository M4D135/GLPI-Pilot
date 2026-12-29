// Build an isolated deployment fixture for the Rust writer. No production profile.
using GlpiPilot.Core;
using System.Text.Json;
var root=Directory.CreateTempSubdirectory("GLPI-Pilot-Checks-").FullName;
Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_MODE","1");
Environment.SetEnvironmentVariable("GLPI_PILOT_TEST_ROOT",root);
try{
 var cfg=DeploymentConfigurationService.Capture(new AppSettings(),root);
 cfg.AppVersion="6.3.1";
 cfg.Settings.Theme="light";
 cfg.Settings.InterfaceZoomPercent=115;
 var original=DeploymentConfigurationService.Serialize(cfg);
 var name="../reports/export-template.json";
 var text=System.Text.Encoding.UTF8.GetString(original);
 if(text.Contains("GLPI-Pilot-Checks-")||text.Contains(@"Users\\",StringComparison.OrdinalIgnoreCase))throw new Exception("Test profile leaked");
 if(!File.Exists(name)) File.WriteAllBytes(name,original);
 var path="../reports/export-output.json";
 if(File.Exists(path)){
 var initial=DeploymentConfigurationService.Read(name,root);
 var saved=DeploymentConfigurationService.Read(path,root);
 var result=new{saved.Configuration.Settings.Theme,saved.Configuration.Settings.InterfaceZoomPercent,
  policy=JsonSerializer.Serialize(initial.Configuration.UpdatePolicy)==JsonSerializer.Serialize(saved.Configuration.UpdatePolicy),
  options=JsonSerializer.Serialize(initial.Configuration.Options)==JsonSerializer.Serialize(saved.Configuration.Options),
  library=initial.Configuration.Library.GetRawText()==saved.Configuration.Library.GetRawText(),
  assistant=initial.Configuration.Assistant.GetRawText()==saved.Configuration.Assistant.GetRawText()};
 File.WriteAllText(args.Single(),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}).Replace("\r\n","\n")+"\n");
 }
}finally{Directory.Delete(root,true);}
