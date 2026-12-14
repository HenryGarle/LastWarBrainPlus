using System.Text.Json;

namespace LastWar.Storage;

/// <summary>
/// Saved season brackets (10 attacking v 10 defending alliances, a season group to pick them from, the dates the
/// bracket is for) and the war game over them (Bracket). Admin only: this is a side's attack plan.
/// </summary>
public sealed class BracketStore(string path)
{
    List<Dictionary<string, object?>> Query(string sql, params (string Name, object? Value)[] ps)
    {
        using var c = Db.Open(path);
        return Db.Rows(c, sql, ps);
    }

    public void EnsureSchema()
    {
        if (!Db.FirstTime(path, "BracketStore")) return;
        Db.Exec(path, """
            CREATE TABLE IF NOT EXISTS season_bracket (
                id BIGSERIAL PRIMARY KEY, name TEXT NOT NULL, cfg BIGINT,
                attackers TEXT NOT NULL DEFAULT '[]', defenders TEXT NOT NULL DEFAULT '[]',
                date_from TEXT NOT NULL DEFAULT '', date_to TEXT NOT NULL DEFAULT '', updated_at TEXT NOT NULL);
            """);
    }

    /// <summary>One side's alliance as saved: id plus the tag and server it had (tags repeat across servers and change).</summary>
    public sealed record Side(string Id, string Tag, long Server);

    public List<Dictionary<string, object?>> List()
    {
        EnsureSchema();
        return Query("""
            SELECT id, name, cfg, attackers, defenders, date_from AS "from", date_to AS "to", updated_at AS "updatedAt"
            FROM season_bracket ORDER BY updated_at DESC;
            """);
    }

    /// <summary>Insert (id null) or update; returns the id.</summary>
    public long Save(long? id, string name, long? cfg, IReadOnlyList<Side> attackers, IReadOnlyList<Side> defenders, string from, string to)
    {
        EnsureSchema();
        var ps = new (string, object?)[]
        {
            ("@n", name), ("@c", cfg), ("@a", JsonSerializer.Serialize(attackers)), ("@d", JsonSerializer.Serialize(defenders)),
            ("@f", from), ("@t", to), ("@u", DateTimeOffset.UtcNow.ToString("O")), ("@id", id ?? 0),
        };
        if (id is null)
            return Convert.ToInt64(Query("""
                INSERT INTO season_bracket (name, cfg, attackers, defenders, date_from, date_to, updated_at)
                VALUES (@n, @c, @a, @d, @f, @t, @u) RETURNING id;
                """, ps)[0]["id"]);
        Db.Exec(path, """
            UPDATE season_bracket SET name = @n, cfg = @c, attackers = @a, defenders = @d, date_from = @f, date_to = @t, updated_at = @u WHERE id = @id;
            """, ps);
        return id.Value;
    }

    public void Delete(long id) { EnsureSchema(); Db.Exec(path, "DELETE FROM season_bracket WHERE id = @id;", ("@id", id)); }

    /// <summary>Alliances (5+ members) to pick from: on the servers of season group cfg, or every tracked server.</summary>
    public List<Dictionary<string, object?>> Alliances(long? cfg)
    {
        new ServerRegistry(path).EnsureSchema();
        return Query("""
            WITH srv AS (
              SELECT server_id FROM (SELECT DISTINCT ON (server_id) server_id, cfg_id FROM server_season_cfg ORDER BY server_id, last_seen DESC) g WHERE g.cfg_id = @c
              UNION SELECT server_id FROM server_season_hand WHERE cfg_id = @c
              UNION SELECT server_id FROM server_track WHERE @c = 0 AND level = 'full')
            SELECT alliance_id AS id, MAX(tag) AS tag, mode() WITHIN GROUP (ORDER BY server) AS server, COUNT(*) AS members,
                   COALESCE(SUM(hero), 0) AS hero, COALESCE(MAX(hero), 0) AS "topHero"
            FROM player_latest WHERE alliance_id <> '' AND profiled_at IS NOT NULL AND server IN (SELECT server_id FROM srv)
            GROUP BY alliance_id HAVING COUNT(*) >= 5 ORDER BY SUM(hero) DESC NULLS LAST;
            """, ("@c", cfg ?? 0));
    }

