using System.Globalization;
using System.Text.Json;
using GlpiPilot.Core;

File.WriteAllBytes(args.Single(), JsonSerializer.SerializeToUtf8Bytes(Reference.Expected()));
internal static class Reference
{
    internal static object Expected()
    {
        var date = new DateTime(2024,3,1);
        var data=CreateDemo(date);
        return new {
            day=date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            data.Headers, data.Rows, data.Complete, data.Provenance.SourceKind,
            tasks=DemoCases.Select(c=>c.Task), authors=DemoTechnicians,
            rollover=CreateDemo(new DateTime(2026,1,1)).Rows.Where((r,i)=>i%10==0)
        };
    }
    /* PINNED_DEMO */
}
