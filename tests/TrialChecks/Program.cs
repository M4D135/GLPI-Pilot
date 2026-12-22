// The trial of the assistant without any engine: what a verdict is worth, what the report may hold, and that a trial can be interrupted, gives way
// to the person and leaves no trace.
//   TrialChecks [--montre]     all the checks; --montre prints a report and its summary
var checks = new Checks();
MarkChecks.Run(checks);
ReportChecks.Run(checks, args.Contains("--montre"));
await RunChecks.RunAsync(checks, args.Contains("--montre"));
Console.WriteLine($"{checks.Passed} contrôles réussis, {checks.Failed} en échec.");
if (checks.Failed > 0) Environment.ExitCode = 1;

internal sealed class Checks
{
    internal int Passed { get; private set; }
    internal int Failed { get; private set; }
    internal void That(string name, bool holds, string seen = "")
    {
        if (holds) { Passed++; return; }
        Failed++;
        Console.WriteLine("ÉCHEC · " + name + (seen.Length > 0 ? "\n    vu : " + seen.ReplaceLineEndings(" ⏎ ") : ""));
    }
}
