using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>A small helpdesk that never existed, written in a throwaway GLPI through its own interface for programs: what GLPI shows of it is
/// then what it would show of a real one, version by version.</summary>
internal sealed class InventedHelpdesk : IAsyncDisposable
{
    internal const string Private = "PHRASE-PRIVEE-7341", Draft = "BROUILLON-2207", Reserved = "RESERVE-5518";
    internal int Badge { get; private set; }
    internal int Printer { get; private set; }
    internal int Pending { get; private set; }
    internal int Untitled { get; private set; }
    internal int Battery { get; private set; }
    internal int Forgotten { get; private set; }
    internal int Room { get; private set; }

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly string _root;
    private InventedHelpdesk(string url) => _root = url + "/apirest.php/";

    internal static async Task<InventedHelpdesk> WriteAsync(string url)
    {
        var made = new InventedHelpdesk(url);
        using var open = new HttpRequestMessage(HttpMethod.Get, made._root + "initSession");
        // The account that GLPI creates by itself in an empty base.
        open.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("glpi:glpi")));
        using var opened = await made._http.SendAsync(open);
        var answer = await opened.Content.ReadAsStringAsync();
        if (!opened.IsSuccessStatusCode) throw new InvalidOperationException("Session refusée par GLPI : " + answer);
        made._http.DefaultRequestHeaders.Add("Session-Token", JsonNode.Parse(answer)!["session_token"]!.GetValue<string>());

        var normal = await made.UserAsync("normal");
        made.Badge = await made.TicketAsync("Badge du gardien refusé au portillon", "Le portillon refuse le badge du gardien depuis ce matin.", normal);
        await made.AddAsync("ITILFollowup", new { itemtype = "Ticket", items_id = made.Badge, content = "<p>Le voyant du lecteur reste rouge.</p>", is_private = 0 });
        await made.AddAsync("ITILFollowup", new { itemtype = "Ticket", items_id = made.Badge, content = "<p>Code du coffre : " + Private + "</p>", is_private = 1 });
        await made.SolveAsync(made.Badge, "Réencodage du badge du gardien depuis le poste d’accueil.");
        await made.SolveAsync(await made.TicketAsync("Écran noir en salle de réunion", "Le grand écran ne s’allume plus.", normal), "Remplacement du câble vidéo.");

        // A first solution that the requester refused, then the one that held.
        made.Printer = await made.TicketAsync("Étiqueteuse du quai muette", "L’étiqueteuse du quai n’imprime plus aucune étiquette.", normal);
        var refused = await made.SolveAsync(made.Printer, "Redémarrage de l’étiqueteuse.");
        await made.SetAsync("ITILSolution", refused, new { status = 4 });
        await made.SetAsync("Ticket", made.Printer, new { status = 2 });
        await made.SolveAsync(made.Printer, "Remplacement du rouleau encreur DR-3400.");

        // The same trouble again, still open: restarting was tried here, and refused.
        made.Pending = await made.TicketAsync("Étiqueteuse du quai", "L’étiqueteuse du quai n’imprime plus aucune étiquette depuis lundi.", normal);
        var again = await made.SolveAsync(made.Pending, "Redémarrage de l’étiqueteuse.");
        await made.SetAsync("ITILSolution", again, new { status = 4 });
        await made.SetAsync("Ticket", made.Pending, new { status = 2 });
        await made.AddAsync("ITILFollowup", new { itemtype = "Ticket", items_id = made.Pending, content = "<p>Note interne : " + Private + "</p>", is_private = 1 });

        // Its title says nothing of it: only its description does.
        made.Untitled = await made.TicketAsync("Suite à notre appel", "Le terminal de paiement de la caisse reste hors ligne.", normal);
        await made.SolveAsync(made.Untitled, "Remplacement de la carte SIM du terminal.");

        // Tickets that name each other: a list that shows the linked ones holds the address of several tickets in one line.
        await made.AddAsync("Ticket_Ticket", new { tickets_id_1 = made.Badge, tickets_id_2 = made.Printer, link = 1 });

        made.Battery = await made.ArticleAsync("Remplacer la pile d’un badge", "<p>Le badge porte une pile CR2032.</p><ol><li>Ouvrez le badge avec le tournevis T5.</li><li>Remplacez la pile, le + vers vous.</li></ol>", faq: false);
        made.Forgotten = await made.ArticleAsync("Badge oublié : entrer au portillon", "<p>Sonnez au portillon, puis présentez le badge visiteur remis par l’accueil.</p>", faq: true);
        made.Room = await made.ArticleAsync("Réserver une salle", "<p>La réservation se fait dans le calendrier partagé.</p>", faq: false);
        await made.AddAsync("KnowbaseItem", new { name = "Pile de badge : à relire", answer = "<p>" + Draft + " : remplacer la pile du badge au four.</p>", is_faq = 0 });
        var reserved = await made.AddAsync("KnowbaseItem", new { name = "Pile du badge : codes des responsables", answer = "<p>" + Reserved + " : code maître pour remplacer la pile du badge.</p>", is_faq = 0 });
        await made.AddAsync("KnowbaseItem_Profile", new { knowbaseitems_id = reserved, profiles_id = 4, entities_id = 0, is_recursive = 1 });
        return made;
    }

    /// <summary>How many times GLPI says that an article was opened.</summary>
    internal async Task<int> ViewsAsync(int article) => (await _http.GetFromJsonAsync<JsonNode>(_root + "KnowbaseItem/" + article))!["view"]!.GetValue<int>();

    private async Task<int> UserAsync(string login)
    {
        var users = await _http.GetFromJsonAsync<JsonArray>(_root + "User?range=0-99");
        return users!.First(user => user!["name"]!.GetValue<string>() == login)!["id"]!.GetValue<int>();
    }
    private Task<int> TicketAsync(string name, string content, int requester) => AddAsync("Ticket", new { name, content = "<p>" + content + "</p>", entities_id = 0, _users_id_requester = requester });
    private Task<int> SolveAsync(int ticket, string content) => AddAsync("ITILSolution", new { itemtype = "Ticket", items_id = ticket, content = "<p>" + content + "</p>" });
    private async Task<int> ArticleAsync(string name, string answer, bool faq)
    {
        var id = await AddAsync("KnowbaseItem", new { name, answer, is_faq = faq ? 1 : 0 });
        await AddAsync("Entity_KnowbaseItem", new { knowbaseitems_id = id, entities_id = 0, is_recursive = 1 });
        return id;
    }
    private async Task<int> AddAsync(string type, object input)
    {
        using var reply = await _http.PostAsJsonAsync(_root + type, new { input });
        var text = await reply.Content.ReadAsStringAsync();
        return reply.IsSuccessStatusCode && JsonNode.Parse(text) is JsonObject made && made["id"] is { } id ? id.GetValue<int>() : throw new InvalidOperationException($"GLPI refuse « {type} » : {(int)reply.StatusCode} {text}");
    }
    private async Task SetAsync(string type, int id, object input)
    {
        using var reply = await _http.PutAsJsonAsync(_root + type + "/" + id, new { input });
        if (!reply.IsSuccessStatusCode) throw new InvalidOperationException($"GLPI refuse de changer « {type} » {id} : {(int)reply.StatusCode} {await reply.Content.ReadAsStringAsync()}");
    }
    public ValueTask DisposeAsync() { _http.Dispose(); return ValueTask.CompletedTask; }
}
