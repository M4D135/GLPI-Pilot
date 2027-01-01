// Exercise the 6.4 handlers with a synthetic Playwright surface only.
// Nothing opens a browser or reads from the network.
using System.Reflection;
using System.Text.Json;
using GlpiPilot.Core;
using GlpiPilot.Runtime;
using Microsoft.Playwright;

internal static class BrowserChoices
{
    internal static async Task Run(string path)
    {
        if(File.Exists(path))throw new IOException("Expected a fresh reference path");
        await using var f=new SessionFixture(loadResult:false);
        f.App.UseOperatorFixture("tech");
        var settings=f.App.Settings;
        settings.BrowserChannel=BrowserChannels.Firefox;
        settings.PortalUrl=settings.PortalUrl.Replace("http://","https://");
        settings.Sources.Single(s=>s.Id==SessionFixture.ProfileA).Capture(settings);
        var first=SessionFixture.SourceA.Replace("http://","https://");
        var second=SessionFixture.SourceB.Replace("http://","https://");
        var url=first;
        var title="Mes tickets";
        var tables=new[]{
            new{key="table-1",label="Tickets ouverts",selector="#tickets",
                headers=new[]{"ID","Titre","Statut"},rowCount=2,columnCount=3,headerFingerprint="tickets"},
            new{key="table-2",label="Suivi",selector="#supplement",
                headers=new[]{"Date","Nombre"},rowCount=3,columnCount=2,headerFingerprint="suivi"}
        };
        bool empty=false;
        var frame=PanelsPort.For<IFrame>((method,args)=>method.Name switch{
            "get_Url"=>url,"get_Name"=>"","get_IsDetached"=>false,
            "EvaluateAsync" when method.ReturnType==typeof(Task<string>)=>
                Task.FromResult(((string)args![0]!).Contains("__glpiPilot.inspect()")
                    ? JsonSerializer.Serialize(new{tables=empty?tables.Take(0):tables,hasPasswordField=false})
                    : """{"search":true,"table":true,"glpi":true,"authenticated":true}"""),
            "EvaluateAsync" when method.ReturnType==typeof(Task<JsonElement?>)=>Task.FromResult<JsonElement?>(null),
            "EvaluateAsync" when method.ReturnType==typeof(Task)=>Task.CompletedTask,
            _=>throw new NotSupportedException("Unexpected frame call "+method.Name)
        });
        IBrowserContext? context=null;
        var page=PanelsPort.For<IPage>((method,args)=>method.Name switch{
            "get_Url"=>url,"get_IsClosed"=>false,"get_MainFrame"=>frame,"get_Frames"=>new IFrame[]{frame},
            "get_Context"=>context,"TitleAsync"=>Task.FromResult(title),
            "CloseAsync" or "BringToFrontAsync"=>Task.CompletedTask,"OpenerAsync"=>Task.FromResult<IPage?>(null),
            _=>throw new NotSupportedException("Unexpected page call "+method.Name)
        });
        context=PanelsPort.For<IBrowserContext>((method,args)=>method.Name switch{
            "get_Pages"=>new IPage[]{page},"get_Browser" or "SetDefaultTimeout" or "SetDefaultNavigationTimeout"=>null,
            "CloseAsync"=>Task.CompletedTask,
            _=>throw new NotSupportedException("Unexpected context call "+method.Name)
        });
        var calls=new List<object>();
        var phase="closed";
        long rev=0;
        var field=typeof(PilotApplication).GetField("_collectionRevision",BindingFlags.NonPublic|BindingFlags.Instance)!;
        long Revision()=>(long)field.GetValue(f.App)!;
        var initial=Revision();
        async Task Step(string name, object input,string role="tech")
        {
            f.App.UseOperatorFixture(role);
            string error="";
            JsonElement? answer=null;
            try{answer=await f.Call("collect."+name,input);}
            catch(Exception e)when(e is InvalidOperationException or InvalidDataException or ArgumentException or UnauthorizedAccessException){error=e.Message;}
            rev=Revision();
            calls.Add(new{phase,name,input,role,answer,error,revision=rev});
        }
        await Step("hide",new{});
        await Step("show",new{});
        await Step("pages",new{});
        await Step("manual",new{revision=rev});
        await Step("inspect",new{revision=rev});
        await Step("inspect",new{});
        await Step("table",new{revision=rev});
        var attach=typeof(BrowserService).GetMethod("AttachForTesting",BindingFlags.Instance|BindingFlags.NonPublic)!;
        attach.Invoke(f.App.Browser,[context,settings.PortalUrl,settings.BrowserChannel]);
        phase="list";
        await Step("hide",new{});
        await Step("show",new{});
        await Step("pages",new{});
        await Step("inspect",new{revision=rev,page=1});
        await Step("inspect",new{revision=rev-1,page=0});
        await Step("inspect",new{revision=rev,page=0});
        await Step("table",new{revision=rev,index=2,highlight=false});
        await Step("table",new{revision=rev,index=0,highlight=false});
        await Step("table",new{revision=rev-1,index=1,highlight=false});
        await Step("table",new{revision=rev,index=0,highlight=false});
        await Step("table",new{revision=rev,index=1,highlight=false});
        await Step("manual",new{revision=rev-1});
        phase="changed";url=second;
        await Step("manual",new{revision=rev});
        phase="list";url=first;
        await Step("pages",new{});
        await Step("table",new{revision=rev,index=0,highlight=false});
        await Step("inspect",new{revision=rev});
        phase="changed";url=second;
        await Step("table",new{revision=rev,index=0,highlight=false});
        await Step("inspect",new{revision=rev,page=0});
        title="";phase="untitled";
        await Step("pages",new{});
        empty=true;phase="empty";
        await Step("inspect",new{revision=rev,page=0});
        await Step("table",new{revision=rev,index=0,highlight=false});
        await Step("pages",new{},"user");
        await Step("inspect",new{revision=rev},"user");
        await Step("table",new{revision=rev},"user");
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{initial,first,second,tables,calls},PilotApplication.Json));
    }
}
