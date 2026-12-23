using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;

namespace GlpiPilot.Core;

public sealed record WorkspaceRestorePlan(IReadOnlyList<TeamWorkspaceItem> Missing, IReadOnlyList<TeamWorkspaceItem> Deleted, IReadOnlyList<TeamWorkspaceItem> Changed, int Same, int Unknown, int Newer);

/// <summary>The work that exists nowhere else: visits, preparations, notes. Collected records are read again from GLPI and stay out.</summary>
public static class WorkspaceBackup
{
    public const int MaximumBytes = 96 * 1024 * 1024;
    public static byte[]? Read(string databasePath)
    {
        if (!File.Exists(databasePath)) return null;
        // Read only: this copy is taken before the new version changes anything in the database.
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()); db.Open();
        using var known = db.CreateCommand(); known.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='gp_team_items'";
        if (Convert.ToInt64(known.ExecuteScalar(), CultureInfo.InvariantCulture) == 0) return null;
        using var query = db.CreateCommand(); query.CommandText = "SELECT document_json FROM gp_team_items WHERE deleted=0 AND kind NOT IN ('team-dataset','statistics') ORDER BY id";
        using var output = new MemoryStream(); using var reader = query.ExecuteReader();
        while (reader.Read())
        {
            output.Write(Encoding.UTF8.GetBytes(reader.GetString(0))); output.WriteByte((byte)'\n');
            if (output.Length > MaximumBytes) throw new InvalidDataException("L’espace d’équipe dépasse 96 Mio : il n’est pas dans la sauvegarde automatique.");
        }
        return output.Length == 0 ? null : output.ToArray();
    }
    public static async Task<WorkspaceRestorePlan> PlanAsync(byte[] content, TeamWorkspaceStore store, CancellationToken ct)
    {
        List<TeamWorkspaceItem> missing = [], deleted = [], changed = []; int same = 0, unknown = 0, newer = 0;
        using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8);
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0) continue;
            TeamWorkspaceItem item;
            // One contribution this version cannot read is counted and said. It does not hold back the others.
            try { item = TeamWorkspaceCodec.Read(line); } catch (InvalidDataException) { unknown++; continue; }
            var current = await store.GetAsync(item.Id, ct).ConfigureAwait(false);
            if (current is null) missing.Add(item);
            // Written since by a newer version: this one cannot replace what it cannot read.
            else if (current.Unreadable && !item.Unreadable) newer++;
            else if (current.Deleted) deleted.Add(item);
            else if (TeamWorkspaceCodec.ContentHash(current) == TeamWorkspaceCodec.ContentHash(item)) same++;
            else changed.Add(item);
        }
        return new(missing, deleted, changed, same, unknown, newer);
    }
    /// <summary>A restored contribution is an ordinary new revision: sharing carries it like any other change, and nothing later is overwritten in silence.
    /// One that the store refuses, because the team changed it meanwhile, stays as it is and does not hold back the others.</summary>
    public static async Task<(int Restored, int Left)> RestoreAsync(IEnumerable<TeamWorkspaceItem> items, TeamWorkspaceStore store, CancellationToken ct)
    {
        int restored = 0, left = 0;
        foreach (var item in items)
        {
            var current = await store.GetAsync(item.Id, ct).ConfigureAwait(false);
            try { await store.SaveAsync(item, current?.Revision, ct).ConfigureAwait(false); restored++; }
            catch (InvalidOperationException) { left++; }
        }
        return (restored, left);
    }
}
