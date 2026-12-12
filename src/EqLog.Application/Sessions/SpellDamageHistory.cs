using EqLog.Core.Parsing;

namespace EqLog.Application.Sessions;

/// <summary>Reads complete lines up to a fixed end of the selected log, without following appends.</summary>
public interface ILogHistorySource
{
    Task ReadAsync(string path, Action<IReadOnlyList<string>> lines, Action<TailProgress> progress,
        CancellationToken cancellationToken);
}

public sealed record SpellDamageHistoryData(IReadOnlyList<DamageEvent> Events, IReadOnlyList<string> Abilities,
    DateTime? LatestLogTime = null, IReadOnlyList<RizlonaState>? RizlonaStates = null,
    IReadOnlyList<SpellEffectDefinition>? Effects = null,
    IReadOnlyList<IReadOnlyDictionary<string, SpellEffectObservation>>? EffectObservations = null,
    string? EffectNotice = null, Exception? EffectError = null);

public enum RizlonaState
{
    Unknown,
    Active,
    Inactive,
}

public sealed record SpellDamageHistoryHit(DamageEvent Damage, RizlonaState Rizlona,
    IReadOnlyDictionary<string, SpellEffectState>? Effects = null,
    IReadOnlyDictionary<string, SpellEffectObservation>? EffectObservations = null,
    IReadOnlyDictionary<string, SpellEffectEvidence>? EffectEvidence = null)
{
    public bool IsCritical
    {
        get
        {
            return Damage.IsCritical;
        }
    }
}

/// <summary>Non-critical damage samples, with critical hits counted separately rather than included.</summary>
public sealed record SpellDamageStatistics(int Count, double? Mean, double? Median, long? P95,
    int ExcludedCriticalHits = 0);

public sealed record SpellDamageComparison(double? CountPercent, double? MeanPercent, double? MedianPercent, double? P95Percent);

public sealed record SpellDamageSongComparison(SpellDamageStatistics Active, SpellDamageStatistics Inactive,
    SpellDamageStatistics Unknown, SpellDamageComparison ActiveVsInactive);

public sealed record SpellDamageMobComparison(string Mob, SpellDamageSongComparison Comparison);

public sealed record SpellDamageHistoryReport(
    IReadOnlyList<DamageEvent> Events, DateTime? Start, DateTime? End, long Total, SpellDamageStatistics Statistics,
    IReadOnlyList<SpellDamageHistoryHit> Hits, SpellDamageSongComparison Rizlona,
    IReadOnlyList<SpellDamageMobComparison> RizlonaByMob);

/// <summary>Personal outgoing damage across a whole log, independent of session resets and fight retention.</summary>
public sealed partial class SpellDamageHistory(ILogHistorySource source, ISpellEffectSource? effectSource = null)
{
    private static readonly TimeSpan RizlonaPulseWindow = TimeSpan.FromSeconds(6);

