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
    /// Automation API (/api/v1): one alliance's current members from each player's newest profile, with the alliance
    /// rank (R1-R5) from the newest roster read when there is one. hero = the real value from the newest top-200 hero
    /// board (type 13) of the player's server when they are on it (heroSource "board"), else the estimate
    /// ("estimate"); lastActive = last login, donation or chat we saw; profiledAt = when the numbers were read.
    /// </summary>
    public List<Dictionary<string, object?>> ApiMembers(string allianceId)
    {
        new LastWar.Storage.ServerRegistry(path).EnsureSchema();
        return Query($"""
            {MembersWithBoard}
            SELECT pl.uid, pl.name, pl.tag, pl.server, COALESCE(bd.value, pl.hero, 0) AS hero,
                   CASE WHEN bd.value IS NOT NULL THEN 'board' ELSE 'estimate' END AS "heroSource",
                   COALESCE(pl.power, 0) AS power,
                   COALESCE(pl.troops, 0) AS troops, COALESCE(pl.kills, 0) AS kills, pl.level,
                   r.rank AS "allianceRank", pa.last_active_at AS "lastActive", pl.profiled_at AS "profiledAt"
            FROM m0 pl
            LEFT JOIN board bd ON bd.uid = pl.uid
            LEFT JOIN player_activity pa ON pa.uid = pl.uid
            LEFT JOIN LATERAL (SELECT m.rank FROM alliance_member_sample m WHERE m.uid = pl.uid AND m.alliance_id = pl.alliance_id
                               ORDER BY m.taken_at DESC LIMIT 1) r ON TRUE
            ORDER BY pl.power DESC NULLS LAST;
            """, ("@a", allianceId));
    }

    /// <summary>Alliances whose current tag is <paramref name="tag"/> (case ignored), optionally on one server.</summary>
    public List<Dictionary<string, object?>> AlliancesByTag(string tag, int? server) => Query("""
        SELECT alliance_id AS "allianceId", MAX(tag) AS tag, mode() WITHIN GROUP (ORDER BY server) AS server, COUNT(*) AS members
        FROM player_latest WHERE alliance_id <> '' AND lower(tag) = lower(@t) AND profiled_at IS NOT NULL
        GROUP BY alliance_id HAVING @s = 0 OR mode() WITHIN GROUP (ORDER BY server) = @s ORDER BY COUNT(*) DESC;
        """, ("@t", tag), ("@s", (long)(server ?? 0)));

    /// <summary>
    /// CTEs m0 = current members of alliance @a (newest profile), board = each one's value on the newest top-200 hero
    /// board (type 13) of their server, when they are on it. Shared by the API and Alliance Tools.
    /// </summary>
    const string MembersWithBoard = """
        WITH m0 AS (SELECT * FROM player_latest WHERE alliance_id = @a AND profiled_at IS NOT NULL),
        bm AS (SELECT server_id, MAX(taken_at) AS t FROM board_sample
               WHERE board_type = 13 AND server_id IN (SELECT DISTINCT server FROM m0) GROUP BY server_id),
        board AS (SELECT DISTINCT ON (b.uid) b.uid, b.value FROM board_sample b JOIN bm ON bm.server_id = b.server_id AND bm.t = b.taken_at
                  WHERE b.board_type = 13 AND b.uid IN (SELECT uid FROM m0) ORDER BY b.uid, b.value DESC)
        """;

    /// <summary>Current members of one alliance for Alliance Tools; hero = board value when on it, else the estimate.</summary>
    public List<Dictionary<string, object?>> Roster(string allianceId) => Query($"""
        {MembersWithBoard}
        SELECT pl.uid, pl.name, pl.server, COALESCE(bd.value, pl.hero, 0) AS hero,
               CASE WHEN bd.value IS NOT NULL THEN 'board' ELSE 'estimate' END AS "heroSource",
               COALESCE(pl.power, 0) AS power, pl.level, pa.last_active_at AS "lastActive"
        FROM m0 pl LEFT JOIN board bd ON bd.uid = pl.uid LEFT JOIN player_activity pa ON pa.uid = pl.uid
        ORDER BY COALESCE(bd.value, pl.hero) DESC NULLS LAST;
        """, ("@a", allianceId));
    /// <summary>
    /// Every current member of the given alliances with hero power, recency and war-time attendance: the share of
    /// past war days (Wednesday and Saturday, pooled - Henry 2026-12-14) with a sign of play in the 12:00 or 13:00 hour
    /// (preparation 12:00, war 12:30-13:10). Measured from the season start when known (pre-season 12:00 habits are a
    /// poor guide: hosted 2026-12-14, top-30s 39% at real S3 events v 56% before, correlation 0.35), at most
    /// EventWeeks back. War days with no profile reading in those hours (collector down) are left out.
    /// </summary>
    public (Dictionary<string, List<Bracket.Player>> Players, int Events, DateTime Since) Members(IReadOnlyCollection<string> allianceIds, DateTime? seasonStart)
    {
        var ids = allianceIds.Distinct().ToArray();
        var now = DateTime.UtcNow;
        var since = new[] { now.Date.AddDays(-7 * Bracket.EventWeeks), (seasonStart ?? DateTime.MinValue).Date }.Max();
        var sampled = Query("""
            SELECT DISTINCT (taken_at::timestamptz AT TIME ZONE 'UTC')::date AS d FROM profile_reading
            WHERE taken_at >= @s AND EXTRACT(hour FROM (taken_at::timestamptz AT TIME ZONE 'UTC')) BETWEEN @h AND @h + 1;
            """, ("@s", new DateTimeOffset(since, TimeSpan.Zero).ToString("O")), ("@h", (double)Bracket.EventHour))
            .Select(r => r["d"] is DateOnly d ? d.ToDateTime(TimeOnly.MinValue) : Convert.ToDateTime(r["d"]).Date).ToHashSet();
        var days = Enumerable.Range(0, (now.Date - since).Days + 1).Select(i => now.Date.AddDays(-i))
            .Where(x => x.DayOfWeek is DayOfWeek.Wednesday or DayOfWeek.Saturday && x.AddHours(Bracket.EventHour + 2) <= now && sampled.Contains(x))
            .ToList();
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
            ev AS (SELECT uid, LEAST(1.0, COUNT(DISTINCT at::date) / @n) AS p FROM m
                   WHERE EXTRACT(hour FROM at) BETWEEN @h AND @h + 1 AND at::date = ANY(@days) GROUP BY uid)
            SELECT g.alliance_id AS a, g.hero,
                   CASE WHEN pa.last_active_at >= {Db.AgoIso("1 day")} THEN 1 WHEN pa.last_active_at >= {Db.AgoIso("3 days")} THEN 0.75
                        WHEN pa.last_active_at >= {Db.AgoIso("7 days")} THEN 0.35 ELSE 0.1 END AS w,
                   COALESCE(ev.p, 0) AS p
            FROM g LEFT JOIN player_activity pa ON pa.uid = g.uid LEFT JOIN ev ON ev.uid = g.uid;
            """, ("@ids", ids), ("@since", sinceIso), ("@since0", new DateTimeOffset(since.AddDays(-7), TimeSpan.Zero).ToString("O")),
            ("@h", (double)Bracket.EventHour), ("@n", (double)Math.Max(1, days.Count)), ("@days", days.Select(DateOnly.FromDateTime).ToArray()));
        var res = ids.ToDictionary(i => i, _ => new List<Bracket.Player>());
        foreach (var r in rows)
            res[(string)r["a"]!].Add(new(Convert.ToDouble(r["hero"]), Convert.ToDouble(r["w"]), Convert.ToDouble(r["p"])));
        return (res, days.Count, since);
    }

    /// <summary>
    /// The war game: every attacker against every defender at war time (attack chance + siege break chance), the
    /// suggested one-target-each split (Bracket.Assign on the attack chances), and per alliance: members, expected
    /// on, top-1 / top-5 / top-30 hero power that turns up.
    /// </summary>
    public Dictionary<string, object?> Wargame(IReadOnlyList<string> attackers, IReadOnlyList<string> defenders, double steep, int slots, long? cfg = null, string? prefer = null, double slack = 0.05)
    {
        steep = Math.Clamp(steep, 1, 4);
        slots = Math.Clamp(slots, 5, 100);
        // Season start of the bracket's group (lw_season start_time "yyyy/MM/dd HH:mm:ss"), if one is picked.
        DateTime? start = null;
        if (cfg is long g && Query("SELECT start_time AS s FROM game_season WHERE id = @c;", ("@c", g)).FirstOrDefault()?["s"] is string st
            && DateTime.TryParse(st.Replace('/', '-'), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var sd)
            && sd <= DateTime.UtcNow) start = sd;
        var (members, events, since) = Members([.. attackers, .. defenders], start);
        object Summary(string id)
        {
            var ms = members[id];
            return new Dictionary<string, object?>
            {
                ["id"] = id, ["members"] = ms.Count, ["on"] = Math.Round(ms.Sum(p => p.On), 1),
                ["top1"] = (long)ms.Select(p => p.Hero).DefaultIfEmpty(0).Max(),
                // The strongest player's own attendance at wars (top1On = top1 x this would read as a weaker player).
                ["top1Attend"] = ms.Count == 0 ? 0 : Math.Round(ms.MaxBy(p => p.Hero)!.On, 2),
                ["top1On"] = (long)Bracket.CoreOn(ms, 1), ["top5On"] = (long)Bracket.CoreOn(ms, 5), ["top30On"] = (long)Bracket.CoreOn(ms, 30),
            };
        }
        var chance = new double[attackers.Count, defenders.Count];
        var grid = attackers.Select((a, i) => defenders.Select((d, j) =>
        {
            var s = Bracket.Siege(members[a], members[d], slots);
            chance[i, j] = Bracket.Attack(members[a], members[d], steep);
            return new Dictionary<string, object?>
            {
                ["attack"] = Math.Round(chance[i, j], 3), ["breaks"] = Math.Round(s.Breaks, 3), ["left"] = Math.Round(s.GarrisonLeft, 1),
            };
        }).ToList()).ToList();
        var pick = Bracket.Assign(chance, prefer is null ? -1 : attackers.ToList().IndexOf(prefer), slack);
        return new()
        {
            ["steep"] = steep, ["slots"] = slots, ["eventHour"] = Bracket.EventHour, ["since"] = since.ToString("yyyy-MM-dd"),
            ["seasonStart"] = start?.ToString("yyyy-MM-dd"), ["events"] = events, ["grid"] = grid,
            ["assign"] = pick.Select((j, i) => new Dictionary<string, object?> { ["attacker"] = attackers[i], ["defender"] = defenders[j], ["attack"] = Math.Round(chance[i, j], 3) }).ToList(),
            ["attackers"] = attackers.Select(Summary).ToList(), ["defenders"] = defenders.Select(Summary).ToList(),
        };
    }
}