    /// <summary>
    /// Every current member of the given alliances with hero power, recency and event presence per weekday.
    /// Presence is measured from <paramref name="since"/> (the season start when known - pre-season 12:00 habits are a
    /// poor guide: hosted 2026-12-14, top-30s 39% at real S3 events v 56% before, correlation 0.35), at most
    /// EventWeeks back. Event days with no profile reading around the event hour (collector down) are left out.
    /// </summary>
    public (Dictionary<string, List<Bracket.Player>> Players, int Wed, int Sat, DateTime Since) Members(IReadOnlyCollection<string> allianceIds, DateTime? seasonStart)
    {
        var ids = allianceIds.Distinct().ToArray();
        var now = DateTime.UtcNow;
        var since = new[] { now.Date.AddDays(-7 * Bracket.EventWeeks), (seasonStart ?? DateTime.MinValue).Date }.Max();
        // Event days that happened (hour over) AND that we sampled: a profile reading between 11:00 and 14:00.
        var sampled = Query("""
            SELECT DISTINCT (taken_at::timestamptz AT TIME ZONE 'UTC')::date AS d FROM profile_reading
            WHERE taken_at >= @s AND EXTRACT(hour FROM (taken_at::timestamptz AT TIME ZONE 'UTC')) BETWEEN @h - 1 AND @h + 1;
            """, ("@s", new DateTimeOffset(since, TimeSpan.Zero).ToString("O")), ("@h", (double)Bracket.EventHour))
            .Select(r => r["d"] is DateOnly d ? d.ToDateTime(TimeOnly.MinValue) : Convert.ToDateTime(r["d"]).Date).ToHashSet();
        int Events(DayOfWeek d) => Enumerable.Range(0, (now.Date - since).Days + 1).Select(i => now.Date.AddDays(-i))
            .Count(x => x.DayOfWeek == d && x.AddHours(Bracket.EventHour + 1) <= now && sampled.Contains(x));
        var nWed = Events(DayOfWeek.Wednesday); var nSat = Events(DayOfWeek.Saturday);
        var sinceIso = new DateTimeOffset(since, TimeSpan.Zero).ToString("O");
        var rows = Query($"""
            WITH g AS (SELECT uid, alliance_id, COALESCE(hero, 0) AS hero FROM player_latest WHERE alliance_id = ANY(@ids) AND profiled_at IS NOT NULL),
            -- A last-seen moment counts only when power or kills went up since the previous one: passive losses (troops
            -- dying, a base being hit) move lastUpdateTime too (hosted 2026-12-14: 35% of Wednesday and 19% of Saturday
            -- event-hour moments were power down, kills unchanged). Donations and chat always count.
            s0 AS (SELECT s.uid, s.seen_at, (s.power > LAG(s.power) OVER w OR s.army_kill > LAG(s.army_kill) OVER w) AS rose
                   FROM player_seen s JOIN g ON g.uid = s.uid
                   WHERE s.seen_at >= @since0 AND NOT {PlayerActivity.NotALogin("s.seen_at")}
                   WINDOW w AS (PARTITION BY s.uid ORDER BY s.seen_at)),
            m AS (
                SELECT uid, (seen_at::timestamptz AT TIME ZONE 'UTC') AS at FROM s0 WHERE seen_at >= @since AND rose
                UNION ALL SELECT a.uid, (a.donated_at::timestamptz AT TIME ZONE 'UTC') FROM alliance_member_sample a JOIN g ON g.uid = a.uid WHERE a.donated_at >= @since
                UNION ALL SELECT c.sender_uid, (c.sent_at::timestamptz AT TIME ZONE 'UTC') FROM chat_message c JOIN g ON g.uid = c.sender_uid WHERE c.sent_at >= @since),
            d AS (SELECT uid, EXTRACT(dow FROM at) AS dow, at::date AS day, MAX(CASE WHEN EXTRACT(hour FROM at) = @h THEN 1.0 ELSE 0.5 END) AS sc FROM m
                  WHERE EXTRACT(dow FROM at) IN (3, 6) AND EXTRACT(hour FROM at) BETWEEN @h - 1 AND @h + 1
                    AND at::date + (@h + 1) * interval '1 hour' <= (now() AT TIME ZONE 'UTC') AND at::date = ANY(@days)
                  GROUP BY 1, 2, 3),
            ev AS (SELECT uid, LEAST(1.0, COALESCE(SUM(sc) FILTER (WHERE dow = 3), 0) / @nw) AS wed,
                              LEAST(1.0, COALESCE(SUM(sc) FILTER (WHERE dow = 6), 0) / @ns) AS sat FROM d GROUP BY uid)
            SELECT g.alliance_id AS a, g.hero,
                   CASE WHEN pa.last_active_at >= {Db.AgoIso("1 day")} THEN 1 WHEN pa.last_active_at >= {Db.AgoIso("3 days")} THEN 0.75
                        WHEN pa.last_active_at >= {Db.AgoIso("7 days")} THEN 0.35 ELSE 0.1 END AS w,
                   COALESCE(ev.wed, 0) AS wed, COALESCE(ev.sat, 0) AS sat
            FROM g LEFT JOIN player_activity pa ON pa.uid = g.uid LEFT JOIN ev ON ev.uid = g.uid;
            """, ("@ids", ids), ("@since", sinceIso), ("@since0", new DateTimeOffset(since.AddDays(-7), TimeSpan.Zero).ToString("O")), ("@h", (double)Bracket.EventHour), ("@nw", (double)Math.Max(1, nWed)), ("@ns", (double)Math.Max(1, nSat)), ("@days", sampled.Select(DateOnly.FromDateTime).ToArray()));
        var res = ids.ToDictionary(i => i, _ => new List<Bracket.Player>());
        foreach (var r in rows)
            res[(string)r["a"]!].Add(new(Convert.ToDouble(r["hero"]), Convert.ToDouble(r["w"]), Convert.ToDouble(r["wed"]), Convert.ToDouble(r["sat"])));
        return (res, nWed, nSat, since);
    }

