using EqLog.Core.Parsing;
using EqLog.Core.Tracking;

namespace EqLog.Core.Tests;

public class EngineTests
{
    private static readonly DateTime T0 = new(2026, 10, 21, 18, 0, 0);

    private static string L(int seconds, string msg)
    {
        return $"[{T0.AddSeconds(seconds):ddd MMM dd HH:mm:ss yyyy}] {msg}";
    }

    [Fact]
    public void Snapshots_ReuseUnchangedProjectionsButAdvanceTimersAndHealingWindow()
    {
        var durations = new SpellDurationStore();
        durations.SetOverride("Allure X", 60);
        var engine = new LogEngine(durations) { CharacterName = "Quethrosar" };
        engine.ProcessLines([
            L(0, "Guardian Golem hits YOU for 10 points of damage."),
            L(1, "You slash Guardian Golem for 100 points of damage."),
            L(2, "You begin casting Allure X."),
            L(3, "heart harpie has been charmed."),
            L(4, "You healed Quethrosar for 20 hit points by Life Leech."),
            L(5, "--You have looted a Gnoll Fang from a gnoll's corpse.--"),
            L(6, "You have become better at Forage! (100)"),
        ]);
        var first = engine.Snapshot(T0.AddSeconds(10));
        var next = engine.Snapshot(T0.AddSeconds(11));

        Assert.Same(first.DamageTaken, next.DamageTaken);
        Assert.Same(first.Loot, next.Loot);
        Assert.Same(first.Forage, next.Forage);
        Assert.Same(first.Spells, next.Spells);
        Assert.Same(first.CurrentFight, next.CurrentFight);
        Assert.True(Assert.Single(next.Timers).RemainingSeconds < Assert.Single(first.Timers).RemainingSeconds);
        Assert.True(first.Heals.OutgoingRecentHps > 0);

        var expired = engine.Snapshot(T0.AddSeconds(40));
        Assert.False(Assert.IsType<FightSnapshot>(expired.CurrentFight).IsActive);
        Assert.True(Assert.IsType<FightSnapshot>(first.CurrentFight).IsActive);
        Assert.Equal(0, expired.Heals.OutgoingRecentHps);

        engine.ProcessLines([L(41, "You begin casting Malise X."),
            L(42, "--You have looted a Gnoll Fang from a gnoll's corpse.--"),
            L(43, "You have become better at Forage! (101)"),
            L(44, "Guardian Golem hits YOU for 20 points of damage.")]);
        var changed = engine.Snapshot(T0.AddSeconds(45));
        Assert.NotSame(first.Spells, changed.Spells);
        Assert.NotSame(first.Loot, changed.Loot);
        Assert.NotSame(first.Forage, changed.Forage);
        Assert.NotSame(first.DamageTaken, changed.DamageTaken);
        Assert.Equal(1, first.Loot.ItemsLooted);
        Assert.Equal(2, changed.Loot.ItemsLooted);
        Assert.Equal(101, changed.Forage.Skill);
    }

    [Fact]
    public void Snapshots_CacheRespectsRowLimitsAndSessionReset()
    {
        var engine = new LogEngine();
        engine.ProcessLines([L(0, "You begin casting Allure X."),
            L(1, "You begin casting Malise X.")]);
        var single = engine.Snapshot(T0.AddSeconds(2), topRows: 1);
        var both = engine.Snapshot(T0.AddSeconds(2), topRows: 2);
        Assert.Single(single.Spells.Spells);
        Assert.Equal(2, both.Spells.Spells.Count);
        engine.ResetSession();
        var reset = engine.Snapshot(T0.AddSeconds(3), topRows: 2);
        Assert.Empty(reset.Spells.Spells);
        Assert.NotSame(both.Spells, reset.Spells);
        Assert.NotSame(both.Loot, reset.Loot);
        Assert.NotSame(both.Forage, reset.Forage);
        Assert.NotSame(both.DamageTaken, reset.DamageTaken);
    }