    public async Task<SpellDamageHistoryData> ReadAsync(string path, string character,
        Action<TailProgress> progress, CancellationToken cancellationToken)
    {
        var parser = new LogEventParser(character);
        var catalog = effectSource is null ? new SpellEffectCatalog([]) :
            await effectSource.ReadAsync(path, cancellationToken).ConfigureAwait(false);
        var definitions = catalog.Effects.Where(effect => effect.Name != RizlonaEffect.Name)
            .Append(RizlonaEffect).ToArray();
        var received = definitions.GroupBy(effect => effect.Received, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => group.DistinctBy(effect => effect.Name, StringComparer.OrdinalIgnoreCase).ToArray(), StringComparer.Ordinal);
        var faded = definitions.Where(effect => !string.IsNullOrEmpty(effect.Fade))
            .GroupBy(effect => effect.Fade!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => group.DistinctBy(effect => effect.Name, StringComparer.OrdinalIgnoreCase).ToArray(), StringComparer.Ordinal);
        var observedEffects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<(DateTime Time, DamageEvent? Damage, RizlonaState? Change,
            SpellEffectDefinition[]? Received, SpellEffectDefinition[]? Faded, bool Reset, string Message)>();
        DateTime? latest = null;
        await source.ReadAsync(path, lines =>
        {
            foreach (string raw in lines)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!LogLine.TryParse(raw, out var line))
                {
                    continue;
                }
                if (latest is null || line.Timestamp > latest.Value)
                {
                    latest = line.Timestamp;
                }
                var parsed = parser.Parse(line);
                received.TryGetValue(line.Message, out var activations);
                faded.TryGetValue(line.Message, out var fades);
                if (activations is not null)
                {
                    foreach (var effect in activations)
                    {
                        if (effect.HasDuration && activations.Length == 1)
                        {
                            observedEffects.Add(effect.Name);
                        }
                    }
                }
                bool reset = parsed is ZoneEvent or LoginEvent or KillEvent { Victim: Names.You } ||
                    line.Message.StartsWith("Logging to ", StringComparison.Ordinal);
                RizlonaState? change = null;
                if (line.Message == "Rizlona's embers pulse through your body.")
                {
                    change = RizlonaState.Active;
                }
                else if (line.Message == "The embers fade away.")
                {
                    change = RizlonaState.Inactive;
                }
                else if (parsed is ZoneEvent or LoginEvent or KillEvent { Victim: Names.You } ||
                    line.Message.StartsWith("Logging to ", StringComparison.Ordinal))
                {
                    change = RizlonaState.Inactive;
                }
                var damage = parsed as DamageEvent;
                if (damage?.Attacker != Names.You)
                {
                    damage = null;
                }
                if (damage is not null || change is not null || activations is not null || fades is not null || reset)
                {
                    entries.Add((line.Timestamp, damage, change, activations, fades, reset, line.Message));
                }
            }
        }, progress, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var ordered = entries.OrderBy(entry => entry.Time).ToArray();
        var events = new List<DamageEvent>();
        var states = new List<RizlonaState>();
        var effects = definitions.Where(effect => observedEffects.Contains(effect.Name))
            .DistinctBy(effect => effect.Name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(effect => effect.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var observations = new List<IReadOnlyDictionary<string, SpellEffectObservation>>();
        var current = effects.ToDictionary(effect => effect.Name, _ => new SpellEffectObservation(null, false),
            StringComparer.OrdinalIgnoreCase);
        IReadOnlyDictionary<string, SpellEffectObservation>? snapshot = null;
        var state = RizlonaState.Inactive;
        DateTime? pulse = null;
        foreach (var entry in ordered)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Reset)
            {
                foreach (string name in current.Keys)
                {
                    current[name] = new(null, false, SpellEffectEvidenceReason.Reset, entry.Time, entry.Message);
                }
                snapshot = null;
            }
            if (entry.Faded is { } ended)
            {
                foreach (var effect in ended)
                {
                    if (current.ContainsKey(effect.Name))
                    {
                        // Shared fade text cannot identify which of several effects ended.
                        bool unique = ended.Length == 1 && entry.Received is null;
                        current[effect.Name] = new(null, unique,
                            unique ? SpellEffectEvidenceReason.Fade : SpellEffectEvidenceReason.Ambiguous, entry.Time, entry.Message);
                    }
                }
                snapshot = null;
            }
            if (entry.Received is { } started)
            {
                foreach (var effect in started)
                {
                    if (current.ContainsKey(effect.Name))
                    {
                        bool unique = started.Length == 1 && entry.Faded is null;
                        current[effect.Name] = new(unique ? entry.Time : null, false,
                            unique ? SpellEffectEvidenceReason.WithinWindow : SpellEffectEvidenceReason.Ambiguous, entry.Time, entry.Message);
                    }
                }
                snapshot = null;
            }
            if (entry.Change is { } change)
            {
                state = change;
                pulse = change == RizlonaState.Active ? entry.Time : null;
            }
            if (entry.Damage is { } damage)
            {
                if (pulse is { } observed && damage.Time - observed > RizlonaPulseWindow)
                {
                    state = RizlonaState.Inactive;
                    pulse = null;
                }
                events.Add(damage);
                states.Add(state);
                snapshot ??= new Dictionary<string, SpellEffectObservation>(current, StringComparer.OrdinalIgnoreCase);
                observations.Add(snapshot);
            }
        }
        return new(events.ToArray(),
            events.Select(AbilityName).Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase).ToArray(), latest, states.ToArray(),
            effects, observations.ToArray(), catalog.Notice, catalog.Error);
    }

    public static (DateTime? Start, DateTime? End) ViewingWindow(SpellDamageHistoryData data, double? hours)
    {
        if (hours is null)
        {
            return (null, null);
        }
        if (!double.IsFinite(hours.Value) || hours.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(hours), "Hours must be a positive finite number.");
        }
        DateTime? latest = data.LatestLogTime ?? data.Events.LastOrDefault()?.Time;
        if (latest is not { } end)
        {
            return (null, null);
        }
        double availableHours = (end - DateTime.MinValue).TotalHours;
        DateTime start = hours.Value >= availableHours ? DateTime.MinValue : end.AddHours(-hours.Value);
        long seconds = start.Ticks / TimeSpan.TicksPerSecond;
        if (start.Ticks % TimeSpan.TicksPerSecond != 0)
        {
            seconds++;
        }
        start = new DateTime(seconds * TimeSpan.TicksPerSecond, end.Kind);
        return (start, end);
    }

    public static string AbilityName(DamageEvent damage)
    {
        return damage.Source ?? (damage.Kind == DamageKind.Melee ? "Melee" : damage.Kind.ToString());
    }

    public static SpellDamageHistoryReport Query(SpellDamageHistoryData data, string ability,
        DateTime? start, DateTime? end, CancellationToken cancellationToken = default)
    {
        if (start > end)
        {
            throw new ArgumentException("Start time must be on or before end time.");
        }

        var events = new List<DamageEvent>();
        var hits = new List<SpellDamageHistoryHit>();
        if (data.RizlonaStates is { } states && states.Count != data.Events.Count)
        {
            throw new ArgumentException("Song annotations must match the damage event count.", nameof(data));
        }
        if (data.EffectObservations is { } annotations && annotations.Count != data.Events.Count)
        {
            throw new ArgumentException("Effect annotations must match the damage event count.", nameof(data));
        }
        long total = 0;
        for (int index = 0; index < data.Events.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var damage = data.Events[index];
            if (string.Equals(AbilityName(damage), ability, StringComparison.OrdinalIgnoreCase) &&
                (!start.HasValue || damage.Time >= start.Value) &&
                (!end.HasValue || damage.Time <= end.Value))
            {
                events.Add(damage);
                hits.Add(new(damage, data.RizlonaStates?[index] ?? RizlonaState.Unknown,
                    EffectObservations: data.EffectObservations?[index]));
                total += damage.Amount;
            }
        }

        var statistics = Statistics(events, cancellationToken);
        var song = SongStatistics(hits, cancellationToken);
        var byMob = hits.GroupBy(hit => hit.Damage.Target, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new SpellDamageMobComparison(group.Key, SongStatistics(group, cancellationToken))).ToArray();
        return new(events.ToArray(), start ?? events.FirstOrDefault()?.Time,
            end ?? events.LastOrDefault()?.Time, total, statistics, hits.ToArray(), song, byMob);
    }

    private static SpellDamageSongComparison SongStatistics(IEnumerable<SpellDamageHistoryHit> hits,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var active = Statistics(hits.Where(hit => hit.Rizlona == RizlonaState.Active).Select(hit => hit.Damage), cancellationToken);
        var inactive = Statistics(hits.Where(hit => hit.Rizlona == RizlonaState.Inactive).Select(hit => hit.Damage), cancellationToken);
        var unknown = Statistics(hits.Where(hit => hit.Rizlona == RizlonaState.Unknown).Select(hit => hit.Damage), cancellationToken);
        return new(active, inactive, unknown, Compare(inactive, active));
    }

    private static SpellDamageStatistics Statistics(IEnumerable<DamageEvent> events, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var amounts = new List<long>();
        int excluded = 0;
        foreach (var damage in events)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (damage.IsCritical)
            {
                excluded++;
            }
            else
            {
                amounts.Add(damage.Amount);
            }
        }
        var sorted = amounts.Order().ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        if (sorted.Length == 0)
        {
            return new(0, null, null, null, excluded);
        }
        int middle = sorted.Length / 2;
        double median = sorted.Length % 2 == 0
            ? ((double)sorted[middle - 1] + sorted[middle]) / 2
            : sorted[middle];
        // Match the nearest-rank convention used by NPC DPS history.
        long p95 = sorted[(int)Math.Ceiling(0.95 * sorted.Length) - 1];
        return new(sorted.Length, (double)sorted.Sum() / sorted.Length, median, p95, excluded);
    }

    public static SpellDamageComparison Compare(SpellDamageStatistics baseline, SpellDamageStatistics current)
    {
        return new(PercentChange(baseline.Count, current.Count), PercentChange(baseline.Mean, current.Mean),
            PercentChange(baseline.Median, current.Median), PercentChange(baseline.P95, current.P95));
    }

    private static double? PercentChange(double? baseline, double? current)
    {
        if (!baseline.HasValue || !current.HasValue)
        {
            return null;
        }
        if (baseline.Value == 0)
        {
            return current.Value == 0 ? 0 : null;
        }
        return 100 * (current.Value - baseline.Value) / baseline.Value;
    }
}
