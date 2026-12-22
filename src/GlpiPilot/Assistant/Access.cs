namespace GlpiPilot.Assistant;

/// <summary>Who is served, and so what may be shown. The account decides; the mode chosen on the page can only narrow it.</summary>
internal sealed class Access
{
    internal const string RequesterMode = "requester";
    internal static readonly Access Technician = new(false), Requester = new(true);

    private Access(bool publishedOnly) => PublishedOnly = publishedOnly;

    /// <summary>Only what the helpdesk published: no title, no number and no description of anybody's ticket.</summary>
    internal bool PublishedOnly { get; }

    /// <summary>The rights of an account in the mode asked for. An account that is not known to be a technician's sees what a requester sees.</summary>
    internal static Access Of(string profile, string mode) => profile is "tech" or "admin" && mode != RequesterMode ? Technician : Requester;
}
