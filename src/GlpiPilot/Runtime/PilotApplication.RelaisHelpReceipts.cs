using System.IO;
using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    // All user paths create the same private provenance: native FAQ search, corroborated public solution and built-in sheet.
    // A receipt covers the exact bounded text given to the model and displayed, never just a prefix of a longer private source.
    private static RelaisPiece RelaisUserHelpPiece(RelaisConversation chat, string kind, string label, string text,
        string original, string title = "", string query = "", string ticket = "", string key = "", double? closeness = null)
    {
        if (chat.Audience != "user") throw new InvalidOperationException("Cette source d’aide appartient au profil Utilisateur.");
        var passage = RelaisHelpReceipt.Excerpt(text);
        var citation = key.Length == 0 ? CiteRelais(chat, label, passage, ticket, original, verifiedSolution: true)
            : new RelaisAgentCitation(key, label, passage, "", "", true);
        var receipt = new RelaisHelpReceipt(RelaisHelpReceipt.Version, kind, chat.Installation,
            RelaisMemoryRules.Fingerprint(chat.SupportIdentity), original, title, query, passage, RelaisMemoryRules.Fingerprint(passage));
        var piece = new RelaisPiece(kind == "solution" ? RelaisAnswer.TicketPiece("", "", "", passage, publicOnly: true)
            : RelaisAnswer.SheetPiece(title, passage), citation, closeness, Unranked: kind == "faq")
        {
            HelpReceipt = RelaisHelpReceipt.Read(receipt.Encode()),
            Told = kind == "faq" ? RelaisPrompts.ArticleTold(title) : kind == "sheet" ? RelaisPrompts.SheetTold(title) : RelaisPrompts.TicketTold("")
        };
        if (key.Length == 0) chat.HelpPieces[citation.Key] = piece;
        return piece;
    }

    private static RelaisPiece RelaisFaqPiece(RelaisConversation chat, RelaisPublicFaqHit article, string query) =>
        RelaisUserHelpPiece(chat, "faq", "FAQ GLPI · " + article.Title, article.Text, article.Url, article.Title, query);

    private static RelaisPiece RelaisSheetPiece(RelaisConversation chat, RelaisSheet sheet) => chat.Audience == "user"
        ? RelaisUserHelpPiece(chat, "sheet", sheet.Title, sheet.Answer, sheet.Key, sheet.Title, key: sheet.Key)
        : new(RelaisAnswer.SheetPiece(sheet.Title, sheet.Answer), new(sheet.Key, sheet.Title, sheet.Answer, "", "")) { Told = RelaisPrompts.SheetTold(sheet.Title) };

    private async Task<bool> RelaisUserPiecesCurrentAsync(RelaisTurn turn, IReadOnlyList<RelaisPiece> pieces, CancellationToken ct)
    {
        await RequireRelaisUserTurnAsync(turn.Chat, ct);
        var receipts = pieces.Where(piece => piece.Source.Conversation is null).Select(piece => piece.HelpReceipt).ToList();
        var context = new RelaisUserContext(receipts.OfType<RelaisHelpReceipt>().Concat(turn.UserContext?.Help ?? []).Distinct().ToList(),
            pieces.Select(piece => piece.Source.Conversation).OfType<RelaisConversationSource>()
                .Concat(turn.UserContext?.Conversations ?? []).Distinct().ToList());
        if (receipts.Any(receipt => receipt is null) || !await RelaisUserContextCurrentAsync(turn, context, ct))
        {
            ForgetRelaisUserContext(turn.Chat, context);
            turn.Trace("sources", "Une source d’aide ou un ancien échange n’est plus vérifiable ; sa réponse n’est pas affichée.");
            return false;
        }
        await RequireRelaisUserTurnAsync(turn.Chat, ct, fresh: true);
        return true;
    }

    private async Task<bool> RelaisHelpVisibleAsync(RelaisKbzaScope scope, RelaisHelpReceipt receipt, bool live, CancellationToken ct)
    {
        // A private receipt cannot grant an installation or identity. Historical user help is admitted only with the currently proven
        // self-service session; no ticket access is inherited from the technical profile or from a cached answer.
        bool Holds() => live && scope.Public && ConversationOnly && !SessionLocked && Browser.HasRelaisSupportSession(Settings)
            && scope.Installation == receipt.Installation && scope.Installation == ObjectIdentity.Installation(Settings.PortalUrl)
            && scope.Owner == receipt.Owner && receipt.Owner == RelaisMemoryOwner();
        try
        {
            if (!Holds()) return false;
            await Browser.VerifyRelaisSupportIdentityAsync(Settings.Copy(), Browser.RequireRelaisSupportIdentity(Settings), ct).ConfigureAwait(false);
            if (!Holds()) return false;
            bool current;
            if (receipt.Kind == "sheet")
                current = RelaisSheets.All.Any(sheet => sheet.Key == receipt.Source && sheet.Title == receipt.Title
                    && sheet.Answer.Contains(receipt.Passage, StringComparison.Ordinal));
            else if (receipt.Kind == "faq")
            {
                // The stored URL is compared with native results, never opened as an arbitrary location.
                var articles = await Browser.SearchPublicFaqAsync(Settings.Copy(), receipt.Query, ct).ConfigureAwait(false);
                current = articles.Any(article => article.Url == receipt.Source && article.Title == receipt.Title
                    && article.Text.Contains(receipt.Passage, StringComparison.Ordinal));
            }
            else
            {
                if (!Uri.TryCreate(receipt.Source, UriKind.Absolute, out var target) || target.Scheme is not ("https" or "http")
                    || target.Fragment.Length > 0 || target.UserInfo.Length > 0 || !target.AbsolutePath.EndsWith("/front/ticket.form.php", StringComparison.Ordinal)
                    || ObjectIdentity.Installation(target.AbsoluteUri) != scope.Installation) return false;
                var query = TicketReferenceResolver.ParseQuery(target);
                if (query.Count != 1 || query[0].Key != "id" || query[0].Value.Length is 0 or > 20 || !query[0].Value.All(char.IsAsciiDigit)) return false;
                var id = TicketReferenceResolver.NormalizeId(query[0].Value);
                var page = await Browser.SearchRelaisLiveAsync(Settings.Copy(), new(TicketId: id), null, ct).ConfigureAwait(false);
                if (!Holds() || page.Rows.Count != 1 || page.Rows[0].Url != receipt.Source) return false;
                var detail = await Browser.ReadRelaisLiveTicketAsync(Settings.Copy(), id, page.Scope, ct).ConfigureAwait(false);
                current = detail.Scope == page.Scope && detail.Url == receipt.Source && detail.Evidence.Any(evidence => evidence.PublicSolution
                    && evidence.Text.Contains(receipt.Passage, StringComparison.Ordinal));
                await Browser.VerifyRelaisSupportIdentityAsync(Settings.Copy(), Browser.RequireRelaisSupportIdentity(Settings), ct).ConfigureAwait(false);
            }
            return current && Holds();
        }
        catch (Exception error) when (error is InvalidOperationException or InvalidDataException or IOException or TimeoutException)
        { return false; }
    }
}
