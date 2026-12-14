using LastWar.Storage;

namespace LastWar.Tests;

public class BracketTests
{
    static List<Bracket.Player> Side(params double[] heroes) => [.. heroes.Select(h => new Bracket.Player(h, 1, 1, 1))];

    // Same total hero power: one huge player plus small ones beats an even spread in the headline attack chance and
    // the open fight (strength counts squared). The siege does the opposite - its five-squads-per-march cap throws a
    // big player's surplus away - which is why it is only the second number on the page.
    [Fact]
    public void OneHugePlayerOutweighsTheSameTotalSpreadEvenly()
    {
        var defenders = Side(Enumerable.Repeat(90e6, 15).ToArray());
        var even = Side(Enumerable.Repeat(100e6, 10).ToArray());
        var whale = Side([.. new[] { 460e6 }, .. Enumerable.Repeat(60e6, 9)]);
        var e = Bracket.Attack(even, defenders, DayOfWeek.Wednesday, 2);
        var w = Bracket.Attack(whale, defenders, DayOfWeek.Wednesday, 2);
        Assert.InRange(e, 0.70, 0.76);
        Assert.InRange(w, 0.92, 0.96);
        Assert.True(Bracket.Attack(whale, defenders, DayOfWeek.Wednesday, 3) > w);   // a higher big-player weight helps the whale more
        Assert.True(Bracket.Open(whale, defenders, DayOfWeek.Saturday, 2) > Bracket.Open(even, defenders, DayOfWeek.Saturday, 2));
        Assert.True(Bracket.Siege(whale, defenders, DayOfWeek.Wednesday, 100, 400).Breaks < Bracket.Siege(even, defenders, DayOfWeek.Wednesday, 100, 400).Breaks);
    }

    // Nobody turns up on that weekday: the attack cannot break anything and the open fight is lost.
    [Fact]
    public void AttackersWhoNeverTurnUpLose()
    {
        var absent = Enumerable.Repeat(new Bracket.Player(150e6, 1, 0, 1), 10).ToList();
        var defenders = Side(Enumerable.Repeat(80e6, 10).ToArray());
        Assert.Equal(0, Bracket.Siege(absent, defenders, DayOfWeek.Wednesday, 100).Breaks);
        Assert.Equal(0, Bracket.Attack(absent, defenders, DayOfWeek.Wednesday, 2));
        Assert.True(Bracket.Open(absent, defenders, DayOfWeek.Saturday, 2) > 0.5);   // they do turn up on Saturdays
        Assert.Equal(0, Bracket.Open(absent, defenders, DayOfWeek.Wednesday, 2));
    }
}
