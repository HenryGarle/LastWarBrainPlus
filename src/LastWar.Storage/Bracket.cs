namespace LastWar.Storage;

/// <summary>
/// Season bracket war game: up to 10 attacking alliances against up to 10 defending ones at the season war
/// (Spice War, Wednesday and Saturday: preparation 12:00, war 12:30 for 20-40 min, server time = UTC). Henry
/// 2026-12-14: treat both days the same (Wednesday base attacks need missile mud + teleports, Saturday people shield).
///
/// Each player counts by estimated hero power. Who turns up = their attendance: the share of past war days with a
/// login that moved power or kills, a donation or a chat in the 12:00 or 13:00 hour (BracketStore.Members).
///
/// Headline = Attack: each player counts as attendance x (hero / 100M)^steep, so one big player outweighs several
/// small ones (steep 2 = square law: twice as strong is worth four). Second = the Siege.Run break chance, which caps a
/// march at five garrison squads (cpt-hedge guide; Henry thinks 5) - there a big player's surplus is lost.
///
/// Assign = the suggested split: one target per attacker, chosen to make the weakest match-up as good as possible,
/// then the total expected wins as large as possible.
/// </summary>
public static class Bracket
{
    public const int EventHour = 12;   // war 12:30-13:10: hours 12 and 13 count
    /// <summary>Weeks of history at most (the season start cuts it shorter).</summary>
    public const int EventWeeks = 8;

    /// <summary>Hero = estimated hero power. Recency = 1 / 0.75 / 0.35 / 0.1 (seen within a day / 3 / 7 / older).
    /// On = attendance at war time, 0..1.</summary>
    public sealed record Player(double Hero, double Recency, double On);

    public static Siege.Result Siege(IReadOnlyList<Player> attackers, IReadOnlyList<Player> defenders, int slots, int sims = 200) =>
        LastWar.Storage.Siege.Run(
            attackers.Select(p => new Siege.Member(p.Hero, 0, p.On)).ToList(),
            defenders.Select(p => new Siege.Member(p.Hero, p.Recency, p.On)).ToList(),
            slots, sims);

    /// <summary>
    /// The headline attack chance - the War game's attack rule with attendance: attacker's 10 strongest (the rallies)
    /// against the defender's 20 strongest at half weight (a deeper garrison); chance = 1 / (1 + (defence / attack)^2).
    /// </summary>
    public static double Attack(IReadOnlyList<Player> attackers, IReadOnlyList<Player> defenders, double steep)
    {
        double Sq(IReadOnlyList<Player> xs, int n) => xs.Select(p => p.On * Math.Pow(p.Hero / 1e8, steep)).OrderDescending().Take(n).Sum();
        var a = Sq(attackers, 10); var d = Sq(defenders, 20) / 2;
        return a <= 0 || d <= 0 ? (a > d ? 1 : a < d ? 0 : 0.5) : 1 / (1 + Math.Pow(d / a, 2));
    }

    /// <summary>Expected hero power of the strongest N who turn up (the rally / garrison core).</summary>
    public static double CoreOn(IReadOnlyList<Player> xs, int n) => xs.Select(p => p.Hero * p.On).OrderDescending().Take(n).Sum();

    /// <summary>
    /// One target per attacker (p[i, j] = attacker i's chance against defender j). Each defender takes at most
    /// ceil(attackers / defenders) attackers, so with 10 v 10 everyone faces exactly one. Fair first: the weakest
    /// match-up is made as strong as possible (bottleneck); among those splits, the expected number of wins is the
    /// largest (Hungarian method). Returns the defender index for each attacker.
    /// prefer >= 0: that attacker's chance counts four times in the total, and the weakest match-up may drop by up to
    /// slack below the fair best - a nudge towards a better target for one alliance that stays close to fair.
    /// </summary>
    public static int[] Assign(double[,] p, int prefer = -1, double slack = 0.05)
    {
        int n = p.GetLength(0), m = p.GetLength(1);
        if (n == 0 || m == 0) return [];
        var cap = (n + m - 1) / m;
        var cols = m * cap;   // each defender repeated cap times
        double P(int i, int c) => p[i, c % m];
        // Bottleneck: the largest threshold t that still lets every attacker have a column with chance >= t.
        var values = Enumerable.Range(0, n).SelectMany(i => Enumerable.Range(0, m).Select(j => p[i, j])).Distinct().Order().ToArray();
        int lo = 0, hi = values.Length - 1;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (Matches(n, cols, (i, c) => P(i, c) >= values[mid])) lo = mid; else hi = mid - 1;
        }
        var t = values[lo];
        if (prefer >= 0 && prefer < n) t -= Math.Clamp(slack, 0, 0.2);
        // Hungarian on cost = -chance, forbidding cells under t.
        var cost = new double[n, cols];
        for (var i = 0; i < n; i++) for (var c = 0; c < cols; c++) cost[i, c] = P(i, c) >= t ? -P(i, c) * (i == prefer ? 4 : 1) : 1e6;
        return Hungarian(cost).Select(c => c % m).ToArray();
    }

    /// <summary>Can every row get its own column, using only allowed cells? (Kuhn's augmenting paths.)</summary>
    static bool Matches(int n, int cols, Func<int, int, bool> ok)
    {
        var owner = Enumerable.Repeat(-1, cols).ToArray();
        bool Try(int i, bool[] seen)
        {
            for (var c = 0; c < cols; c++)
                if (ok(i, c) && !seen[c])
                {
                    seen[c] = true;
                    if (owner[c] < 0 || Try(owner[c], seen)) { owner[c] = i; return true; }
                }
            return false;
        }
        for (var i = 0; i < n; i++) if (!Try(i, new bool[cols])) return false;
        return true;
    }

    /// <summary>Minimum-cost assignment of n rows to distinct columns (n &lt;= columns). Classic potentials method.</summary>
    static int[] Hungarian(double[,] a)
    {
        int n = a.GetLength(0), m = a.GetLength(1);
        var u = new double[n + 1]; var v = new double[m + 1];
        var match = new int[m + 1]; var way = new int[m + 1];
        for (var i = 1; i <= n; i++)
        {
            match[0] = i;
            var j0 = 0;
            var minv = Enumerable.Repeat(double.MaxValue, m + 1).ToArray();
            var used = new bool[m + 1];
            do
            {
                used[j0] = true;
                int i0 = match[j0], j1 = 0;
                var delta = double.MaxValue;
                for (var j = 1; j <= m; j++)
                {
                    if (used[j]) continue;
                    var cur = a[i0 - 1, j - 1] - u[i0] - v[j];
                    if (cur < minv[j]) { minv[j] = cur; way[j] = j0; }
                    if (minv[j] < delta) { delta = minv[j]; j1 = j; }
                }
                for (var j = 0; j <= m; j++)
                    if (used[j]) { u[match[j]] += delta; v[j] -= delta; } else minv[j] -= delta;
                j0 = j1;
            } while (match[j0] != 0);
            do { var j1 = way[j0]; match[j0] = match[j1]; j0 = j1; } while (j0 != 0);
        }
        var res = new int[n];
        for (var j = 1; j <= m; j++) if (match[j] > 0) res[match[j] - 1] = j - 1;
        return res;
    }
}
