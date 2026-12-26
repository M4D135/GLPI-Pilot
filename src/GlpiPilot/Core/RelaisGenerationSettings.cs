using System.Globalization;

namespace GlpiPilot.Core;

/// <summary>One conversation's generation choices. A null temperature uses the model's recommended text-task profile.
/// Search depth is deliberately separate from model thinking. A turn captures both before it starts.</summary>
internal sealed record RelaisGenerationChoice(string Thinking = "auto", double? Temperature = null);

/// <summary>All sampling values are explicit: the CLI, native worker and OpenCode server use the same profile.</summary>
internal sealed record RelaisSamplingProfile(string Thinking, double Temperature, double TopP, int TopK, double MinP,
    double PresencePenalty, double RepeatPenalty, int ThoughtTokens, uint Seed = uint.MaxValue, bool Qwen4 = false)
{
    internal bool Thinks => Thinking != "off";
    internal string Identity => string.Join("/", Thinking, Temperature.ToString("R", CultureInfo.InvariantCulture),
        TopP.ToString("R", CultureInfo.InvariantCulture), TopK, MinP.ToString("R", CultureInfo.InvariantCulture),
        PresencePenalty.ToString("R", CultureInfo.InvariantCulture), RepeatPenalty.ToString("R", CultureInfo.InvariantCulture), ThoughtTokens, Seed, Qwen4);
}

internal sealed record RelaisGenerationDescription(string Thinking, string EffectiveThinking, double? Temperature,
    double EffectiveTemperature, bool RecommendedTemperature, bool NativeEffort, int ThoughtTokens, string DefaultStatus,
    string SourceUrl, IReadOnlyList<string> Modes, string Tickets = "none");

internal static class RelaisGenerationSettings
{
    private sealed record Turn(RelaisGenerationChoice Choice, string Reasoning, RelaisSamplingProfile? Override);
    private static readonly AsyncLocal<Turn?> Current = new();
    internal static readonly string[] Modes = ["auto", "off", "low", "high", "xhigh"];

    internal static RelaisGenerationChoice Create(string? thinking = null, double? temperature = null)
    {
        thinking = string.IsNullOrWhiteSpace(thinking) ? "auto" : thinking.Trim().ToLowerInvariant();
        if (!Modes.Contains(thinking, StringComparer.Ordinal)) throw new ArgumentException("Mode de réflexion inconnu.", nameof(thinking));
        if (temperature is { } value && (!double.IsFinite(value) || value is < 0 or > 2))
            throw new ArgumentOutOfRangeException(nameof(temperature), "La température doit être comprise entre 0 et 2.");
        return new(thinking, temperature);
    }

    /// <summary>Immutable request scope; parallel conversations never share a mutable temperature or reasoning choice.</summary>
    internal static IDisposable Use(RelaisGenerationChoice settings, string reasoning = "balanced") =>
        Open(new(Create(settings.Thinking, settings.Temperature), Reasoning(reasoning), null));

    /// <summary>Explicit synthetic benchmark only. This never changes saved user preferences.</summary>
    internal static IDisposable Measure(RelaisSamplingProfile profile, string reasoning = "balanced") =>
        Open(new(Create(profile.Thinking, profile.Temperature), Reasoning(reasoning), profile));

    /// <summary>The same turn without its reflection: with the temperature that the person chose, else that of a direct answer.</summary>
    internal static IDisposable Direct() => Use(Create("off", Current.Value?.Choice.Temperature), Current.Value?.Reasoning ?? "balanced");

    /// <summary>An agent plan is a move that the application executes. Without thinking it is decoded greedily, as before 5.8, so that the
    /// same request always gives the same move: sampled, the small model sometimes adds a filter that GLPI does not offer. A plan that
    /// thinks, and everything else in the turn, keep the profile of the turn.</summary>
    internal static IDisposable Planning(RelaisModelFile model) =>
        Current.Value is { } turn && (turn.Override ?? Resolve(model, turn.Choice, turn.Reasoning)) is { Thinks: false } profile
            ? Open(turn with { Override = profile with { Temperature = 0, PresencePenalty = 0, RepeatPenalty = 1 } })
            : new Restore(() => { });

