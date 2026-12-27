using System.Text.Json;
using FamilySearch;

namespace FamilySearch;

internal static class FileModes
{
    public static void Set(string path, UnixFileMode mode)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(path, mode); } catch { /* ignore */ }
    }
}

public interface IHistoryStore
{
    Task EnsureUserAsync(string userId, string email, string role, CancellationToken ct);
    Task AddAsync(HistoryEvent ev, string email, string role, CancellationToken ct);
    Task<List<HistoryEvent>> ListAsync(string userId, string email, string role, DateTimeOffset? from, DateTimeOffset? to, string? topic, string? q, int limit, CancellationToken ct);
    Task<HistoryEvent?> PatchAsync(string userId, string email, string role, string eventId, string? clickedUrl, string? note, int? rating, List<string>? topics, CancellationToken ct);
    Task<bool> DeleteAsync(string userId, string email, string role, string eventId, bool admin, CancellationToken ct);
    Task PurgeAsync(string userId, string email, string role, int retentionDays, CancellationToken ct);
    Task<List<HistoryEvent>> ListAllAsync(string userId, string email, string role, CancellationToken ct);
}

public interface IPreferencesStore
{
    Task<List<PrefRule>> GetAllAsync(string userId, string email, string role, CancellationToken ct);
    Task<PrefRule> UpsertAsync(string userId, string email, string role, PrefRule rule, CancellationToken ct);
    Task<bool> RemoveAsync(string userId, string email, string role, string domain, CancellationToken ct);
}

// ---------- JSON file fallback (offline demo) ----------
public sealed class JsonHistoryStore : IHistoryStore
{
    private readonly string _path;
    private readonly object _lock = new();
    private readonly JsonSerializerOptions _opts = new() { WriteIndented = true };