    /// <summary>
    /// The war game: for each event weekday, every attacker against every defender. Per pair: siege break chance
    /// (Wednesday and Saturday) and, on Saturday, the open-fight chance. Per alliance: members, expected on,
    /// top-1 / top-5 / top-30 hero power that turns up.
    /// </summary>
    public Dictionary<string, object?> Wargame(IReadOnlyList<string> attackers, IReadOnlyList<string> defenders, double steep, int slots, long? cfg = null)
    {
        steep = Math.Clamp(steep, 1, 4);
        slots = Math.Clamp(slots, 5, 100);
        // Season start of the bracket's group (lw_season start_time "yyyy/MM/dd HH:mm:ss"), if one is picked.
        DateTime? start = null;
        if (cfg is long g && Query("SELECT start_time AS s FROM game_season WHERE id = @c;", ("@c", g)).FirstOrDefault()?["s"] is string st
            && DateTime.TryParse(st.Replace('/', '-'), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var sd)
            && sd <= DateTime.UtcNow) start = sd;
        var (members, nWed, nSat, since) = Members([.. attackers, .. defenders], start);
        object Summary(string id, DayOfWeek day)
        {
            var ms = members[id];
            return new Dictionary<string, object?>
            {
                ["id"] = id, ["members"] = ms.Count, ["on"] = Math.Round(ms.Sum(p => Bracket.On(p, day)), 1),
                ["top1"] = (long)ms.Select(p => p.Hero).DefaultIfEmpty(0).Max(),
                ["top1On"] = (long)Bracket.CoreOn(ms, day, 1), ["top5On"] = (long)Bracket.CoreOn(ms, day, 5), ["top30On"] = (long)Bracket.CoreOn(ms, day, 30),
            };
        }
        var days = new List<Dictionary<string, object?>>();
        foreach (var day in Bracket.EventDays)
        {
            var grid = attackers.Select(a => defenders.Select(d =>
            {
                var s = Bracket.Siege(members[a], members[d], day, slots);
                return new Dictionary<string, object?>
                {
                    ["attack"] = Math.Round(Bracket.Attack(members[a], members[d], day, steep), 3),
                    ["breaks"] = Math.Round(s.Breaks, 3), ["left"] = Math.Round(s.GarrisonLeft, 1),
                    ["open"] = day == DayOfWeek.Saturday ? Math.Round(Bracket.Open(members[a], members[d], day, steep), 3) : null,
                };
            }).ToList()).ToList();
            days.Add(new()
            {
                ["day"] = day.ToString(), ["openPvp"] = day == DayOfWeek.Saturday, ["grid"] = grid,
                ["attackers"] = attackers.Select(a => Summary(a, day)).ToList(), ["defenders"] = defenders.Select(d => Summary(d, day)).ToList(),
            });
        }
        return new() { ["steep"] = steep, ["slots"] = slots, ["eventHour"] = Bracket.EventHour, ["since"] = since.ToString("yyyy-MM-dd"), ["seasonStart"] = start?.ToString("yyyy-MM-dd"), ["events"] = new Dictionary<string, int> { ["Wednesday"] = nWed, ["Saturday"] = nSat }, ["days"] = days };
    }
}