    /// <summary>What the application decides on (what a message asks, « oui » or « non » for a ticket) is read the way it was measured: at once
    /// and greedily. The temperature of the turn is for the text written: sampled, the same question could show other tickets. Only a ticket
    /// that the model hesitates about is thought over.</summary>
    internal static IDisposable Deciding(RelaisModelFile model, string effort = "off") => (Current.Value ?? (effort == "off" ? null : new(Create("off"), "fast", null))) is { } turn
        ? Open(turn with { Override = Resolve(model, Create(effort), turn.Reasoning) with { Temperature = 0, PresencePenalty = 0, RepeatPenalty = 1 } })
        : new Restore(() => { });
    /// <summary>An answer drawn from cases copies names, menus and commands. It is written greedily and at once, unless the person chose a
    /// temperature or a way of thinking for this conversation.</summary>
    internal static IDisposable Copying(RelaisModelFile model)
    {
        var turn = Current.Value ?? new(Create("off"), "balanced", null);
        var choice = turn.Choice.Thinking == "auto" ? turn.Choice with { Thinking = "off" } : turn.Choice;
        var profile = Resolve(model, choice, turn.Reasoning);
        return Open(turn with { Override = choice.Temperature is null && !profile.Thinks ? profile with { Temperature = 0, PresencePenalty = 0, RepeatPenalty = 1 } : profile });
    }
    /// <summary>Below this gap between its « oui » and its « non », Qwen4 hesitates about a ticket.</summary>
    internal const double Doubt = 2;
    internal const int Reflections = 2;
    /// <summary>For measurements only: another rule than the one of the chosen level.</summary>
    internal static (string Effort, double Doubt)? TicketTrial { get; set; }
    internal static (string Effort, double Doubt) Tickets(RelaisModelFile model, RelaisGenerationChoice? choice = null) =>
        TicketTrial ?? (model.Style != RelaisPromptStyle.Qwen4 ? ("off", 0) : TicketRule(choice));

    internal static (string Effort, double Doubt) TicketRule(RelaisGenerationChoice? choice = null) =>
        TicketTrial ?? ((choice ?? Current.Value?.Choice)?.Thinking switch
        {
            "off" => ("off", 0),
            "high" or "xhigh" => ("high", double.PositiveInfinity),
            _ => ("high", Doubt)
        });

    // The writer returns text only. Keep the engine's margin with this call, across awaits.
    internal sealed class TicketReading : IDisposable
    {
        private static readonly AsyncLocal<TicketReading?> Active = new();
        private readonly TicketReading? _previous = Active.Value;
        internal static TicketReading? Current => Active.Value;
        internal bool Think { get; set; }
        internal double? Preference { get; set; }

        internal TicketReading(bool think)
        {
            Think = think;
            Active.Value = this;
        }

        public void Dispose() => Active.Value = _previous;
    }

    private static IDisposable Open(Turn turn)
    {
        var previous = Current.Value;
        Current.Value = turn;
        return new Restore(() => Current.Value = previous);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        private Action? done = restore;
        public void Dispose() => Interlocked.Exchange(ref done, null)?.Invoke();
    }

    private static string Reasoning(string? reasoning) => reasoning is "fast" or "deep" ? reasoning : "balanced";

    /// <summary>Null keeps compatibility for callers which have not opened a generation scope.</summary>
    internal static RelaisSamplingProfile? Capture(RelaisModelFile model) => Current.Value is { } turn
        ? turn.Override ?? Resolve(model, turn.Choice, turn.Reasoning) : null;

    internal static RelaisSamplingProfile Resolve(RelaisModelFile model, RelaisGenerationChoice settings, string reasoning = "balanced")
    {
        settings = Create(settings.Thinking, settings.Temperature);
        // The 2B sweep only supports protected extraction; the 9B passed all six synthetic cases cold and warm.
        // Both use the measured off profile by default. A private draft cost about four times as much without a better score.
        var measured = model.Id is RelaisModelCatalog.FastId or RelaisModelCatalog.BalancedId;
        // Qwen4 wrote the same answers with a reflection as without one, later: it answers at once, and thinks about tickets only.
        var requested = settings.Thinking == "auto" && (measured || model.Style == RelaisPromptStyle.Qwen4) ? settings with { Thinking = "off" } : settings;
        var profile = Published(model, requested, reasoning);
        // Written at once, an answer keeps to the text it draws from. At the .7 that publishers advise, Qwen4 slips words of another language
        // into its French more often than at .3, and a presence penalty pushes any model away from the names it must repeat.
        if (profile.Thinking == "off" && model.Id is not (RelaisModelCatalog.GraniteMicroId or RelaisModelCatalog.Granite8Id)
            && (measured || RelaisModelCatalog.IsCurrent(model.Id)))
            profile = profile with { Temperature = settings.Temperature ?? .3, TopP = measured ? .9 : profile.TopP, PresencePenalty = 0 };
        return WritingTrial?.Invoke(profile) ?? profile;
    }

    /// <summary>For measurements only: another way of writing than the one of the model.</summary>
    internal static Func<RelaisSamplingProfile, RelaisSamplingProfile>? WritingTrial { get; set; }

