// Standalone probe in a scratch copy of the pinned 6.3.1 AssistantChecks project.
using GlpiPilot.Core;
using System.Globalization;
using System.Text.Json;
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
var time = new DateTimeOffset(2024, 3, 1, 16, 0, 0, TimeSpan.FromHours(1));
using var sample = JsonDocument.Parse(File.ReadAllBytes(args[0]));
var root = sample.RootElement;
var data = new ExtractionResult { Complete = true, ExpectedTotal = 60, ExtractedAt = time, Pages = 1 };
data.Headers.AddRange(root.GetProperty("Headers").Deserialize<string[]>()!);
foreach (var row in root.GetProperty("Rows").EnumerateArray()) data.Rows.Add(row.Deserialize<string[]>()!);
var settings = new DashboardSettings();
var observations = BusinessDashboardTemplates.Observe(data, settings, default);
var views = BusinessDashboardSettings.ViewKeys.Select(key => BusinessDashboardTemplates.Create(key, settings, observations)).ToArray();
var baseline = DashboardService.Calculate(data, settings, time);
var subset = DashboardService.CalculateSubset(data, settings, Enumerable.Range(0,60).Where(i => i%2==0).ToArray(),"Pairs",time);
object Results(DashboardSnapshot s) => new {
    metrics = s.Metrics.Where(m => m.Key is "total" or "active" or "new" or "processing" or "pending" or "resolved" or "closed" or "unknown-status" or "high" or "old" or "unassigned" or "stale" or "overdue" or "active-incidents" or "active-requests" or "overdue-pending").Select(m => new {m.Key,m.Value,m.Rows}),
    distributions=s.Distributions.Where(d=> d.Key is "status" or "active-priority" or "age" or "active-group" or "active-assignee" or "active-category").Select(d=>new {d.Key,buckets=d.Buckets.Select(b=>new {b.Label,b.Rows})})
};
var json = new JsonSerializerOptions {PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
File.WriteAllBytes(args[1], JsonSerializer.SerializeToUtf8Bytes(new {full=Results(baseline),subset=Results(subset)},json));
File.WriteAllBytes(args[2],JsonSerializer.SerializeToUtf8Bytes(views,json));
