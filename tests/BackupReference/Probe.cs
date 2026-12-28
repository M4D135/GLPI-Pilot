using System.Text;
using System.Text.Json;
using GlpiPilot.Core;

var dir=Directory.CreateTempSubdirectory("BackupReference-").FullName;
try{
    var store=new TeamWorkspaceStore(Path.Combine(dir,"work.db"));
    var date=DateTimeOffset.Parse("2026-10-10T10:00:00Z");
    TeamWorkspaceItem Entry(int n,string value="initial",bool removed=false)=>new(){Id=n.ToString("x32"),Title="Exemple "+n,Body=value,Kind=n switch{2=>"assignment",3=>"comment",4=>"knowledge",_=>"note"},Status="open",CreatedAt=date,UpdatedAt=date,Deleted=removed};
    var saved=Enumerable.Range(1,5).Select(n=>Entry(n)).ToArray();
    var current=new[]{Entry(2,"retiré",true),Entry(3,"récent"),Entry(4),Entry(5,"nouveau"),Entry(6,"seul")};
    foreach(var item in current)await store.SaveAsync(item,null);
    var copy=Encoding.UTF8.GetBytes(string.Join('\n',saved.Select(TeamWorkspaceCodec.Write)));
    async Task<object> Plan(){
        var plan=await WorkspaceBackup.PlanAsync(copy,store,default);
        return new{missing=plan.Missing.Select(x=>x.Id),deleted=plan.Deleted.Select(x=>x.Id),changed=plan.Changed.Select(x=>x.Id),plan.Same,plan.Unknown,plan.Newer};
    }
    var before=await Plan();
    var p=await WorkspaceBackup.PlanAsync(copy,store,default);
    var restored=await WorkspaceBackup.RestoreAsync(p.Missing.Concat(p.Deleted).Concat(p.Changed),store,default);
    var after=await Plan();
    var read=WorkspaceBackup.Read(store.DatabasePath)!;
    var ids=Encoding.UTF8.GetString(read).Split('\n',StringSplitOptions.RemoveEmptyEntries).Select(line=>TeamWorkspaceCodec.Read(line).Id).ToArray();
    File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new{saved,current,before,after,restored=restored.Restored,left=restored.Left,ids},TeamWorkspaceCodec.Json));
}finally{Directory.Delete(dir,true);}
