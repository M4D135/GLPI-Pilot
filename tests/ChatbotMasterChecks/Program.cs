using Microsoft.Data.Sqlite;

var root = Path.Combine(Path.GetTempPath(), "GLPI-Pilot-Checks-ChatbotMaster-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    await PolicyChecks.RunAsync(root);
    await EvidenceChecks.RunAsync();
    await SourceChecks.RunAsync(root);
    await RuntimePolicyChecks.RunAsync(root);
}
finally { SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
Console.WriteLine($"{MasterCheck.Passed}/{MasterCheck.Total} chatbot master checks passed.");
return MasterCheck.Passed == MasterCheck.Total && MasterCheck.Total > 0 ? 0 : 1;

internal static class MasterCheck
{
    internal static int Passed, Total;
    internal static async Task Run(string label, Func<Task> work)
    {
        Total++;
        try { await work().WaitAsync(TimeSpan.FromSeconds(20)); Passed++; Console.WriteLine("PASS " + label); }
        catch (Exception error) { Console.Error.WriteLine("FAIL " + label + "\n" + error); }
    }
    internal static Task Run(string label, Action work) => Run(label, () => { work(); return Task.CompletedTask; });
    internal static void Require(bool value, string message) { if (!value) throw new InvalidDataException(message); }
    internal static async Task Reject(Func<Task> work, string label)
    {
        try { await work(); } catch (Exception error) when (error is InvalidDataException or InvalidOperationException or IOException) { return; }
        throw new InvalidDataException("Unexpected acceptance: " + label);
    }
}
