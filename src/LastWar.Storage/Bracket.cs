namespace LastWar.Storage;

/// <summary>
/// Season bracket war game: 10 attacking alliances against 10 defending ones at the season event times
/// (Henry 2026-12-14: events Wednesday and Saturday 12:00 server time = UTC).
///
/// Each player counts by estimated hero power. Who turns up = their event presence for that weekday:
/// the share of past events (same weekday, EventWeeks back) with a login that moved power or kills, a donation or a chat in the
/// event hour (the hour either side counts half), from the season start (BracketStore.Members). In the siege only,
/// defenders who are not on can still have a squad in the building from before (their general recency); the
/// headline Attack counts every player by attendance alone.
///
///  - Wednesday: building fights only (no base attacks). Siege.Run: the defending alliance garrisons its
///    building, attackers come in waves; "breaks" = chance the garrison is cleared.
///  - Saturday: open PvP. The same siege, plus an open-fight chance on everyone who turns up.
///
/// Big players: the headline Attack chance and the open fight raise each player's strength to the power Steep
/// (2 = Lanchester's square law: one player twice as strong is worth four) before adding up, so one huge player
/// moves the result far more than his share of the total; the page can turn Steep up. The siege (Siege.Run) is
/// shown as a second number: it caps a march at five garrison squads, so there a big player's surplus is lost.
/// </summary>
public static class Bracket
{
    public static readonly DayOfWeek[] EventDays = [DayOfWeek.Wednesday, DayOfWeek.Saturday];
    public const int EventHour = 12;
    /// <summary>Weeks of history for presence: 8 weeks = 8 events per weekday.</summary>
    public const int EventWeeks = 8;

    /// <summary>Hero = estimated hero power. Recency = 1 / 0.75 / 0.35 / 0.1 (seen within a day / 3 / 7 / older).
    /// Wed / Sat = event presence 0..1 on that weekday.</summary>
    public sealed record Player(double Hero, double Recency, double Wed, double Sat);

    public static double On(Player p, DayOfWeek day) => day == DayOfWeek.Saturday ? p.Sat : p.Wed;

    public static Siege.Result Siege(IReadOnlyList<Player> attackers, IReadOnlyList<Player> defenders, DayOfWeek day, int slots, int sims = 200) =>
        LastWar.Storage.Siege.Run(
            attackers.Select(p => new Siege.Member(p.Hero, 0, On(p, day))).ToList(),
            defenders.Select(p => new Siege.Member(p.Hero, p.Recency, On(p, day))).ToList(),
            slots, sims);

    /// <summary>Open fight: sum over everyone of presence x (hero / 100M)^steep each side; chance = a^2 / (a^2 + b^2) on those
    /// sums would double-count the square law, so it is a / (a + b).</summary>
    public static double Open(IReadOnlyList<Player> a, IReadOnlyList<Player> b, DayOfWeek day, double steep)
    {
        double S(IReadOnlyList<Player> xs) => xs.Sum(p => On(p, day) * Math.Pow(p.Hero / 1e8, steep));
        var x = S(a); var y = S(b);
        return x + y > 0 ? x / (x + y) : 0.5;
    }

    /// <summary>
    /// The headline attack chance - the War game's attack rule with event attendance: each player counts as
    /// presence x (hero / 100M)^steep, so one big player outweighs several small ones (steep 2 = square law: twice as
    /// strong is worth four). Attacker's 10 strongest (the rallies) against the defender's 20 strongest at half
    /// weight (a deeper garrison); chance = 1 / (1 + (defence / attack)^2), as Insights.Matchup.
    /// </summary>
    public static double Attack(IReadOnlyList<Player> attackers, IReadOnlyList<Player> defenders, DayOfWeek day, double steep)
    {
        double Sq(IReadOnlyList<Player> xs, int n) => xs.Select(p => On(p, day) * Math.Pow(p.Hero / 1e8, steep)).OrderDescending().Take(n).Sum();
        var a = Sq(attackers, 10); var d = Sq(defenders, 20) / 2;
        return a <= 0 || d <= 0 ? (a > d ? 1 : a < d ? 0 : 0.5) : 1 / (1 + Math.Pow(d / a, 2));
    }

    /// <summary>Expected hero power of the strongest N who turn up (the rally / garrison core).</summary>
    public static double CoreOn(IReadOnlyList<Player> xs, DayOfWeek day, int n) =>
        xs.Select(p => p.Hero * On(p, day)).OrderDescending().Take(n).Sum();
}