    [Fact]
    public void FightSnapshotIncludesLoggedIncomingDamageForYouPetAndGroupMember()
    {
        var engine = new LogEngine { CharacterName = "Quethrosar" };
        engine.ProcessLines([
            L(0, "Guardian Golem hits YOU for 10 points of damage."),
            L(1, "You slash Guardian Golem for 100 points of damage."),
            L(2, "Guardian Golem hits Fluffy for 20 points of damage."),
            L(3, "Guardian Golem hits Gibarn for 30 points of damage."),
            L(4, "Fluffy hits Guardian Golem for 50 points of damage."),
            L(5, "You have slain Guardian Golem!"),
        ]);

        var fight = Assert.IsType<FightSnapshot>(engine.Snapshot(T0.AddSeconds(6)).CurrentFight);
        Assert.Equal(new[] { Names.You, "Fluffy", "Gibarn" }, fight.IncomingDamageEvents.Select(e => e.Target));
        Assert.Equal(60, fight.IncomingDamageEvents.Sum(e => e.Amount));
        Assert.Equal(150, fight.Total);
        Assert.Equal(T0.AddSeconds(1), fight.Start);
        Assert.Equal(5, fight.DurationSeconds);
    }

    [Fact]
    public void BuildsFightWithPerAttackerDps()
    {
        var engine = new LogEngine { CharacterName = "Quethrosar" };
        engine.ProcessLines([
            L(0, "You slash Guardian Golem for 100 points of damage."),
            L(4, "Gibarn slashes Guardian Golem for 50 points of damage."),
            L(9, "You hit Guardian Golem for 850 points of fire damage by Conflagration X."),
            L(9, "You have slain Guardian Golem!"),
        ]);

        var snap = engine.Snapshot(T0.AddSeconds(10));
        var fight = Assert.IsType<FightSnapshot>(snap.CurrentFight);
        Assert.Equal("Guardian Golem", fight.Target);
        Assert.True(fight.Killed);
        Assert.Equal(1000, fight.Total);
        Assert.Equal(10, fight.DurationSeconds);
        Assert.Equal(95, fight.You!.Dps);
        Assert.Equal(1, snap.Session.YourKills);
    }

    [Fact]
    public void LearnsDurationFromWearOffAndTimesNextCast()
    {
        var store = new SpellDurationStore();
        var engine = new LogEngine(store);
        engine.ProcessLines([
            L(0, "You begin casting Allure X."),
            L(2, "heart harpie has been charmed."),
            L(122, "Your Allure X spell has worn off of heart harpie."),
            L(130, "You begin casting Allure X."),
            L(132, "heart harpie has been charmed."),
        ]);

        // Measured from the charm landing (t=2) to wearing off (t=122).
        Assert.Equal(120, store.GetDuration("Allure X"));
        var timer = Assert.Single(engine.Snapshot(T0.AddSeconds(140)).Timers);
        Assert.True(timer.IsCharm);
        Assert.Equal("Heart harpie", timer.Target);
        Assert.Equal(TimerState.Running, timer.State);
        Assert.Equal(112, timer.RemainingSeconds!.Value, 3);
    }

    [Fact]
    public void CharmTimerSurvivesYourKillOfSameNamedMobButEndsWhenPetDies()
    {
        var store = new SpellDurationStore();
        store.SetOverride("Boltran's Agacerie X", 400);
        var engine = new LogEngine(store);
        engine.ProcessLines([
            L(0, "You begin casting Boltran's Agacerie X."),
            L(1, "a Reanimated Berserker has been charmed."),
            L(12, "You have slain a Reanimated Berserker!"),
        ]);

        var timer = Assert.Single(engine.Snapshot(T0.AddSeconds(13)).Timers);
        Assert.True(timer.IsCharm);
        Assert.Equal(TimerState.Running, timer.State);

        engine.ProcessLines([L(20, "a Reanimated Berserker has been slain by a Di`Zok Cryptmaster!")]);
        Assert.Empty(engine.Snapshot(T0.AddSeconds(21)).Timers);
    }