    public JsonHistoryStore(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        FileModes.Set(Path.GetDirectoryName(path)!, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private List<HistoryEvent> Load()
    {
        if (!File.Exists(_path)) return new List<HistoryEvent>();
        try
        {
            var json = File.ReadAllText(_path);
            var doc = JsonSerializer.Deserialize<Dict>(json);
            if (doc is null) throw new InvalidDataException("history JSON deserialized to null");
            return doc.Events;
        }
        catch (Exception ex)
        {
            // Never silently treat a corrupt history file as empty history: quarantine it loudly.
            var bad = _path + ".corrupt-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            File.Move(_path, bad, true);
            Console.Error.WriteLine($"history corrupt ({ex.Message}); quarantined to {bad}");
            return new List<HistoryEvent>();
        }
    }

    private const int MaxEventsPerUser = 100;
    private const long MaxHistoryBytes = 2_000_000;

    private void Save(List<HistoryEvent> events)
    {
        var capped = events
            .GroupBy(e => e.UserId)
            .SelectMany(g => g.OrderByDescending(e => e.CreatedAt).Take(MaxEventsPerUser))
            .OrderByDescending(e => e.CreatedAt)
            .ToList();
        var json = JsonSerializer.Serialize(new Dict { Events = capped }, _opts);
        while (json.Length > MaxHistoryBytes && capped.Count > 1)
        {
            capped.RemoveAt(capped.Count - 1);
            json = JsonSerializer.Serialize(new Dict { Events = capped }, _opts);
        }
        var tmp = _path + ".tmp-" + Environment.ProcessId;
        File.WriteAllText(tmp, json);
        SetFilePermissions(tmp);
        File.Move(tmp, _path, true);
    }

    private void SetFilePermissions(string path)
    {
        FileModes.Set(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private sealed class Dict { public List<HistoryEvent> Events { get; set; } = new(); }

    public Task EnsureUserAsync(string userId, string email, string role, CancellationToken ct) => Task.CompletedTask;

    public Task AddAsync(HistoryEvent ev, string email, string role, CancellationToken ct)
    {
        lock (_lock)
        {
            ev.Results = ev.Results.Take(10).ToList();
            var events = Load();
            events.Add(ev);
            Save(events);
        }
        return Task.CompletedTask;
    }

    public Task<List<HistoryEvent>> ListAsync(string userId, string email, string role, DateTimeOffset? from, DateTimeOffset? to, string? topic, string? q, int limit, CancellationToken ct)
    {
        lock (_lock)
        {
            var events = Load().Where(e => e.UserId == userId);
            if (from.HasValue) events = events.Where(e => e.CreatedAt >= from.Value);
            if (to.HasValue) events = events.Where(e => e.CreatedAt <= to.Value);
            if (!string.IsNullOrWhiteSpace(topic)) events = events.Where(e => e.Topics.Contains(topic, StringComparer.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(q)) events = events.Where(e => e.Query.Contains(q, StringComparison.OrdinalIgnoreCase));
            return Task.FromResult(events.OrderByDescending(e => e.CreatedAt).Take(Math.Clamp(limit, 1, 200)).ToList());
        }
    }

    public Task<bool> DeleteAsync(string userId, string email, string role, string eventId, bool admin, CancellationToken ct)
    {
        lock (_lock)
        {
            var events = Load();
            var ev = events.FirstOrDefault(e => e.EventId == eventId && (admin || e.UserId == userId));
            if (ev is null) return Task.FromResult(false);
            events.Remove(ev);
            Save(events);
            return Task.FromResult(true);
        }
    }

    public Task PurgeAsync(string userId, string email, string role, int retentionDays, CancellationToken ct)
    {
        lock (_lock)
        {
            var events = Load();
            var cutoff = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, retentionDays));
            var kept = events.Where(e => e.UserId != userId || e.CreatedAt >= cutoff).ToList();
            if (kept.Count != events.Count) Save(kept);
            return Task.CompletedTask;
        }
    }

    public Task<List<HistoryEvent>> ListAllAsync(string userId, string email, string role, CancellationToken ct)
    {
        lock (_lock)
        {
            return Task.FromResult(Load());
        }
    }

    public Task<HistoryEvent?> PatchAsync(string userId, string email, string role, string eventId, string? clickedUrl, string? note, int? rating, List<string>? topics, CancellationToken ct)
    {
        lock (_lock)
        {
            var events = Load();
            var ev = events.FirstOrDefault(e => e.UserId == userId && e.EventId == eventId);
            if (ev is null) return Task.FromResult<HistoryEvent?>(null);
            if (clickedUrl is not null) ev.ClickedUrl = clickedUrl;
            if (note is not null) ev.Notes = note;
            if (rating.HasValue)
            {
                if (rating.Value is < 0 or > 5) throw new ArgumentException("rating must be 0..5");
                ev.Rating = rating.Value;
            }
            if (topics is not null) ev.Topics = topics;
            Save(events);
            return Task.FromResult<HistoryEvent?>(ev);
        }
    }
}

public sealed class JsonPreferencesStore : IPreferencesStore
{
    private readonly string _path;
    private readonly object _lock = new();
    private JsonSerializerOptions _opts = new() { WriteIndented = true };

    private sealed class Dict { public Dictionary<string, List<PrefRule>> Users { get; set; } = new(); }

    public JsonPreferencesStore(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    }

    private Dict Load()
    {
        if (!File.Exists(_path)) return new Dict();
        try
        {
            return JsonSerializer.Deserialize<Dict>(File.ReadAllText(_path)) ?? new Dict();
        }
        catch { return new Dict(); }
    }

    private void Save(Dict dict)
    {
        File.WriteAllText(_path, JsonSerializer.Serialize(dict, _opts));
        FileModes.Set(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var dir = Path.GetDirectoryName(_path);
        if (dir != null)
            FileModes.Set(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public Task<List<PrefRule>> GetAllAsync(string userId, string email, string role, CancellationToken ct)
    {
        lock (_lock)
        {
            var dict = Load();
            return Task.FromResult(dict.Users.TryGetValue(userId, out var rules) ? rules.Select(r => new PrefRule { Domain = r.Domain, Action = r.Action, Weight = r.Weight }).ToList() : new());
        }
    }

    public Task<PrefRule> UpsertAsync(string userId, string email, string role, PrefRule rule, CancellationToken ct)
    {
        var domain = Normalise(rule.Domain);
        if (!System.Text.RegularExpressions.Regex.IsMatch(domain, @"^(?!-)[a-z0-9-]+(\.[a-z0-9-]+)+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new ArgumentException("Invalid domain");
        var action = rule.Action.ToLowerInvariant();
        if (action is not ("boost" or "demote" or "pin" or "block"))
            throw new ArgumentException("Action must be boost, demote, pin or block");
        var weight = rule.Weight <= 0 ? 1.0 : Math.Min(3.0, rule.Weight);
        var norm = new PrefRule { Domain = domain, Action = action, Weight = weight };

        lock (_lock)
        {
            var dict = Load();
            if (!dict.Users.TryGetValue(userId, out var rules)) { rules = new List<PrefRule>(); dict.Users[userId] = rules; }
            rules.RemoveAll(r => string.Equals(r.Domain, domain, StringComparison.OrdinalIgnoreCase));
            rules.Add(norm);
            Save(dict);
        }
        return Task.FromResult(norm);
    }

    public Task<bool> RemoveAsync(string userId, string email, string role, string domain, CancellationToken ct)
    {
        lock (_lock)
        {
            var dict = Load();
            if (!dict.Users.TryGetValue(userId, out var rules)) return Task.FromResult(false);
            var d = Normalise(domain);
            var removed = rules.RemoveAll(r => string.Equals(r.Domain, d, StringComparison.OrdinalIgnoreCase));
            if (removed > 0) Save(dict);
            return Task.FromResult(removed > 0);
        }
    }

    private static string Normalise(string value)
    {
        var domain = value.Trim().ToLowerInvariant();
        if (domain.Contains("://") && Uri.TryCreate(domain, UriKind.Absolute, out var uri))
            domain = uri.Host.ToLowerInvariant();
        if (domain.Contains('/')) domain = domain[..domain.IndexOf('/')];
        return domain.StartsWith("www.") ? domain[4..] : domain;
    }
}

// ---------- Postgres (Npgsql) when DATABASE_URL is set ----------
public sealed class PgStore
{
    public PgStore(string connectionString)
    {
        ConnectionString = connectionString;
    }

    public string ConnectionString { get; }

    public async Task<T> WithUserAsync<T>(string userId, string email, string role, Func<Npgsql.NpgsqlConnection, Npgsql.NpgsqlTransaction, Task<T>> work, CancellationToken ct)
    {
        await using var conn = new Npgsql.NpgsqlConnection(ConnectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // RLS: set app.user_id for the current transaction (RLS uses current_setting('app.user_id', true))
        await ExecAsync(conn, tx, "SET LOCAL app.user_id = @u", ct, new Npgsql.NpgsqlParameter("@u", userId));
        // users row upsert (RLS policy requires user_id = set app.user_id)
        await ExecAsync(conn, tx,
            "INSERT INTO users(user_id,email,role,last_seen_at) VALUES(@u,@e,@r,now()) ON CONFLICT(user_id) DO UPDATE SET email=EXCLUDED.email, role=EXCLUDED.role, last_seen_at=now()",
            ct, new Npgsql.NpgsqlParameter("@u", userId), new Npgsql.NpgsqlParameter("@e", email), new Npgsql.NpgsqlParameter("@r", role));
        var result = await work(conn, tx);
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task WithUserAsync(string userId, string email, string role, Func<Npgsql.NpgsqlConnection, Npgsql.NpgsqlTransaction, Task> work, CancellationToken ct)
    {
        await WithUserAsync(userId, email, role, async (c, t) => { await work(c, t); return 0; }, ct);
    }

    private static async Task ExecAsync(Npgsql.NpgsqlConnection conn, Npgsql.NpgsqlTransaction tx, string sql, CancellationToken ct, params Npgsql.NpgsqlParameter[] ps)
    {
        await using var cmd = new Npgsql.NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddRange(ps);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

public sealed class PgHistoryStore : IHistoryStore
{
    private readonly PgStore _pg;

    public PgHistoryStore(string connectionString) => _pg = new PgStore(connectionString);

    public Task EnsureUserAsync(string userId, string email, string role, CancellationToken ct) => Task.CompletedTask;

    public Task AddAsync(HistoryEvent ev, string email, string role, CancellationToken ct)
    {
        ev.Results = ev.Results.Take(10).ToList();
        return _pg.WithUserAsync(ev.UserId, email, role, async (conn, tx) =>
        {
            await using var cmd = new Npgsql.NpgsqlCommand(
                "INSERT INTO search_events(event_id,user_id,query,created_at,providers,model_id,result_count,clicked_url,note,rating,topics) VALUES(@e,@u,@q,@c,@p,@m,@r,@cl,@n,@rt,@t)", conn, tx);
            cmd.Parameters.AddWithValue("@e", Guid.Parse(ev.EventId));
            cmd.Parameters.AddWithValue("@u", ev.UserId);
            cmd.Parameters.AddWithValue("@q", ev.Query);
            cmd.Parameters.AddWithValue("@c", ev.CreatedAt);
            cmd.Parameters.AddWithValue("@p", ev.Providers.ToArray());
            cmd.Parameters.AddWithValue("@m", string.IsNullOrWhiteSpace(ev.ModelId) ? DBNull.Value : ev.ModelId);
            cmd.Parameters.AddWithValue("@r", ev.ResultCount);
            cmd.Parameters.AddWithValue("@cl", string.IsNullOrWhiteSpace(ev.ClickedUrl) ? DBNull.Value : ev.ClickedUrl);
            cmd.Parameters.AddWithValue("@n", string.IsNullOrWhiteSpace(ev.Notes) ? DBNull.Value : ev.Notes);
            cmd.Parameters.AddWithValue("@rt", ev.Rating <= 0 ? DBNull.Value : ev.Rating);
            cmd.Parameters.AddWithValue("@t", ev.Topics.ToArray());
            await cmd.ExecuteNonQueryAsync(ct);

            // Persist up to 10 result snapshots (payload is the full hit JSON).
            foreach (var hit in ev.Results.Take(10))
            {
                var provider = hit.SeenIn.FirstOrDefault() ?? ev.Providers.FirstOrDefault() ?? "unknown";
                await using var snap = new Npgsql.NpgsqlCommand(
                    "INSERT INTO result_snapshots(user_id,event_id,provider,title,url,snippet,domain,score,payload) VALUES(@u,@e,@p,@t,@url,@s,@d,@sc,@payload)", conn, tx);
                snap.Parameters.AddWithValue("@u", ev.UserId);
                snap.Parameters.AddWithValue("@e", Guid.Parse(ev.EventId));
                snap.Parameters.AddWithValue("@p", provider);
                snap.Parameters.AddWithValue("@t", hit.Title);
                snap.Parameters.AddWithValue("@url", hit.Url);
                snap.Parameters.AddWithValue("@s", hit.Snippet);
                snap.Parameters.AddWithValue("@d", hit.Domain);
                snap.Parameters.AddWithValue("@sc", hit.Score);
                snap.Parameters.AddWithValue("@payload", System.Text.Json.JsonSerializer.Serialize(hit));
                await snap.ExecuteNonQueryAsync(ct);
            }
        }, ct);
    }

    public Task<List<HistoryEvent>> ListAsync(string userId, string email, string role, DateTimeOffset? from, DateTimeOffset? to, string? topic, string? q, int limit, CancellationToken ct)
    {
        return _pg.WithUserAsync(userId, email, role, async (conn, tx) =>
        {
            var sql = "SELECT event_id,user_id,query,created_at,providers,model_id,result_count,clicked_url,note,rating,topics FROM search_events WHERE user_id = @u";
            var ps = new List<Npgsql.NpgsqlParameter> { new("@u", userId) };
            if (from.HasValue) { sql += " AND created_at >= @f"; ps.Add(new("@f", from.Value)); }
            if (to.HasValue) { sql += " AND created_at <= @t"; ps.Add(new("@t", to.Value)); }
            if (!string.IsNullOrWhiteSpace(topic)) { sql += " AND @topic = ANY(topics)"; ps.Add(new("@topic", topic)); }
            if (!string.IsNullOrWhiteSpace(q)) { sql += " AND query ILIKE '%' || @q || '%'"; ps.Add(new("@q", q)); }
            sql += " ORDER BY created_at DESC LIMIT @lim";
            ps.Add(new("@lim", Math.Clamp(limit, 1, 200)));
            await using var cmd = new Npgsql.NpgsqlCommand(sql, conn, tx);
            foreach (var p in ps) cmd.Parameters.Add(p);
            var list = new List<HistoryEvent>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(new HistoryEvent
                {
                    EventId = reader.GetGuid(0).ToString(),
                    UserId = reader.GetString(1),
                    Query = reader.GetString(2),
                    CreatedAt = reader.GetFieldValue<DateTimeOffset>(3),
                    Providers = reader[4] is string[] pa ? pa.ToList() : new(),
                    ModelId = reader[5] is string m ? m : "",
                    ResultCount = reader.GetInt32(6),
                    ClickedUrl = reader[7] is string cu ? cu : "",
                    Notes = reader[8] is string n ? n : "",
                    Rating = reader[9] is int r ? r : 0,
                    Topics = reader[10] is string[] tp ? tp.ToList() : new()
                });
            }
            await reader.CloseAsync();
            await LoadSnapshotsAsync(conn, tx, list, ct);
            return list;
        }, ct);
    }

    private static async Task LoadSnapshotsAsync(Npgsql.NpgsqlConnection conn, Npgsql.NpgsqlTransaction tx, List<HistoryEvent> events, CancellationToken ct)
    {
        if (events.Count == 0) return;
        var eventIds = events.Select(e => Guid.Parse(e.EventId)).ToArray();
        await using var cmd = new Npgsql.NpgsqlCommand(
            "SELECT event_id, payload FROM result_snapshots WHERE event_id = ANY(@ids) ORDER BY created_at", conn, tx);
        cmd.Parameters.AddWithValue("@ids", eventIds);
        var payloads = new Dictionary<Guid, List<string>>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var id = reader.GetGuid(0);
            var payload = reader.GetString(1);
            if (!payloads.TryGetValue(id, out var list)) { list = new List<string>(); payloads[id] = list; }
            if (list.Count < 10) list.Add(payload);
        }
        foreach (var ev in events)
        {
            if (Guid.TryParse(ev.EventId, out var id) && payloads.TryGetValue(id, out var items))
            {
                ev.Results = items.Select(p => System.Text.Json.JsonSerializer.Deserialize<SearchHit>(p)).Where(h => h is not null).Select(h => h!).Take(10).ToList();
            }
        }
    }

    public Task<bool> DeleteAsync(string userId, string email, string role, string eventId, bool admin, CancellationToken ct)
    {
        if (!Guid.TryParse(eventId, out var gid)) return Task.FromResult(false);
        return _pg.WithUserAsync(userId, email, role, async (conn, tx) =>
        {
            // Admin deletion against another user's event is blocked by RLS (expected); owner delete works.
            await using var cmd = new Npgsql.NpgsqlCommand(
                "DELETE FROM search_events WHERE event_id = @e", conn, tx);
            cmd.Parameters.AddWithValue("@e", gid);
            var n = await cmd.ExecuteNonQueryAsync(ct);
            return n > 0;
        }, ct);
    }

    public Task PurgeAsync(string userId, string email, string role, int retentionDays, CancellationToken ct)
    {
        return _pg.WithUserAsync(userId, email, role, async (conn, tx) =>
        {
            var cutoff = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, retentionDays));
            await using var cmd = new Npgsql.NpgsqlCommand(
                "DELETE FROM search_events WHERE created_at < @cutoff", conn, tx);
            cmd.Parameters.AddWithValue("@cutoff", cutoff);
            await cmd.ExecuteNonQueryAsync(ct);
        }, ct);
    }

    public Task<List<HistoryEvent>> ListAllAsync(string userId, string email, string role, CancellationToken ct)
    {
        // Admin aggregate visibility. NOTE: RLS means cross-user aggregates are only possible for
        // rows the admin can read (its own); cross-user aggregation requires a db/ RLS relaxation
        // which is out of scope here.
        return _pg.WithUserAsync(userId, email, role, async (conn, tx) =>
        {
            await using var cmd = new Npgsql.NpgsqlCommand(
                "SELECT event_id,user_id,query,created_at,providers,model_id,result_count,clicked_url,note,rating,topics FROM search_events ORDER BY created_at DESC LIMIT 5000", conn, tx);
            var list = new List<HistoryEvent>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(new HistoryEvent
                {
                    EventId = reader.GetGuid(0).ToString(),
                    UserId = reader.GetString(1),
                    Query = reader.GetString(2),
                    CreatedAt = reader.GetFieldValue<DateTimeOffset>(3),
                    Providers = reader[4] is string[] pa ? pa.ToList() : new(),
                    ModelId = reader[5] is string m ? m : "",
                    ResultCount = reader.GetInt32(6),
                    ClickedUrl = reader[7] is string cu ? cu : "",
                    Notes = reader[8] is string n ? n : "",
                    Rating = reader[9] is int r ? r : 0,
                    Topics = reader[10] is string[] tp ? tp.ToList() : new()
                });
            }
            return list;
        }, ct);
    }

    public Task<HistoryEvent?> PatchAsync(string userId, string email, string role, string eventId, string? clickedUrl, string? note, int? rating, List<string>? topics, CancellationToken ct) {
        return _pg.WithUserAsync(userId, email, role, async (conn, tx) =>
        {
            if (!Guid.TryParse(eventId, out var parsedId)) throw new ArgumentException("eventId must be a valid GUID");
            var sets = new List<string>();
            var ps = new List<Npgsql.NpgsqlParameter> { new("@u", userId), new("@e", parsedId) };
            if (clickedUrl is not null) { sets.Add("clicked_url = @cl"); ps.Add(new("@cl", clickedUrl)); }
            if (note is not null) { sets.Add("note = @n"); ps.Add(new("@n", note)); }
            if (rating.HasValue) { sets.Add("rating = @rt"); ps.Add(new("@rt", rating.Value)); }
            if (topics is not null) { sets.Add("topics = @tp"); ps.Add(new("@tp", topics.ToArray())); }
            if (sets.Count == 0)
            {
                // no-op: fetch to return the event
                await using var sel = new Npgsql.NpgsqlCommand("SELECT event_id,user_id,query,created_at,providers,model_id,result_count,clicked_url,note,rating,topics FROM search_events WHERE user_id=@u AND event_id=@e", conn, tx);
                foreach (var p in ps) sel.Parameters.Add(p);
                await using var selReader = await sel.ExecuteReaderAsync(ct);
                if (!await selReader.ReadAsync(ct)) return (HistoryEvent?)null;
                return Map(selReader);
            }
            await using var cmd = new Npgsql.NpgsqlCommand($"UPDATE search_events SET {string.Join(",", sets)} WHERE user_id=@u AND event_id=@e RETURNING event_id,user_id,query,created_at,providers,model_id,result_count,clicked_url,note,rating,topics", conn, tx);
            foreach (var p in ps) cmd.Parameters.Add(p);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return (HistoryEvent?)null;
            return Map(reader);
        }, ct);
    }

    private static HistoryEvent Map(Npgsql.NpgsqlDataReader reader) => new HistoryEvent
    {
        EventId = reader.GetGuid(0).ToString(),
        UserId = reader.GetString(1),
        Query = reader.GetString(2),
        CreatedAt = reader.GetFieldValue<DateTimeOffset>(3),
        Providers = reader[4] is string[] pa ? pa.ToList() : new(),
        ModelId = reader[5] is string m ? m : "",
        ResultCount = reader.GetInt32(6),
        ClickedUrl = reader[7] is string cu ? cu : "",
        Notes = reader[8] is string n ? n : "",
        Rating = reader[9] is int r ? r : 0,
        Topics = reader[10] is string[] tp ? tp.ToList() : new()
    };
}

public sealed class PgPreferencesStore : IPreferencesStore
{
    private readonly PgStore _pg;

    public PgPreferencesStore(string connectionString) => _pg = new PgStore(connectionString);

    public Task<List<PrefRule>> GetAllAsync(string userId, string email, string role, CancellationToken ct)
    {
        return _pg.WithUserAsync(userId, email, role, async (conn, tx) =>
        {
            await using var cmd = new Npgsql.NpgsqlCommand("SELECT domain,rule FROM domain_preferences WHERE user_id=@u ORDER BY domain", conn, tx);
            cmd.Parameters.AddWithValue("@u", userId);
            var list = new List<PrefRule>();
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                list.Add(new PrefRule { Domain = reader.GetString(0), Action = reader.GetString(1), Weight = 1.0 });
            return list;
        }, ct);
    }

    public Task<PrefRule> UpsertAsync(string userId, string email, string role, PrefRule rule, CancellationToken ct)
    {
        var domain = Normalise(rule.Domain);
        var action = rule.Action.ToLowerInvariant();
        if (action is not ("boost" or "demote" or "pin" or "block"))
            throw new ArgumentException("Action must be boost, demote, pin or block");
        var weight = rule.Weight <= 0 ? 1.0 : Math.Min(3.0, rule.Weight);
        return _pg.WithUserAsync(userId, email, role, async (conn, tx) =>
        {
            await using var cmd = new Npgsql.NpgsqlCommand("INSERT INTO domain_preferences(user_id,domain,rule) VALUES(@u,@d,@r) ON CONFLICT(user_id,domain) DO UPDATE SET rule=EXCLUDED.rule", conn, tx);
            cmd.Parameters.AddWithValue("@u", userId);
            cmd.Parameters.AddWithValue("@d", domain);
            cmd.Parameters.AddWithValue("@r", action);
            await cmd.ExecuteNonQueryAsync(ct);
            return new PrefRule { Domain = domain, Action = action, Weight = weight };
        }, ct);
    }

    public Task<bool> RemoveAsync(string userId, string email, string role, string domain, CancellationToken ct)
    {
        var d = Normalise(domain);
        return _pg.WithUserAsync(userId, email, role, async (conn, tx) =>
        {
            await using var cmd = new Npgsql.NpgsqlCommand("DELETE FROM domain_preferences WHERE user_id=@u AND domain=@d", conn, tx);
            cmd.Parameters.AddWithValue("@u", userId);
            cmd.Parameters.AddWithValue("@d", d);
            var n = await cmd.ExecuteNonQueryAsync(ct);
            return n > 0;
        }, ct);
    }

    private static string Normalise(string value)
    {
        var domain = value.Trim().ToLowerInvariant();
        if (domain.Contains("://") && Uri.TryCreate(domain, UriKind.Absolute, out var uri))
            domain = uri.Host.ToLowerInvariant();
        if (domain.Contains('/')) domain = domain[..domain.IndexOf('/')];
        return domain.StartsWith("www.") ? domain[4..] : domain;
    }
}
