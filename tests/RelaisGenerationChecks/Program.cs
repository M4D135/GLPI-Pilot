using GlpiPilot.Core;

if (RelaisLlamaWorker.TryRunBundled(args, out var worker)) { Environment.ExitCode = worker; return; }
if (args is ["--sweep", var pack, var model, var output, .. var options])
{
    Environment.ExitCode = await GenerationSweep.RunAsync(pack, model, output, options);
    return;
}
if (args.Length != 0) throw new ArgumentException("Usage : --sweep PACK MODEL REPORT.json [--modes=off,low,high,xhigh] [--minutes=90] [--pairs=1] [--cases=6] [--turn-seconds=240] [--linux-native]");
await GenerationChecks.RunAsync();
