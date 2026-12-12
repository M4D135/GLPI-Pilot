using System.Text.Json;
using Microsoft.Playwright;

internal sealed partial class WindowsWebViewFixture
{
    // Private bench input only. Normal pack qualification stays offline and exercises the model-free profile.
    private async Task CheckOptionalChatInstallationAsync(IPage page)
    {
        var input = Environment.GetEnvironmentVariable("GLPI_TEST_CHAT_WEIGHTS");
        if (string.IsNullOrEmpty(input)) return;
        const string model = "qwen3.8-4b-distill";
        const string filename = "qwen3.8-4b-distill-q4_k_m.gguf";
        using var phase = TimePhase("chat-install", "opt-in after model-free restart");
        var status = await NativeKbzaCallAsync(page, "relais.agent.status", new { });
        var mini = status.GetProperty("models").EnumerateArray().Single(entry => KbzaText(entry, "id") == model);
        Check(KbzaFlag(mini, "installed", false) && KbzaFlag(status.GetProperty("meaning"), "installed", true),
            "The isolated packaged EXE offers the chat model separately and already has BGE.");
        var harness = await NativeKbzaCallAsync(page, "relais.harness.status", new { });
        Check(KbzaFlag(harness, "bundled", true) && KbzaFlag(harness, "enabled", true) && KbzaFlag(harness, "modelReady", false),
            "Bundled OpenCode starts enabled on the clean profile and reports the missing chat weights.");
        var disabled = await NativeKbzaCallAsync(page, "relais.harness.enable", new { on = false });
        Check(KbzaFlag(disabled, "enabled", false) && KbzaFlag(disabled, "running", false),
            "Switching off the bundled harness stops it in the packaged EXE.");

        var directory = Directory.CreateDirectory(Path.Combine(_state, "Relais", "models"));
        var partial = Path.Combine(directory.FullName, filename + ".partial");
        // Reproduce a completed download interrupted immediately before verification.
        // The normal install operation must still hash the whole file, rename it and select the model.
        await using (var source = File.OpenRead(input))
        {
            if (source.Length != mini.GetProperty("downloadBytes").GetInt64())
                throw new InvalidDataException("The private input has the wrong size for the selected catalogue model.");
            await using var target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await source.CopyToAsync(target, _deadline.Token);
        }
        var started = await NativeKbzaCallAsync(page, "relais.agent.install", new { modelId = model, withMeaning = false });
        Check(KbzaFlag(started, "started", true) && KbzaText(started, "modelId") == model,
            "The model installation starts only after an explicit request through the production bridge.");
        while (true)
        {
            status = await NativeKbzaCallAsync(page, "relais.agent.status", new { });
            var job = status.GetProperty("install");
            if (job.ValueKind != JsonValueKind.Object || KbzaText(job, "modelId") != model)
                throw new InvalidDataException("The requested chat-model installation is missing from the application status.");
            if (KbzaText(job, "state") == "installed") break;
            if (KbzaText(job, "state") != "downloading")
                throw new InvalidDataException("The model installation ended with state " + KbzaText(job, "state") + ".");
            await Task.Delay(500, _deadline.Token);
        }
        var selected = status.GetProperty("selectedModel");
        Check(KbzaText(selected, "id") == model && KbzaFlag(selected, "installed", true)
            && !File.Exists(partial) && File.Exists(Path.Combine(directory.FullName, filename)),
            "The packaged installer verifies and commits the resumed model, then selects it.");
        harness = await NativeKbzaCallAsync(page, "relais.harness.enable", new { on = true });
        Check(KbzaFlag(harness, "enabled", true) && KbzaFlag(harness, "modelReady", true),
            "The re-enabled bundled harness recognizes the newly installed chat model.");
    }
}
