using LastWar.Storage;

namespace LastWar.Tests;

public class BracketTests
{
    static List<Bracket.Player> Side(params double[] heroes) => [.. heroes.Select(h => new Bracket.Player(h, 1, 1))];

    // Same total hero power: one huge player plus small ones beats an even spread in the headline attack chance
    // (strength counts squared). The siege does the opposite - its five-squads-per-march cap throws a big player's
    // surplus away - which is why it is only the second number on the page.
    [Fact]
    public void OneHugePlayerOutweighsTheSameTotalSpreadEvenly()
    {
        var defenders = Side(Enumerable.Repeat(90e6, 15).ToArray());
        var even = Side(Enumerable.Repeat(100e6, 10).ToArray());
        var whale = Side([.. new[] { 460e6 }, .. Enumerable.Repeat(60e6, 9)]);
        var e = Bracket.Attack(even, defenders, 2);
        var w = Bracket.Attack(whale, defenders, 2);
        Assert.InRange(e, 0.70, 0.76);
        Assert.InRange(w, 0.92, 0.96);
        Assert.True(Bracket.Attack(whale, defenders, 3) > w);   // a higher big-player weight helps the whale more
        Assert.True(Bracket.Siege(whale, defenders, 100, 400).Breaks < Bracket.Siege(even, defenders, 100, 400).Breaks);
    }

    // Nobody turns up at war time: the attack cannot win or break anything.
    [Fact]
    public void AttackersWhoNeverTurnUpLose()
    {
        var absent = Enumerable.Repeat(new Bracket.Player(150e6, 1, 0), 10).ToList();
        var defenders = Side(Enumerable.Repeat(80e6, 10).ToArray());
        Assert.Equal(0, Bracket.Siege(absent, defenders, 100).Breaks);
        Assert.Equal(0, Bracket.Attack(absent, defenders, 2));
    }

    // Everyone gets their own target; the weakest match-up is made as strong as possible, then total wins.
    // Greedy "each takes their best" would send A and B both to X (A: 0.9, B: 0.8) and leave B or A weak.
    [Fact]
    public void SplitIsFairFirstThenBest()
    {
        var p = new double[,]
        {
            // X     Y     Z
            { 0.90, 0.85, 0.20 },   // A
            { 0.80, 0.30, 0.25 },   // B
            { 0.95, 0.60, 0.70 },   // C
        };
        var a = Bracket.Assign(p);
        Assert.Equal(3, a.Distinct().Count());              // one target each
        Assert.Equal(new[] { 1, 0, 2 }, a);                 // A->Y, B->X, C->Z: weakest 0.70, total 2.35
        // More attackers than defenders: each defender takes at most ceil(4/2) = 2.
        var q = new double[,] { { 0.9, 0.1 }, { 0.9, 0.2 }, { 0.9, 0.3 }, { 0.9, 0.4 } };
        var b = Bracket.Assign(q);
        Assert.Equal(2, b.Count(x => x == 0));
        Assert.Equal(2, b.Count(x => x == 1));
        Assert.Equal(new[] { 0, 0, 1, 1 }, b);              // Y goes to the two who do best there (0.3, 0.4)
    }

    // Preferring one attacker gets it a better target while the weakest match-up stays within the slack of fair.
    [Fact]
    public void PreferenceNudgesOneAllianceWithinTheSlack()
    {
        var p = new double[,]
        {
            // X     Y
            { 0.70, 0.95 },   // A - fair split gives A only X (0.70) so that B is not left on 0.60
            { 0.66, 0.60 },   // B
        };
        Assert.Equal(new[] { 1, 0 }, Bracket.Assign(p));           // fair: A->Y, B->X, weakest 0.66
        var q = new double[,] { { 0.98, 0.90 }, { 0.80, 0.77 } };
        Assert.Equal(new[] { 1, 0 }, Bracket.Assign(q));            // fair: A->Y 0.90, B->X 0.80 (weakest 0.80 v 0.77)
        Assert.Equal(new[] { 0, 1 }, Bracket.Assign(q, 0, 0.05));   // prefer A: A->X 0.98, B->Y 0.77 - weakest drops 3 points
        Assert.Equal(new[] { 1, 0 }, Bracket.Assign(q, 0, 0.02));   // a 2-point slack is not enough: stays fair
    }
}