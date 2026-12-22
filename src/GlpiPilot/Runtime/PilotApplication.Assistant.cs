using System.Text.Json;
using GlpiPilot.Assistant;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

// The door of the assistant of version 6. It gives the assistant what this computer has, and what the person who asks may see.
public sealed partial class PilotApplication
{
    /// <summary>The assistant of version 6 answers over the kept tickets, in place of the former ways.</summary>
    internal bool AssistantCore { get; set; }

    private async Task<RelaisLocalAnswer> AnswerAssistantAsync(JsonElement args, TicketLibraryStore store, string installation, RelaisTalk talk, string reasoning, Action<string>? progress, CancellationToken ct)
    {
        var message = Text(args, "question", 600);
        if (RelaisMessage.Alone(message) is { } courtesy) return new("chat", RelaisMessage.Fixed(courtesy, talk.Where), []) { Talk = RelaisMessage.Greeting };
        // What the message before said is only useful to one that says little itself.
        var before = talk.Thread is { IsOpen: false } thread && RelaisMessage.Read(message, thread.Text).Kind == RelaisMessage.FollowUp ? thread : null;
        if (before is null && RelaisMessage.Distinctive(message).Length == 0 && TicketLibraryResolutionService.RelaisContentWords(message).Length < 2)
            return new("describe", RelaisPrompts.Vague, []) { Talk = "describe" };
        var question = new LibraryQuestion(installation, message)
        {
            PublishedOnly = OperatorView().Active == "user",
            Context = before is null ? "" : "Question : " + (before.Root.Length > 0 && before.Root != before.Question ? before.Root + "\nPuis : " : "") + before.Question + "\nRéponse donnée : " + before.Answer
        };
        var tools = new AssistantTools
        {
            Vector = talk.Vectors is null ? null : (text, token) => RelaisAnswer.VectorAsync(talk, text, token),
            Rank = talk.Rank is null ? null : (asked, passages, token) => talk.Rank(asked, passages, token),
            Write = talk.Write, Early = talk.Early, Written = talk.Written, Progress = progress, Sheets = talk.Sheets, Meaning = talk.Meaning
        };
        return (await AssistantAnswer.AskAsync(store, question, tools, reasoning, ct).ConfigureAwait(false)).Answer;
    }
}
