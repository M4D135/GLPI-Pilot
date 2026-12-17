using System.Text.Json;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // Imported documents belong to the workstation. No end-user or public-FAQ request can search or quote them.
    private RelaisDocumentRecall? RelaisDocumentsForTalk(JsonElement args, string where) =>
        where == "user" || !Flag(args, "documents", true) || OperatorView().Active == "user" || SessionLocked || IsTestMode || IsSimulationInstance ? null
            : new(RelaisDocuments, () => !SessionLocked && !IsTestMode && !IsSimulationInstance && OperatorView().Active is "tech" or "admin");

    private static RelaisPiece RelaisDocumentPiece(RelaisDocumentSource source, double? closeness = null, bool precise = false) =>
        new(RelaisDocumentRecall.Piece(source), new(source.Key, source.Label, source.Excerpt, "", "") { Document = source }, closeness, Precise: precise)
        { Title = source.Name, Told = RelaisDocumentRecall.Told(source) };

    private static async Task PrepareRelaisDocumentThreadAsync(RelaisTurn turn, CancellationToken ct)
    {
        var documents = turn.Chat.Cited.Select(piece => piece.Source.Document).OfType<RelaisDocumentSource>().ToList();
        if (documents.Count == 0 || !turn.User && turn.Talk.Documents is { } library && await library.CurrentAsync(documents, ct).ConfigureAwait(false)) return;
        turn.Chat.Cited = [];
        turn.Chat.Thread = null;
        turn.Chat.PreviousAnswer = "";
    }

    private async Task<bool> NamesRelaisDocumentAsync(JsonElement args, string message, CancellationToken ct) =>
        RelaisDocumentsForTalk(args, "live") is { } documents
        && (await documents.SearchAsync(message, null, ct).ConfigureAwait(false)).Any(match => match.Certain);

    // With no LLM, imported passages still answer a documentary question. GLPI tickets keep their own live corroboration path.
    private async Task<object?> AnswerRelaisDocumentQuotesAsync(RelaisTurn turn, CancellationToken ct)
    {
        if (turn.User || turn.Talk.Documents is not { } library || RelaisMessage.Read(turn.Question).Kind == RelaisMessage.Social) return null;
        await PrepareRelaisDocumentThreadAsync(turn, ct);
        turn.Stage("Je cherche dans les documents locaux");
        var vector = await RelaisAnswer.VectorAsync(turn.Talk, turn.Question, ct).ConfigureAwait(false);
        var found = await library.SearchAsync(turn.Question, vector, ct, turn.Talk.Meaning, rank: turn.Talk.Rank).ConfigureAwait(false);
        if (found.Count == 0) return null;
        if (!await library.CurrentAsync(found.Select(match => match.Source), ct).ConfigureAwait(false))
            return AnsweredRelais(turn, [], RelaisDocumentRecall.Changed().Message, turn.Question, (_, _) => "", mode: "changed");
        var pieces = found.Select(match => RelaisDocumentPiece(match.Source, match.Closeness, match.Certain)).ToList();
        turn.Trace("documents", "Documents locaux : passages originaux cités, puis disponibilité et contenu revérifiés");
        turn.Talk.Figures.Documents = found.Count;
        turn.Talk.Figures.Wrote(0, 0, true, found.Count);
        return AnsweredRelais(turn, pieces, "Voici les passages originaux des documents locaux qui correspondent à votre demande.",
            turn.Question, (text, _) => text, mode: "sources");
    }
}