    [Fact]
    public void BindsDotTimerToTargetFromTickAndClearsOnKill()
    {
        var store = new SpellDurationStore();
        store.SetOverride("Ignite Blood IX", 60);
        var engine = new LogEngine(store);
        engine.ProcessLines([
            L(0, "You begin casting Ignite Blood IX."),
            L(3, "Guardian Golem has taken 300 damage from your Ignite Blood IX."),
        ]);

        var timer = Assert.Single(engine.Snapshot(T0.AddSeconds(10)).Timers);
        Assert.Equal("Guardian Golem", timer.Target);
        Assert.Equal(50, timer.RemainingSeconds!.Value, 3);

        engine.ProcessLines([L(12, "You have slain Guardian Golem!")]);
        Assert.Empty(engine.Snapshot(T0.AddSeconds(13)).Timers);
    }

    [Fact]
    public void OpeningDebuffsCastBeforeEngagingAreClearedOnKill()
    {
        var store = new SpellDurationStore();
        store.SetOverride("Tashania V", 660);
        store.SetOverride("Shiftless Deeds X", 150);
        var engine = new LogEngine(store);
        engine.ProcessLines([
            L(0, "You begin casting Tashania V."),
            L(2, "You begin casting Shiftless Deeds X."),
            L(4, "You begin casting Envenomed Bolt X."),
            L(5, "You hit a thunder spirit princess for 59 points of poison damage by Envenomed Bolt X."),
        ]);

        var timers = engine.Snapshot(T0.AddSeconds(6)).Timers;
        Assert.Equal(2, timers.Count);
        Assert.All(timers, t => Assert.Equal("A thunder spirit princess", t.Target));

        engine.ProcessLines([L(40, "You have slain a thunder spirit princess!")]);
        Assert.Empty(engine.Snapshot(T0.AddSeconds(43)).Timers);
    }

    [Fact]
    public void UntrackedSpellDoesNotShowTimerButStillLearns()
    {
        var store = new SpellDurationStore();
        store.SetOverride("Tashania V", 660);
        store.SetTracked("Tashania IV", false);
        var engine = new LogEngine(store);
        engine.ProcessLines([
            L(0, "You slash an azarack for 10 points of damage."),
            L(1, "You begin casting Tashania V."),
            L(20, "You begin casting Malise X."),
            L(80, "Your Malise X spell has worn off of an azarack."),
        ]);

        Assert.DoesNotContain(engine.Snapshot(T0.AddSeconds(25)).Timers, t => t.Spell.StartsWith("Tashania", StringComparison.Ordinal));

        store.SetTracked("Malise X", false);
        Assert.Empty(engine.Snapshot(T0.AddSeconds(81)).Timers);
        engine.ProcessLines([L(200, "Your Malise X spell has worn off of an azarack.")]);
        Assert.Empty(engine.Snapshot(T0.AddSeconds(201)).Timers);
        Assert.Contains(store.List(), d => d.Spell == "Malise X" && !d.Tracked && d.Samples > 0);
    }

    [Fact]
    public void InterruptedCastDoesNotStartTimer()
    {
        var store = new SpellDurationStore();
        store.SetOverride("Mesmerization X", 24);
        var engine = new LogEngine(store);
        engine.ProcessLines([
            L(0, "You slash an azarack for 10 points of damage."),
            L(1, "You begin casting Mesmerization X."),
            L(2, "Your Mesmerization X spell is interrupted."),
        ]);

        Assert.Empty(engine.Snapshot(T0.AddSeconds(30)).Timers);
    }