    /// <summary>Published baseline, kept separate from measured application defaults so future sweeps still compare the original.</summary>
    internal static RelaisSamplingProfile Published(RelaisModelFile model, RelaisGenerationChoice settings, string reasoning = "balanced")
    {
        settings = Create(settings.Thinking, settings.Temperature);
        var thinking = settings.Thinking == "auto" ? Reasoning(reasoning) switch { "fast" => "off", "deep" => "high", _ => "low" } : settings.Thinking;
        if (model.Style is not (RelaisPromptStyle.Thinking or RelaisPromptStyle.Qwen4 or RelaisPromptStyle.Granite)) thinking = "off";
        bool on = thinking != "off", qwen4 = model.Style == RelaisPromptStyle.Qwen4;
        // Catalogue visibility must not change the published profiles of already installed Qwen3.5 models.
        if (!RelaisModelCatalog.IsCurrent(model.Id) && model.Id is not (RelaisModelCatalog.FastId or RelaisModelCatalog.BalancedId))
            return new(thinking, settings.Temperature ?? 0, 1, 40, 0, 0, 1, thinking switch { "low" => 80, "high" => 256, "xhigh" => 512, _ => 0 });
        // Use the same IBM defaults as the standalone trial. Micro uses its native GGUF template.
        if (model.Id == RelaisModelCatalog.GraniteMicroId) return new("off", settings.Temperature ?? 0, 1, 40, 0, 0, 1, 0);
        if (model.Id == RelaisModelCatalog.Granite8Id) return new(thinking, settings.Temperature ?? 1, .95, 40, 0, 0, 1,
            thinking switch { "low" => 128, "high" => 512, "xhigh" => 1024, _ => 0 });
        // Gemma 4 publishes one profile, for every use.
        if (model.Style is RelaisPromptStyle.Gemma or RelaisPromptStyle.GemmaLarge) return new(thinking, settings.Temperature ?? 1, .95, 64, 0, 0, 1, 0);
        // Published Qwen text profiles. These are provisional until the packaged Windows benchmark has measured them.
        // Qwen3.5-2B differs from 9B in non-thinking text mode; Qwen4 removes the presence penalty in thinking mode.
        // The distilled 9B publishes a lower thinking temperature. Unspecified penalties and its off profile retain the 9B baseline.
        double temperature = on ? model.Id == RelaisModelCatalog.MediumId ? .6 : 1 : model.Id == RelaisModelCatalog.FastId ? 1 : .7;
        double topP = on ? .95 : model.Id == RelaisModelCatalog.FastId ? 1 : .8;
        double presence = on && qwen4 ? 0 : !on && model.Id == RelaisModelCatalog.FastId ? 2 : 1.5;
        int budget = thinking switch { "low" => 128, "high" => 512, "xhigh" => 1024, _ => 0 };
        return new(thinking, settings.Temperature ?? temperature, topP, 20, 0, presence, 1, budget, Qwen4: qwen4);
    }

    internal static RelaisGenerationDescription Describe(string modelId, RelaisGenerationChoice settings, string reasoning = "balanced")
    {
        var model = RelaisModelCatalog.Language(modelId);
        var profile = Resolve(model, settings, reasoning);
        return new(settings.Thinking, profile.Thinking, settings.Temperature, profile.Temperature, settings.Temperature is null,
            profile.Qwen4, profile.ThoughtTokens, model.Id == RelaisModelCatalog.FastId && profile.Thinking == "off" ? "measured-extractive"
                : model.Id == RelaisModelCatalog.BalancedId && profile.Thinking == "off" ? "measured-synthetic"
                : model.Id == RelaisModelCatalog.Qwen4Id && settings.Temperature is null && profile.Thinking == "off" ? "measured-private"
                : RelaisModelCatalog.IsCurrent(model.Id) ? "official-provisional" : "legacy-compatibility", "https://huggingface.co/" + model.Source, Modes,
            // Which tickets are thought over: none, those that the model hesitates about, or all.
            Tickets(model, settings) is var (effort, doubt) && effort == "off" ? "none" : double.IsPositiveInfinity(doubt) ? "all" : "doubt");
    }

    internal static void AddSamplingArguments(List<string> arguments, RelaisSamplingProfile? profile)
    {
        static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
        arguments.AddRange(["--temp", Number(profile?.Temperature ?? 0)]);
        if (profile is null) return;
        arguments.AddRange(["--samplers", "penalties;top_k;top_p;min_p;temperature", "--top-k", profile.TopK.ToString(CultureInfo.InvariantCulture), "--top-p", Number(profile.TopP),
            "--min-p", Number(profile.MinP), "--presence-penalty", Number(profile.PresencePenalty),
            "--repeat-penalty", Number(profile.RepeatPenalty), "--repeat-last-n", "64", "--seed", profile.Seed.ToString(CultureInfo.InvariantCulture)]);
    }
}
