using EqLog.Application.Sessions;
using EqLog.Core.Parsing;

namespace EqLog.Application.Tests;

public sealed class SpellDamageHistoryTests
{
    private static readonly DateTime Start = new(2026, 10, 21, 17, 7, 4);

    [Fact]
    public async Task EffectWindowsUseOwnDurationsFadesLogOrderAndUnknownEvidence()
    {
        var catalog = new Effects(
        [
            new("Amplification", "Your voice booms.", null),
            new("Rune of Twincast", "Your detrimental magic splits.", "Your rune fades."),
            new("Ambiguous I", "Shared message.", null),
            new("Ambiguous II", "Shared message.", null),
            new("Instant", "Instant effect.", null, false),
        ]);
        var history = new SpellDamageHistory(new Source(
        [
            At(0, "You hit a goblin for 10 points of fire damage by Fire."),
            At(0, "Your voice booms."),
            At(0, "Your detrimental magic splits."),
            At(0, "Shared message."),
            At(0, "Instant effect."),
            At(0, "You hit a goblin for 20 points of fire damage by Fire."),
            At(0, "Your rune fades."),
            At(0, "You hit a goblin for 30 points of fire damage by Fire."),
            At(6, "Rizlona's embers pulse through your body."),
            At(12, "You hit a goblin for 40 points of fire damage by Fire."),
            At(13, "You hit a goblin for 50 points of fire damage by Fire."),
            At(31, "You hit a goblin for 60 points of fire damage by Fire."),
            At(32, "Logging to restarted.txt"),
            At(33, "You hit a goblin for 70 points of fire damage by Fire."),
        ]), catalog);
        var data = await history.ReadAsync("selected.log", "Que", _ => { }, CancellationToken.None);
        Assert.DoesNotContain(data.Effects!, effect => effect.Name == "Instant");
        Assert.DoesNotContain(data.Effects!, effect => effect.Name.StartsWith("Ambiguous", StringComparison.Ordinal));
        Assert.Contains(data.Effects!, effect => effect.Name == "Amplification");
        var raw = SpellDamageHistory.Query(data, "Fire", null, null);
        SpellEffectWindow[] windows =
        [
            new("Amplification", 30),
            new("Rune of Twincast", 2),
            new("Ambiguous I", 30),
            new("Rizlona's Embers", 999),
        ];
        var result = SpellDamageHistory.CompareEffects(raw, windows);
        Assert.Equal(
            [SpellEffectState.Unknown, SpellEffectState.Active, SpellEffectState.Active, SpellEffectState.Active,
                SpellEffectState.Active, SpellEffectState.Inactive, SpellEffectState.Unknown],
            result.Hits.Select(hit => hit.Effects!["Amplification"]));
        Assert.Equal(SpellEffectState.Active, result.Hits[1].Effects!["Rune of Twincast"]);
        var activation = result.Hits[1].EffectEvidence!["Amplification"];
        Assert.Equal(SpellEffectEvidenceReason.WithinWindow, activation.Reason);
        Assert.Equal("Your voice booms.", activation.Message);
        Assert.Equal(Start, activation.ObservedAt);
        Assert.Equal(0, activation.AgeSeconds);
        Assert.Equal(30, activation.WindowSeconds);
        Assert.Equal(SpellEffectState.Inactive, result.Hits[2].Effects!["Rune of Twincast"]);
        Assert.Equal(SpellEffectEvidenceReason.Fade, result.Hits[2].EffectEvidence!["Rune of Twincast"].Reason);
        Assert.Equal(SpellEffectEvidenceReason.Reset, result.Hits[^1].EffectEvidence!["Amplification"].Reason);
        Assert.Equal(Start.AddSeconds(32), result.Hits[^1].EffectEvidence!["Amplification"].ObservedAt);
        Assert.All(result.Hits, hit => Assert.Equal(SpellEffectState.Unknown, hit.Effects!["Ambiguous I"]));
        Assert.Equal(SpellEffectState.Active, result.Hits[3].Effects!["Rizlona's Embers"]);
        Assert.Equal(SpellEffectState.Inactive, result.Hits[4].Effects!["Rizlona's Embers"]);
        Assert.Equal(7, result.Hits[4].EffectEvidence!["Rizlona's Embers"].AgeSeconds);
        Assert.Equal(6, result.Hits[4].EffectEvidence!["Rizlona's Embers"].WindowSeconds);
        Assert.Equal(SpellEffectEvidenceReason.ExpiredWindow, result.Hits[4].EffectEvidence!["Rizlona's Embers"].Reason);
        result = SpellDamageHistory.CompareEffects(raw, [new("Amplification", 12)]);
        Assert.Equal(SpellEffectState.Active, result.Hits[3].Effects!["Amplification"]);
        Assert.Equal(SpellEffectState.Inactive, result.Hits[4].Effects!["Amplification"]);
        result = SpellDamageHistory.CompareEffects(raw, [new("Amplification", null)]);
        Assert.All(result.Hits, hit => Assert.Equal(SpellEffectState.Unknown, hit.Effects!["Amplification"]));
        Assert.Equal(SpellEffectEvidenceReason.UnsetWindow, result.Hits[1].EffectEvidence!["Amplification"].Reason);
        Assert.Null(raw.Hits[0].Effects);
    }

