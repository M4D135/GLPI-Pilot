using System.Drawing;
using System.Text.Json;

var areas = new Rectangle[] {
    new(0,0,1920,1040), new(-1280,0,1280,720), new(1920,-250,2160,3800),
    new(40,0,980,768), new(0,80,600,440), new(-2600,-1700,2200,1400)
};
var windows = new Rectangle[] {
    new(125,75,1200,780), new(30,40,120,99), new(0,0,800,560),
    new(-100,-100,4050,2990), new(-2400,-1370,1480,1000), new(2275,-233,860,950),
    new(-50,1055,1400,800), new(1919,-10,799,559), new(1920,1350,4000,300),
    new(32000,32000,20,20), new(-32000,-32000,1200,730), new(0,0,0,0)
};
int[] Box(Rectangle r)=>[r.X,r.Y,r.Width,r.Height];
File.WriteAllBytes(args.Single(),JsonSerializer.SerializeToUtf8Bytes(
    from area in areas from window in windows
    select new {area=Box(area),bounds=Box(window),fit=Box(Reference.Match(window,area))}));
internal static class Reference
{
    internal static Rectangle Match(Rectangle bounds,Rectangle area)=>Fit(bounds,area);
    /* PINNED_FIT */
}
