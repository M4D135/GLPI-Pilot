using GlpiPilot.Core;
using System.Text.Json;

var folder = Directory.CreateTempSubdirectory("glpi-ops-");
try
{
    var path = Path.Combine(folder.FullName,"journal.json");
    var start = DateTimeOffset.FromUnixTimeSeconds(1765000000);
    var phase = new List<object>();
    var journal = new OperationJournal(path);
    void Record()
    {
        phase.Add(journal.Entries.Select(e=>new {
            e.Title, e.State, e.Code, e.Acknowledged,
            duration=e.Code=="INTERRUPTED" ? null : e.Duration
        }).ToArray());
    }
    OperationEntry Begin(int n)
    {
        var entry=journal.Start("Collecte GLPI","https://support.example.invalid/");
        entry.StartedAt=start.AddSeconds(n);
        journal.Save();
        return entry;
    }
    Record();
    var first=Begin(1); Record();
    journal.Finish(first,"Terminé","COLLECTED",""); first.FinishedAt=first.StartedAt.AddSeconds(3723); journal.Save(); Record();
    journal.Acknowledge("absent"); Record();
    journal.Acknowledge(first.Id); journal.Acknowledge(first.Id); Record();
    var second=Begin(4000);
    journal.Finish(second,"Annulé",OperationJournal.ErrorCode(new OperationCanceledException()),"");
    second.FinishedAt=second.StartedAt.AddSeconds(2); journal.Save(); Record();
    var third=Begin(4100);
    journal.Finish(third,"Échec",OperationJournal.ErrorCode(new TimeoutException()),"");
    third.FinishedAt=third.StartedAt.AddSeconds(86465); journal.Save(); Record();
    var open=Begin(100000); Record();
    journal=new OperationJournal(path); Record();
    journal.Acknowledge(open.Id); Record();
    var full=Enumerable.Range(1,500).Select(i=>new OperationEntry {Id=i.ToString("x32"),StartedAt=start.AddSeconds(500-i),FinishedAt=start.AddSeconds(501-i)}).ToArray();
    File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(full));
    journal=new OperationJournal(path);
    var last=Begin(501);
    File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new {
        phase,count=journal.Entries.Count,newest=journal.Entries.First().Id==last.Id,oldest=journal.Entries.Last().Id,
        codes=new Exception[]{new OperationCanceledException(),new UnauthorizedAccessException(),new InvalidDataException(),new TimeoutException(),new IOException(),new Exception()}.Select(OperationJournal.ErrorCode)
    }));
}
finally {folder.Delete(true);}
