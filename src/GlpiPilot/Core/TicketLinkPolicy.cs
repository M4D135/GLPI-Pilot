using System.IO;

namespace GlpiPilot.Core;

public static class TicketLinkPolicy
{
    private static readonly HashSet<string> RelatedTypes = new(StringComparer.Ordinal)
    { "ticket", "problem", "change", "computer", "monitor", "printer", "networkequipment", "peripheral", "phone", "software", "user", "group" };
    internal static bool IsObserved(TicketReference ticket, TicketObservedItem item)
    {
        try { Validate(ticket, item); return true; }
        catch (InvalidDataException) { return false; }
    }

    private static bool ValidId(string id) => id.Length is > 0 and <= 20
        && id.All(char.IsAsciiDigit) && id.Any(c => c != '0');

    public static Uri Validate(TicketReference ticket, TicketObservedItem item) => Validate(ticket, item, false);

    internal static bool HasTicketBinding(Uri address) =>
        address.Query.TrimStart('?').Split('&').Any(pair => Uri.UnescapeDataString(pair.Split('=', 2)[0]) is "tickets_id" or "items_id");

    internal static Uri Validate(TicketReference ticket, TicketObservedItem item, bool requireTicket)
    {
        if (!Uri.TryCreate(ticket.Url, UriKind.Absolute, out var source) || !Uri.TryCreate(item.Url, UriKind.Absolute, out var target)
            || source.Scheme is not ("http" or "https") || target.Scheme != source.Scheme || target.Host != source.Host || target.Port != source.Port
            || source.UserInfo.Length != 0 || !ValidId(ticket.Id)
            || target.UserInfo.Length != 0 || target.Fragment.Length != 0 || !ValidId(item.Identity))
            throw new InvalidDataException("Le lien ne correspond pas à une référence de consultation de cette installation.");
        const string form = "/front/ticket.form.php";
        if (!source.AbsolutePath.EndsWith(form, StringComparison.Ordinal)) throw new InvalidDataException("Installation GLPI inconnue.");
        var front = source.AbsolutePath[..^form.Length] + "/front/";
        if (target.Query.Length < 2 || target.Query[1] == '?' || target.Query.EndsWith('&') || target.Query.Contains("&&", StringComparison.Ordinal))
            throw new InvalidDataException("Le lien contient des paramètres incomplets.");
        var query = target.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Split('=', 2))
            .Select(pair => (Key: Uri.UnescapeDataString(pair[0]), Value: pair.Length == 2 ? Uri.UnescapeDataString(pair[1]) : "")).ToArray();
        if (query.GroupBy(p => p.Key, StringComparer.Ordinal).Any(g => g.Count() > 1)) throw new InvalidDataException("Le lien contient des paramètres ambigus.");
#if GLPI_PILOT_RUST
        // Only allowlisted types, parameter names and numeric identifiers cross
        // the native boundary. Never send the URL or an unknown parameter value.
        bool document = item.Kind == "document";
        string resource = document ? "document" : item.Kind == "relation" && RelatedTypes.Contains(item.RelatedType) ? item.RelatedType : "";
        var parameters = query.Select(pair => pair.Key switch
        {
            "id" or "docid" or "tickets_id" or "items_id" when ValidId(pair.Value) => new[] { pair.Key, pair.Value },
            "itemtype" when pair.Value == "Ticket" => new[] { "itemtype", "Ticket" },
            _ => new[] { "invalid", "" }
        });
        if (query.Length > 4 || !RustInterop.Call<bool>(new
        {
            kind = "glpiLink",
            link = new { ticket = ticket.Id, identity = item.Identity, resource, requireTicket, parameters,
                pathMatches = target.AbsolutePath == front + (document ? "document.send.php" : resource + ".form.php") }
        }))
            throw new InvalidDataException(document ? "Le lien de document n’est pas un téléchargement GLPI associé à cette fiche."
                : "La relation ne désigne pas une fiche GLPI de consultation reconnue.");
#else
        if (item.Kind == "document")
        {
            // A direct link observed on a ticket can be docid-only. A redirect
            // may not remove the explicit ticket binding of its predecessor.
            bool type = query.Any(p => p.Key == "itemtype"), id = query.Any(p => p.Key == "items_id");
            if (type != id || requireTicket && !id && !query.Any(p => p.Key == "tickets_id")
                || target.AbsolutePath != front + "document.send.php" || query.Any(p => p.Key is not ("docid" or "tickets_id" or "itemtype" or "items_id"))
                || query.SingleOrDefault(p => p.Key == "docid").Value != item.Identity
                || query.Any(p => (p.Key is "tickets_id" or "items_id") && p.Value != ticket.Id || p.Key == "itemtype" && p.Value != "Ticket"))
                throw new InvalidDataException("Le lien de document n’est pas un téléchargement GLPI associé à cette fiche.");
        }
        else if (item.Kind != "relation" || !RelatedTypes.Contains(item.RelatedType) || target.AbsolutePath != front + item.RelatedType + ".form.php"
            || item.RelatedType == "ticket" && item.Identity.TrimStart('0') == ticket.Id.TrimStart('0')
            || query.Length != 1 || query[0].Key != "id" || query[0].Value != item.Identity)
            throw new InvalidDataException("La relation ne désigne pas une fiche GLPI de consultation reconnue.");
#endif
        return target;
    }
}
