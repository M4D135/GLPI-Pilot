using GlpiPilot.Core;

namespace GlpiPilot.Runtime;

public sealed partial class PilotApplication
{
    private sealed record CreateSession(string Token, string Installation, string Profile, long Revision, string Conversation);
    private CreateSession? _createSession;

    private void InvalidateTicketCreate()
    {
        if (_createSession is not { } stale) return;
        _createSession = null;
        _ = Browser.CancelNewTicketAsync(stale.Token,CancellationToken.None);
    }

    private void RegisterTicketCreateOperations()
    {
        Register("relais.ticket.create.prepare", async (a,ct) =>
        {
            string installation = Text(a,"installation",2048), conversation = Text(a,"conversationId",100);
            CheckCreateSession(installation);
            var chat = conversation.Length == 0 ? null : FindRelaisConversation(conversation) ?? throw new InvalidOperationException("La conversation a expiré. Rouvrez l’assistance.");
            var session = new CreateSession("",ObjectIdentity.Installation(Settings.PortalUrl),Settings.ActiveSourceId,Revision,conversation);
            var preview = await Browser.PrepareNewTicketAsync(Settings.Copy(),Text(a,"title",250),Text(a,"description",16000),chat?.Scope ?? "",ct,
                ConversationOnly ? Browser.RequireRelaisSupportIdentity(Settings) : "");
            if (!CurrentCreateSession(session))
            {
                await Browser.CancelNewTicketAsync(preview.Token,CancellationToken.None);
                throw new InvalidOperationException("La session GLPI a changé pendant la préparation.");
            }
            _createSession = session with { Token = preview.Token };
            if (!ConversationOnly) return preview;
            // Keep the user's own request and human-readable helpdesk defaults. The retained native
            // form contains the full verified state, including technical and provisioning fields.
            return preview with { FormUrl = "", Fields = preview.Fields.Where(field =>
                field.Label is "Type" or "Catégorie" or "Urgence" or "Lieu" or "Demandeur"
                && !field.Value.All(char.IsAsciiDigit) && !Uri.TryCreate(field.Value,UriKind.Absolute,out _)).ToArray() };
        });
        Register("relais.ticket.create.cancel", async (a,ct) =>
        {
            string token = Text(a,"token",64);
            var existing = Text(a,"existingId",20);
            if (existing.Length > 0)
            {
                if (_createSession is not { } session || session.Token != token || !CurrentCreateSession(session))
                    throw new InvalidOperationException("Le contexte de création a changé.");
                _createSession = null;
                await Browser.FollowExistingIncidentAsync(Settings.Copy(), token, existing, ct);
                return new { cancelled = true, opened = true };
            }
            await Browser.CancelNewTicketAsync(token,ct);
            if (_createSession?.Token == token) _createSession = null;
            return new { cancelled = true };
        });
        Register("relais.ticket.create.confirm", async (a,ct) =>
        {
            if (!Flag(a,"confirmed")) throw new InvalidOperationException("La confirmation explicite de la création est nécessaire.");
            string token=Text(a,"token",64);
            if (_createSession is not { } session || session.Token != token)
                throw new InvalidOperationException("Cet aperçu a expiré ou a déjà été utilisé.");
            _createSession=null;
            if (!CurrentCreateSession(session))
            {
                await Browser.CancelNewTicketAsync(token,CancellationToken.None);
                throw new InvalidOperationException("Le contexte GLPI a changé depuis cet aperçu.");
            }
            return await Browser.ConfirmNewTicketAsync(Settings.Copy(),token,true,ct);
        });
    }

    private bool CurrentCreateSession(CreateSession session) => RelaisOnline && session.Installation == ObjectIdentity.Installation(Settings.PortalUrl)
        && session.Profile == Settings.ActiveSourceId && session.Revision == Revision
        && (session.Conversation.Length == 0 || FindRelaisConversation(session.Conversation) != null);

    private void CheckCreateSession(string installation)
    {
        string visibleInstallation = ConversationOnly ? ObjectIdentity.InstallationKey(Settings.PortalUrl) : ObjectIdentity.Installation(Settings.PortalUrl);
        if (!RelaisOnline || string.IsNullOrEmpty(installation) || installation != visibleInstallation)
            throw new InvalidOperationException("Choisissez la source GLPI en ligne correspondant à ce ticket.");
    }
}
