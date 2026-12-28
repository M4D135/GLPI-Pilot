using System.Text.Json;
using GlpiPilot.Core;
using Catalog=GlpiPilot.Core.RelaisModelCatalog;

// Metadata only. Never read an operator profile, inspect the host or download weights.
var choices=Catalog.ChatIds.Select(id=>{
    var m=Catalog.Language(id);
    return new {id, ram=Catalog.MemoryNeed(id), bytes=m.DownloadBytes,
        files=m.Files.Select(p=>new{name=p.FileName,bytes=p.Bytes}), trial=Catalog.TrialIds.Contains(id)};
}).ToArray();
const long G=1L<<30;
var machines=new (long total,long free)[]{
    (0,0),(4*G,2*G),(8*G,6*G),(12*G,4*G),(16*G,12*G),(24*G,6*G),
    (24*G,23*G),(32*G,14*G),(32*G,28*G),(64*G,45*G)
};
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(new{
    choices,
    machines=machines.Select(m=>new{m.total,m.free,advice=Catalog.RecommendedId(m),
        fit=choices.Select(row=>Catalog.Fit(row.ram,m.total))})
}));