    [Theory]
    [InlineData("You have slain Guardian Golem!")]
    [InlineData("Guardian Golem has been slain by Gibarn!")]
    [InlineData("Guardian Golem died.")]
    public void KillClearsPendingTimerWithoutRecreatingIt(string death)
    {
        var store = new SpellDurationStore();
        store.SetOverride("Mesmerization X", 60);
        var engine = new LogEngine(store);
        engine.ProcessLines([
            L(0, "You slash Guardian Golem for 10 points of damage."),
            L(1, "You begin casting Mesmerization X."),
            L(3, death),
        ]);

        Assert.Empty(engine.Snapshot(T0.AddSeconds(4)).Timers);
        Assert.Empty(engine.Snapshot(T0.AddSeconds(20)).Timers);
    }

    [Fact]
    public void KillClearsAllVictimSpellsButPreservesOtherTargets()
    {
        var store = new SpellDurationStore();
        store.SetOverride("Mesmerization X", 60);
        store.SetOverride("Ignite Blood IX", 60);
        var engine = new LogEngine(store);
        engine.ProcessLines([
            L(0, "You begin casting Mesmerization X."),
            L(1, "Guardian Golem has been mesmerized."),
            L(2, "You begin casting Ignite Blood IX."),
            L(3, "Guardian Golem has taken 300 damage from your Ignite Blood IX."),
            L(4, "You begin casting Mesmerization X."),
            L(5, "an azarack has been mesmerized."),
            L(6, "Guardian Golem has been slain by Gibarn!"),
        ]);

        var timer = Assert.Single(engine.Snapshot(T0.AddSeconds(20)).Timers);
        Assert.Equal("An azarack", timer.Target);
        Assert.Equal(TimerState.Running, timer.State);
    }

    [Fact]
    public void CastAfterKillDoesNotGuessDeadTarget()
    {
        var store = new SpellDurationStore();
        store.SetOverride("Mesmerization X", 60);
        var engine = new LogEngine(store);
        engine.ProcessLines([
            L(0, "You slash Guardian Golem for 10 points of damage."),
            L(1, "You have slain Guardian Golem!"),
            L(2, "You begin casting Mesmerization X."),
        ]);

        var timer = Assert.Single(engine.Snapshot(T0.AddSeconds(20)).Timers);
        Assert.Equal("(target)", timer.Target);
        Assert.False(timer.TargetConfirmed);
    }

    [Fact]
    public void WornOffShowsThenDisappears()
    {
        var store = new SpellDurationStore();
        store.SetOverride("Mesmerization X", 24);
        var engine = new LogEngine(store);
        engine.ProcessLines([
            L(0, "You begin casting Mesmerization X."),
            L(1, "an azarack has been mesmerized."),
            L(5, "An azarack has been awakened by Quethrosar."),
        ]);

        Assert.Equal(TimerState.Broken, Assert.Single(engine.Snapshot(T0.AddSeconds(6)).Timers).State);
        Assert.Empty(engine.Snapshot(T0.AddSeconds(30)).Timers);
    }

    [Fact]
    public void DotOnYouWithoutCasterIsLabelledBySpell()
    {
        var engine = new LogEngine();
        engine.ProcessLines([L(0, "You have taken 345 damage from Envenomed Bolt.")]);
        var taken = engine.Snapshot(T0.AddSeconds(1)).DamageTaken;
        Assert.Equal("Envenomed Bolt (DoT)", Assert.Single(taken.EncounterByAttacker).Name);
        Assert.Equal("Envenomed Bolt (DoT)", Assert.Single(taken.SessionByAttacker).Name);
        Assert.Equal(345, taken.SessionTotal);
    }

    [Fact]
    public void LoginResetsSessionStats()
    {
        var engine = new LogEngine();
        engine.ProcessLines([
            L(0, "You have slain a rat!"),
            L(1, "You receive 5 platinum from the corpse."),
            L(100, "Welcome to EverQuest Legends!"),
            L(101, "You have entered Surefall Glade."),
        ]);

        var snap = engine.Snapshot(T0.AddSeconds(102));
        Assert.Equal(0, snap.Session.YourKills);
        Assert.Equal(0, snap.Loot.CoinFromCorpses.Copper);
        Assert.Equal("Surefall Glade", snap.Session.Zone);
    }

}