    [Fact]
    public async Task EffectComparisonsSplitFullCombinationsAndMobsWithoutCriticalBias()
    {
        var history = new SpellDamageHistory(new Source(
        [
            At(0, "Your voice booms."),
            At(0, "You hit a goblin for 100 points of fire damage by Fire."),
            At(0, "You hit A GOBLIN for 300 points of fire damage by Fire."),
            At(0, "You hit a goblin for 9999 points of fire damage by Fire. (Critical)"),
            At(1, "Rizlona's embers pulse through your body."),
            At(1, "You hit a goblin for 400 points of fire damage by Fire."),
            At(1, "You hit an orc for 500 points of fire damage by Fire."),
            At(31, "You hit a goblin for 50 points of fire damage by Fire."),
        ]), new Effects([new("Amplification", "Your voice booms.", null)]));
        var data = await history.ReadAsync("selected.log", "Que", _ => { }, CancellationToken.None);
        var raw = SpellDamageHistory.Query(data, "Fire", null, null);
        var result = SpellDamageHistory.CompareEffects(raw, [new("Amplification", 30), new("Rizlona's Embers", 6)]);
        Assert.Equal(4, result.Groups.Count);
        Assert.Equal(6, result.Hits.Count);
        var group = Assert.Single(result.Groups, group => group.Mob.Equals("a goblin", StringComparison.OrdinalIgnoreCase) &&
            group.Effects["Amplification"] == SpellEffectState.Active &&
            group.Effects["Rizlona's Embers"] == SpellEffectState.Inactive);
        Assert.Equal(2, group.Statistics.Count);
        Assert.Equal(200, group.Statistics.Mean);
        Assert.Equal(1, group.Statistics.ExcludedCriticalHits);
        Assert.Equal(9999, result.Hits[2].Damage.Amount);
        var matched = Assert.Single(result.Matches, match => match.Effect == "Amplification" &&
            match.Mob.Equals("a goblin", StringComparison.OrdinalIgnoreCase) &&
            match.OtherEffects["Rizlona's Embers"] == SpellEffectState.Inactive);
        Assert.Equal(50, matched.Without.Mean);
        Assert.Equal(200, matched.With.Mean);
        Assert.Equal(150, matched.MeanDifference);
        Assert.Equal(300, matched.Change.MeanPercent);
        Assert.Equal(1, matched.With.ExcludedCriticalHits);
        Assert.Equal(1, matched.Without.Count);
        Assert.Equal(2, matched.With.Count);
        Assert.All(result.Matches.Where(match => match.Without.Count == 0 || match.With.Count == 0),
            match => Assert.Null(match.MeanDifference));
        Assert.Empty(SpellDamageHistory.CompareEffects(raw, [new("Amplification", null), new("Rizlona's Embers", 6)]).Matches);
        Assert.Empty(SpellDamageHistory.CompareEffects(raw, []).Groups);
        Assert.Throws<ArgumentException>(() => SpellDamageHistory.CompareEffects(raw,
            Enumerable.Range(0, 6).Select(index => new SpellEffectWindow(index.ToString(), 6)).ToArray()));
        Assert.Throws<ArgumentException>(() => SpellDamageHistory.CompareEffects(raw, [new("A", 6), new("a", 6)]));
        Assert.Throws<ArgumentException>(() => SpellDamageHistory.CompareEffects(raw, [new("A", double.NaN)]));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => SpellDamageHistory.CompareEffects(raw, [new("A", 6)], canceled.Token));
    }

    private sealed class Effects(IReadOnlyList<SpellEffectDefinition> effects) : ISpellEffectSource
    {
        public Task<SpellEffectCatalog> ReadAsync(string logPath, CancellationToken cancellationToken)
        {
            return Task.FromResult(new SpellEffectCatalog(effects));
        }
    }

    [Fact]
    public async Task WholeLogKeepsEarlyEventsDuplicateTimestampsAndOnlyPersonalDamage()
    {
        string[] lines =
        [
            "not a log line",
            Line("Other hit a goblin for 99 points of fire damage by Fire."),
            Line("Pet hit a goblin for 99 points of fire damage by Fire."),
            Line("a goblin hits YOU for 50 points of damage."),
            Line("Quethrosar hit a goblin for 12 points of fire damage by Fire."),
            Line("a goblin has taken 8 damage from your Fire."),
            Line("a goblin has taken 8 damage from your Fire."),
            Line("You tell Other, 'You hit a goblin for 900 points of fire damage by Fire.'"),
            .. Enumerable.Range(1, 100).Select(index =>
                $"[{Start.AddMinutes(index):ddd MMM dd HH:mm:ss yyyy}] You slash a goblin for 10 points of damage.")
        ];
        var history = new SpellDamageHistory(new Source(lines.Reverse().ToArray()));

        var data = await history.ReadAsync("selected.log", "Quethrosar", _ => { }, CancellationToken.None);
        var report = SpellDamageHistory.Query(data, "fire", Start, Start);

        Assert.Equal(103, data.Events.Count);
        Assert.Equal(["Fire", "Melee"], data.Abilities);
        Assert.Equal([8L, 8L, 12L], report.Events.Select(e => e.Amount));
        Assert.Equal(28, report.Total);
        Assert.All(report.Events, e => Assert.Equal(Start, e.Time));
    }

    [Fact]
    public async Task ViewingWindowEndsAtLatestTimestampIncludingUnrelatedAndOutOfOrderLines()
    {
        string[] lines =
        [
            "[Wed Oct 21 18:07:04 2026] You hit a goblin for 20 points of fire damage by Fire.",
            "[Wed Oct 21 19:07:04 2026] You say, 'Still here.'",
            "[Wed Oct 21 17:07:04 2026] You hit a goblin for 10 points of fire damage by Fire.",
            "[Wed Oct 21 18:37:04 2026] You hit a goblin for 30 points of fire damage by Fire.",
            "not a timestamp"
        ];
        var history = new SpellDamageHistory(new Source(lines));
        var data = await history.ReadAsync("old.log", "Que", _ => { }, CancellationToken.None);
        var (from, to) = SpellDamageHistory.ViewingWindow(data, 1);
        Assert.Equal(Start.AddHours(2), data.LatestLogTime);
        Assert.Equal(Start.AddHours(1), from);
        Assert.Equal(Start.AddHours(2), to);
        Assert.Equal([20L, 30L], SpellDamageHistory.Query(data, "Fire", from, to).Events.Select(e => e.Amount));

        (from, to) = SpellDamageHistory.ViewingWindow(data, 0.5);
        Assert.Equal([30L], SpellDamageHistory.Query(data, "Fire", from, to).Events.Select(e => e.Amount));
        (from, to) = SpellDamageHistory.ViewingWindow(data, 0.5 - 0.00001);
        Assert.Empty(SpellDamageHistory.Query(data, "Fire", from, to).Events);
        Assert.Equal((null, (DateTime?)null), SpellDamageHistory.ViewingWindow(data, null));
        Assert.Equal(DateTime.MinValue, SpellDamageHistory.ViewingWindow(data, double.MaxValue).Start);
        Assert.Equal((null, (DateTime?)null), SpellDamageHistory.ViewingWindow(new([], []), 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ViewingWindowRejectsInvalidHours(double hours)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SpellDamageHistory.ViewingWindow(new([], []), hours));
    }

    [Fact]
    public void QueryUsesExactAbilityInclusiveBoundsAndPreservesIndividualHits()
    {
        var events = new[]
        {
            Hit(Start, 10, "Fire"),
            Hit(Start.AddSeconds(1), 20, "Fire"),
            Hit(Start.AddSeconds(1), 30, "Fire"),
            Hit(Start.AddSeconds(1), 99, "Fire II"),
            Hit(Start.AddSeconds(2), 40, "Fire")
        };
        var data = new SpellDamageHistoryData(events, ["Fire", "Fire II"]);

        var report = SpellDamageHistory.Query(data, "Fire", Start.AddSeconds(1), Start.AddSeconds(2));

        Assert.Equal([20L, 30L, 40L], report.Events.Select(e => e.Amount));
        Assert.Equal(90, report.Total);
        Assert.Equal(Start.AddSeconds(1), report.Start);
        Assert.Equal(Start.AddSeconds(2), report.End);
        Assert.Empty(SpellDamageHistory.Query(data, "Fire", Start.AddDays(1), null).Events);
        Assert.Equal(Start.AddSeconds(2), SpellDamageHistory.Query(data, "Fire", null, null).End);
        Assert.Throws<ArgumentException>(() => SpellDamageHistory.Query(data, "Fire", Start.AddSeconds(1), Start));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => SpellDamageHistory.Query(data, "Fire", null, null, canceled.Token));
    }

    [Fact]
    public void RangeStatisticsDescribeTypicalHitsRatherThanUsingTheLargestHit()
    {
        var events = Enumerable.Range(0, 19).Select(index => Hit(Start.AddSeconds(index), 100, "Fire"))
            .Append(Hit(Start.AddSeconds(19), 10000, "Fire"))
            .Append(Hit(Start.AddSeconds(19), 99999, "Fire II"))
            .Append(Hit(Start.AddDays(1), 50000, "Fire")).ToArray();
        var data = new SpellDamageHistoryData(events, ["Fire", "Fire II"]);

        var report = SpellDamageHistory.Query(data, "Fire", Start, Start.AddSeconds(19));

        Assert.Equal(20, report.Statistics.Count);
        Assert.Equal(595, report.Statistics.Mean);
        Assert.Equal(100, report.Statistics.Median);
        Assert.Equal(100, report.Statistics.P95);
        Assert.Equal(11900, report.Total);
        Assert.Equal(10000, report.Events[^1].Amount);
    }

    [Fact]
    public void PercentilesUseNearestRankAndMedianAveragesTheTwoMiddleValues()
    {
        var data = new SpellDamageHistoryData(
            Enumerable.Range(1, 100).Select(amount => Hit(Start, amount, "Fire")).ToArray(), ["Fire"]);
        var report = SpellDamageHistory.Query(data, "Fire", null, null);
        Assert.Equal(50.5, report.Statistics.Mean);
        Assert.Equal(50.5, report.Statistics.Median);
        Assert.Equal(95, report.Statistics.P95);

        data = new([Hit(Start, 1, "Fire"), Hit(Start, 2, "Fire"), Hit(Start, 9, "Fire")], ["Fire"]);
        report = SpellDamageHistory.Query(data, "Fire", null, null);
        Assert.Equal(4, report.Statistics.Mean);
        Assert.Equal(2, report.Statistics.Median);
        Assert.Equal(9, report.Statistics.P95);
    }

    [Fact]
    public void EmptyAndSingleHitRangesDoNotInventZeroDamageStatistics()
    {
        var data = new SpellDamageHistoryData([Hit(Start, 42, "Fire"), Hit(Start.AddSeconds(1), 0, "Fire")], ["Fire"]);
        var empty = SpellDamageHistory.Query(data, "Fire", Start.AddDays(1), null);
        Assert.Equal(new SpellDamageStatistics(0, null, null, null), empty.Statistics);
        var single = SpellDamageHistory.Query(data, "Fire", Start, Start);
        Assert.Equal(new SpellDamageStatistics(1, 42, 42, 42), single.Statistics);
        var zero = SpellDamageHistory.Query(data, "Fire", Start.AddSeconds(1), null);
        Assert.Equal(new SpellDamageStatistics(1, 0, 0, 0), zero.Statistics);
    }

    [Fact]
    public async Task RizlonaComparesReceivedPulsesAndCountsMissingPulsesAsWithoutSong()
    {
        string[] lines =
        [
            At(0, "You tell Other, 'Rizlona's embers pulse through your body.'"),
            At(0, "You hit a goblin for 100 points of fire damage by Sunstrike X."),
            At(1, "You begin casting Rizlona's Embers."),
            At(1, "You hit a goblin for 120 points of fire damage by Sunstrike X."),
            At(2, "Rizlona's embers pulse through your body."),
            At(2, "You hit a goblin for 200 points of fire damage by Sunstrike X."),
            At(2, "You hit a goblin for 220 points of fire damage by Sunstrike X."),
            At(3, "Your song ends."),
            At(3, "You hit a goblin for 240 points of fire damage by Sunstrike X."),
            At(4, "You forget Rizlona's Embers."),
            At(4, "You hit a goblin for 260 points of fire damage by Sunstrike X."),
            At(5, "You tell Other, 'The embers fade away.'"),
            At(5, "You hit a goblin for 280 points of fire damage by Sunstrike X."),
            At(6, "The embers fade away."),
            At(6, "You hit a goblin for 100 points of fire damage by Sunstrike X."),
            At(7, "You hit a goblin for 140 points of fire damage by Sunstrike X."),
            At(7, "You hit a goblin for 999 points of fire damage by Sunstrike.")
        ];
        var data = await new SpellDamageHistory(new Source(lines)).ReadAsync("selected.log", "Que", _ => { }, CancellationToken.None);
        var report = SpellDamageHistory.Query(data, "Sunstrike X", null, null);
        Assert.Equal(9, report.Events.Count);
        Assert.Equal(new SpellDamageStatistics(5, 240, 240, 280), report.Rizlona.Active);
        Assert.Equal(new SpellDamageStatistics(4, 115, 110, 140), report.Rizlona.Inactive);
        Assert.Equal(new SpellDamageStatistics(0, null, null, null), report.Rizlona.Unknown);
        Assert.Equal(25, report.Rizlona.ActiveVsInactive.CountPercent);
        Assert.Equal(100, report.Rizlona.ActiveVsInactive.P95Percent);
        Assert.Equal(report.Events, report.Hits.Select(hit => hit.Damage));

        var clipped = SpellDamageHistory.Query(data, "Sunstrike X", Start.AddSeconds(3), Start.AddSeconds(6));
        Assert.Equal(3, clipped.Rizlona.Active.Count);
        Assert.Equal(1, clipped.Rizlona.Inactive.Count);
        Assert.Equal(0, clipped.Rizlona.Unknown.Count);
    }

    [Fact]
    public async Task RizlonaHonorsLogOrderForIdenticalTimestampHitsAndDoesNotInventMissingEvidence()
    {
        string[] lines =
        [
            At(0, "You hit a goblin for 10 points of fire damage by Sunstrike X."),
            At(0, "Rizlona's embers pulse through your body."),
            At(0, "You hit a goblin for 10 points of fire damage by Sunstrike X."),
            At(0, "The embers fade away."),
            At(0, "You hit a goblin for 10 points of fire damage by Sunstrike X.")
        ];
        var data = await new SpellDamageHistory(new Source(lines)).ReadAsync("selected.log", "Que", _ => { }, CancellationToken.None);
        var report = SpellDamageHistory.Query(data, "Sunstrike X", null, null);
        Assert.Equal([RizlonaState.Inactive, RizlonaState.Active, RizlonaState.Inactive], report.Hits.Select(hit => hit.Rizlona));
        Assert.Equal(3, report.Events.Count);
        Assert.Equal(0, report.Rizlona.ActiveVsInactive.MeanPercent);

        var unannotated = new SpellDamageHistoryData(report.Events, ["Sunstrike X"]);
        report = SpellDamageHistory.Query(unannotated, "Sunstrike X", null, null);
        Assert.Equal(3, report.Rizlona.Unknown.Count);
        Assert.Equal(0, report.Rizlona.Inactive.Count);
        Assert.Null(report.Rizlona.ActiveVsInactive.MeanPercent);
        Assert.Throws<ArgumentException>(() => SpellDamageHistory.Query(
            unannotated with { RizlonaStates = [] }, "Sunstrike X", null, null));
    }

    [Fact]
    public async Task PulseLookbackIncludesSixSecondsButNotSevenAndRefreshesWithEachPulse()
    {
        string[] lines =
        [
            At(0, "Rizlona's embers pulse through your body."),
            At(5, "You hit a goblin for 50 points of fire damage by Sunstrike X."),
            At(6, "You hit a goblin for 60 points of fire damage by Sunstrike X."),
            At(7, "You hit a goblin for 70 points of fire damage by Sunstrike X."),
            At(8, "You hit a goblin for 80 points of fire damage by Sunstrike X."),
            At(9, "Rizlona's embers pulse through your body."),
            At(15, "You hit a goblin for 150 points of fire damage by Sunstrike X."),
            At(16, "You hit a goblin for 160 points of fire damage by Sunstrike X."),
            At(40, "You hit a goblin for 400 points of fire damage by Sunstrike X."),
            At(41, "The embers fade away."),
            At(42, "You hit a goblin for 420 points of fire damage by Sunstrike X.")
        ];
        var data = await new SpellDamageHistory(new Source(lines)).ReadAsync("selected.log", "Que", _ => { }, CancellationToken.None);
        var report = SpellDamageHistory.Query(data, "Sunstrike X", null, null);
        Assert.Equal([RizlonaState.Active, RizlonaState.Active, RizlonaState.Inactive, RizlonaState.Inactive,
            RizlonaState.Active, RizlonaState.Inactive, RizlonaState.Inactive, RizlonaState.Inactive],
            report.Hits.Select(hit => hit.Rizlona));
        Assert.Equal(0, report.Rizlona.Unknown.Count);
        var clipped = SpellDamageHistory.Query(data, "Sunstrike X", Start.AddSeconds(6), Start.AddSeconds(15));
        Assert.Equal([RizlonaState.Active, RizlonaState.Inactive, RizlonaState.Inactive, RizlonaState.Active],
            clipped.Hits.Select(hit => hit.Rizlona));
    }

    [Theory]
    [InlineData("You have entered The Nexus.")]
    [InlineData("Welcome to EverQuest!")]
    [InlineData("You have been slain by a goblin!")]
    [InlineData("Logging to 'eqlog_Que_qeynos.txt' is now *ON*.")]
    public async Task SessionBoundariesClearSongEvidence(string boundary)
    {
        string[] lines =
        [
            At(0, "Rizlona's embers pulse through your body."),
            At(1, boundary),
            At(2, "You hit a goblin for 100 points of fire damage by Sunstrike X.")
        ];
        var data = await new SpellDamageHistory(new Source(lines)).ReadAsync("selected.log", "Que", _ => { }, CancellationToken.None);
        Assert.Equal(RizlonaState.Inactive, SpellDamageHistory.Query(data, "Sunstrike X", null, null).Hits.Single().Rizlona);
    }

    [Fact]
    public async Task SongComparisonSplitsByMobNameWithoutMixingAbilitiesOrTimeRanges()
    {
        string[] lines =
        [
            At(0, "Rizlona's embers pulse through your body."),
            At(1, "You hit a goblin for 100 points of fire damage by Sunstrike X."),
            At(2, "You hit an orc for 300 points of fire damage by Sunstrike X."),
            At(3, "You hit A GOBLIN for 200 points of fire damage by Sunstrike X."),
            At(4, "You hit a goblin for 999 points of fire damage by Sunstrike."),
            At(6, "You hit an orc for 500 points of fire damage by Sunstrike X."),
            At(7, "You hit a goblin for 50 points of fire damage by Sunstrike X."),
            At(8, "You hit an orc for 200 points of fire damage by Sunstrike X."),
            At(9, "You hit a skeleton for 70 points of fire damage by Sunstrike X."),
            At(10, "Rizlona's embers pulse through your body."),
            At(11, "You hit a troll for 250 points of fire damage by Sunstrike X."),
            At(12, "You hit a troll for 450 points of fire damage by Sunstrike X.")
        ];
        var data = await new SpellDamageHistory(new Source(lines)).ReadAsync("selected.log", "Que", _ => { }, CancellationToken.None);
        var report = SpellDamageHistory.Query(data, "Sunstrike X", null, null);
        Assert.Equal(["a goblin", "a skeleton", "a troll", "an orc"], report.RizlonaByMob.Select(mob => mob.Mob.ToLowerInvariant()));
        var goblin = report.RizlonaByMob.Single(mob => mob.Mob.Equals("a goblin", StringComparison.OrdinalIgnoreCase)).Comparison;
        var orc = report.RizlonaByMob.Single(mob => mob.Mob.Equals("an orc", StringComparison.OrdinalIgnoreCase)).Comparison;
        var skeleton = report.RizlonaByMob.Single(mob => mob.Mob.Equals("a skeleton", StringComparison.OrdinalIgnoreCase)).Comparison;
        var troll = report.RizlonaByMob.Single(mob => mob.Mob.Equals("a troll", StringComparison.OrdinalIgnoreCase)).Comparison;
        Assert.Equal(new SpellDamageStatistics(2, 150, 150, 200), goblin.Active);
        Assert.Equal(new SpellDamageStatistics(1, 50, 50, 50), goblin.Inactive);
        Assert.Equal(200, goblin.ActiveVsInactive.MeanPercent);
        Assert.Equal(new SpellDamageStatistics(2, 400, 400, 500), orc.Active);
        Assert.Equal(new SpellDamageStatistics(1, 200, 200, 200), orc.Inactive);
        Assert.Equal(100, orc.ActiveVsInactive.MeanPercent);
        Assert.Equal(1, skeleton.Inactive.Count);
        Assert.Equal(new SpellDamageStatistics(0, null, null, null), skeleton.Active);
        Assert.Null(skeleton.ActiveVsInactive.MeanPercent);
        Assert.Equal(2, troll.Active.Count);
        Assert.Equal(new SpellDamageStatistics(0, null, null, null), troll.Inactive);
        Assert.Null(troll.ActiveVsInactive.MeanPercent);
        Assert.Equal(report.Rizlona.Active.Count, report.RizlonaByMob.Sum(mob => mob.Comparison.Active.Count));
        Assert.Equal(report.Rizlona.Inactive.Count, report.RizlonaByMob.Sum(mob => mob.Comparison.Inactive.Count));

        var clipped = SpellDamageHistory.Query(data, "Sunstrike X", Start.AddSeconds(3), Start.AddSeconds(8));
        Assert.Equal(2, clipped.RizlonaByMob.Count);
        goblin = clipped.RizlonaByMob.Single(mob => mob.Mob.Equals("a goblin", StringComparison.OrdinalIgnoreCase)).Comparison;
        orc = clipped.RizlonaByMob.Single(mob => mob.Mob.Equals("an orc", StringComparison.OrdinalIgnoreCase)).Comparison;
        Assert.Equal(new SpellDamageStatistics(1, 200, 200, 200), goblin.Active);
        Assert.Equal(300, goblin.ActiveVsInactive.MeanPercent);
        Assert.Equal(150, orc.ActiveVsInactive.MeanPercent);
        Assert.Empty(SpellDamageHistory.Query(data, "Sunstrike X", Start.AddDays(1), null).RizlonaByMob);
    }

    [Fact]
    public void PerMobComparisonKeepsUnannotatedHitsSeparateFromWithoutSong()
    {
        var data = new SpellDamageHistoryData(
        [
            Hit(Start, 100, "Fire") with { Target = "a goblin" },
            Hit(Start, 200, "Fire") with { Target = "an orc" }
        ], ["Fire"]);
        var report = SpellDamageHistory.Query(data, "Fire", null, null);
        Assert.Equal(2, report.RizlonaByMob.Count);
        Assert.All(report.RizlonaByMob, mob =>
        {
            Assert.Equal(1, mob.Comparison.Unknown.Count);
            Assert.Equal(0, mob.Comparison.Active.Count);
            Assert.Equal(0, mob.Comparison.Inactive.Count);
            Assert.Null(mob.Comparison.ActiveVsInactive.MeanPercent);
        });
    }

    [Fact]
    public async Task CriticalHitsRemainInRawDataButCannotChangeAnyComparisonStatistics()
    {
        string[] lines =
        [
            At(0, "Rizlona's embers pulse through your body."),
            At(1, "You hit a goblin for 100 points of fire damage by Sunstrike X."),
            At(2, "You hit a goblin for 200 points of fire damage by Sunstrike X."),
            At(3, "You hit a goblin for 10000 points of fire damage by Sunstrike X. (Critical)"),
            At(4, "You hit a goblin for 20000 points of fire damage by Sunstrike X. (Critical Double Blast)"),
            At(5, "You hit a skeleton for 30000 points of fire damage by Sunstrike X. (Critical)"),
            At(7, "You hit a goblin for 50 points of fire damage by Sunstrike X."),
            At(8, "You hit a goblin for 100 points of fire damage by Sunstrike X."),
            At(9, "You hit a goblin for 50000 points of fire damage by Sunstrike X. (Critical)"),
            At(10, "You hit a goblin for 99999 points of fire damage by Sunstrike. (Critical)"),
            At(11, "You hit an orc for 60000 points of fire damage by Sunstrike X. (Critical)")
        ];
        var data = await new SpellDamageHistory(new Source(lines)).ReadAsync("selected.log", "Que", _ => { }, CancellationToken.None);
        var report = SpellDamageHistory.Query(data, "Sunstrike X", null, null);
        Assert.Equal(9, report.Events.Count);
        Assert.Equal(170450, report.Total);
        Assert.Equal(report.Events, report.Hits.Select(hit => hit.Damage));
        Assert.Equal(5, report.Hits.Count(hit => hit.Damage.IsCritical));
        Assert.Equal(new SpellDamageStatistics(4, 112.5, 100, 200, 5), report.Statistics);
        Assert.Equal(new SpellDamageStatistics(2, 150, 150, 200, 3), report.Rizlona.Active);
        Assert.Equal(new SpellDamageStatistics(2, 75, 75, 100, 2), report.Rizlona.Inactive);
        Assert.Equal(new SpellDamageComparison(0, 100, 100, 100), report.Rizlona.ActiveVsInactive);
        var goblin = report.RizlonaByMob.Single(mob => mob.Mob.Equals("a goblin", StringComparison.OrdinalIgnoreCase)).Comparison;
        Assert.Equal(new SpellDamageStatistics(2, 150, 150, 200, 2), goblin.Active);
        Assert.Equal(new SpellDamageStatistics(2, 75, 75, 100, 1), goblin.Inactive);
        Assert.Equal(new SpellDamageComparison(0, 100, 100, 100), goblin.ActiveVsInactive);
        Assert.Equal(3, report.RizlonaByMob.Count);

        var baseline = SpellDamageHistory.Query(data, "Sunstrike X", Start, Start.AddSeconds(6));
        var current = SpellDamageHistory.Query(data, "Sunstrike X", Start.AddSeconds(7), Start.AddSeconds(11));
        Assert.Equal(new SpellDamageComparison(0, -50, -50, -50), SpellDamageHistory.Compare(baseline.Statistics, current.Statistics));

        var criticalOnly = SpellDamageHistory.Query(data, "Sunstrike X", Start.AddSeconds(5), Start.AddSeconds(5));
        Assert.Single(criticalOnly.Events);
        Assert.Equal(30000, criticalOnly.Total);
        Assert.Equal(new SpellDamageStatistics(0, null, null, null, 1), criticalOnly.Statistics);
        Assert.Equal(new SpellDamageStatistics(0, null, null, null, 1), criticalOnly.Rizlona.Active);
        Assert.Null(criticalOnly.Rizlona.ActiveVsInactive.MeanPercent);
        Assert.Equal(1, criticalOnly.RizlonaByMob.Single().Comparison.Active.ExcludedCriticalHits);

        var unknown = SpellDamageHistory.Query(new([Hit(Start, 5000, "Fire") with { Modifier = "Critical" }], ["Fire"]),
            "Fire", null, null);
        Assert.Equal(new SpellDamageStatistics(0, null, null, null, 1), unknown.Rizlona.Unknown);
        Assert.Single(unknown.Hits);
    }

    [Fact]
    public void ComparisonsUsePinnedRangeAsDenominatorAndHandleZeroAndMissingSamples()
    {
        var baseline = new SpellDamageStatistics(20, 100, 100, 200);
        var current = new SpellDamageStatistics(10, 120, 50, 300);
        Assert.Equal(new SpellDamageComparison(-50, 20, -50, 50), SpellDamageHistory.Compare(baseline, current));

        var empty = new SpellDamageStatistics(0, null, null, null);
        Assert.Equal(new SpellDamageComparison(-100, null, null, null), SpellDamageHistory.Compare(baseline, empty));
        var zero = new SpellDamageStatistics(1, 0, 0, 0);
        Assert.Equal(new SpellDamageComparison(900, null, null, null), SpellDamageHistory.Compare(zero, current));
        Assert.Equal(new SpellDamageComparison(0, 0, 0, 0), SpellDamageHistory.Compare(zero, zero));
    }

    private static string Line(string message)
    {
        return "[Wed Oct 21 17:07:04 2026] " + message;
    }

    private static string At(int seconds, string message)
    {
        return $"[{Start.AddSeconds(seconds).ToString("ddd MMM dd HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture)}] {message}";
    }

    private static DamageEvent Hit(DateTime time, long amount, string ability)
    {
        return new(time, Names.You, "A goblin", amount, DamageKind.DirectSpell, ability, null);
    }

    private sealed class Source(IReadOnlyList<string> lines) : ILogHistorySource
    {
        public Task ReadAsync(string path, Action<IReadOnlyList<string>> onLines, Action<TailProgress> progress,
            CancellationToken cancellationToken)
        {
            foreach (var batch in lines.Chunk(5))
            {
                onLines(batch);
            }
            return Task.CompletedTask;
        }
    }
}
