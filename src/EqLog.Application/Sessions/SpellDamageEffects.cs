namespace EqLog.Application.Sessions;

public enum SpellEffectState
{
    Unknown,
    Active,
    Inactive,
}

public sealed record SpellEffectDefinition(string Name, string Received, string? Fade, bool HasDuration = true);

public enum SpellEffectEvidenceReason
{
    NoActivation,
    WithinWindow,
    ExpiredWindow,
    Fade,
    Reset,
    Ambiguous,
    UnsetWindow,
    Unavailable,
}

public sealed record SpellEffectObservation(DateTime? Activation, bool Inactive,
    SpellEffectEvidenceReason Reason = SpellEffectEvidenceReason.NoActivation,
    DateTime? ObservedAt = null, string? Message = null);

public sealed record SpellEffectEvidence(SpellEffectState State, SpellEffectEvidenceReason Reason,
    DateTime? ObservedAt, double? AgeSeconds, double? WindowSeconds, string? Message);

public sealed record SpellEffectWindow(string Name, double? Seconds);

public sealed record SpellEffectCatalog(IReadOnlyList<SpellEffectDefinition> Effects, string? Notice = null,
    Exception? Error = null);

public interface ISpellEffectSource
{
    Task<SpellEffectCatalog> ReadAsync(string logPath, CancellationToken cancellationToken);
}

public sealed record SpellDamageEffectGroup(string Mob, IReadOnlyDictionary<string, SpellEffectState> Effects,
    SpellDamageStatistics Statistics);

public sealed record SpellDamageEffectReport(IReadOnlyList<SpellDamageHistoryHit> Hits,
    IReadOnlyList<SpellDamageEffectGroup> Groups, IReadOnlyList<SpellDamageMatchedEffectComparison> Matches);

public sealed record SpellDamageMatchedEffectComparison(string Mob, string Effect,
    IReadOnlyDictionary<string, SpellEffectState> OtherEffects, SpellDamageStatistics Without,
    SpellDamageStatistics With, double? MeanDifference, SpellDamageComparison Change);

public sealed partial class SpellDamageHistory
{
    public const int MaximumSelectedEffects = 5;

    public static readonly SpellEffectDefinition RizlonaEffect = new("Rizlona's Embers",
        "Rizlona's embers pulse through your body.", "The embers fade away.");

    public static SpellDamageEffectReport CompareEffects(SpellDamageHistoryReport report,
        IReadOnlyList<SpellEffectWindow> windows, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (windows.Count > MaximumSelectedEffects ||
            windows.Select(window => window.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != windows.Count)
        {
            throw new ArgumentException("Select at most five distinct effects.", nameof(windows));
        }
        if (windows.Any(window => window.Seconds is { } seconds && (!double.IsFinite(seconds) || seconds <= 0)))
        {
            throw new ArgumentException("Active windows must be positive finite seconds, or unset.", nameof(windows));
        }
        if (windows.Count == 0)
        {
            return new(report.Hits, [], []);
        }
        var hits = new List<SpellDamageHistoryHit>();
        foreach (var hit in report.Hits)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var evidence = windows.ToDictionary(window => window.Name, window => EvidenceAt(hit, window),
                StringComparer.OrdinalIgnoreCase);
            var states = evidence.ToDictionary(pair => pair.Key, pair => pair.Value.State, StringComparer.OrdinalIgnoreCase);
            hits.Add(hit with { Effects = states, EffectEvidence = evidence });
        }
        var selectedEffects = windows.Select(window => window.Name).ToArray();
        var groups = hits.GroupBy(hit => (
            Mob: hit.Damage.Target.ToUpperInvariant(),
            States: string.Concat(selectedEffects.Select(name => (char)('0' + (int)EffectState(hit, name))))));
        var result = new List<SpellDamageEffectGroup>();
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var first = group.First();
            var states = selectedEffects.ToDictionary(name => name, name => EffectState(first, name),
                StringComparer.OrdinalIgnoreCase);
            result.Add(new(first.Damage.Target, states,
                Statistics(group.Select(hit => hit.Damage), cancellationToken)));
        }
        var ordered = result.OrderBy(group => group.Mob, StringComparer.OrdinalIgnoreCase)
            .ThenBy(group => string.Concat(selectedEffects.Select(name => (char)('0' + (int)group.Effects[name]))))
            .ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        return new(hits.ToArray(), ordered, MatchEffects(ordered, selectedEffects, cancellationToken));
    }

    private static IReadOnlyList<SpellDamageMatchedEffectComparison> MatchEffects(
        IReadOnlyList<SpellDamageEffectGroup> groups, IReadOnlyList<string> effects, CancellationToken token)
    {
        var matches = new List<SpellDamageMatchedEffectComparison>();
        foreach (string effect in effects)
        {
            var others = effects.Where(name => name != effect).ToArray();
            var contexts = groups.Where(group => group.Effects.Values.All(state => state != SpellEffectState.Unknown))
                .GroupBy(group => (Mob: group.Mob.ToUpperInvariant(),
                    States: string.Concat(others.Select(name => (char)('0' + (int)group.Effects[name])))));
            foreach (var context in contexts)
            {
                token.ThrowIfCancellationRequested();
                var first = context.First();
                var without = context.SingleOrDefault(group => group.Effects[effect] == SpellEffectState.Inactive)?.Statistics
                    ?? new SpellDamageStatistics(0, null, null, null);
                var with = context.SingleOrDefault(group => group.Effects[effect] == SpellEffectState.Active)?.Statistics
                    ?? new SpellDamageStatistics(0, null, null, null);
                matches.Add(new(first.Mob, effect,
                    others.ToDictionary(name => name, name => first.Effects[name], StringComparer.OrdinalIgnoreCase),
                    without, with, with.Mean - without.Mean, Compare(without, with)));
            }
        }
        return matches;
    }

    private static SpellEffectEvidence EvidenceAt(SpellDamageHistoryHit hit, SpellEffectWindow window)
    {
        bool rizlona = string.Equals(window.Name, RizlonaEffect.Name, StringComparison.OrdinalIgnoreCase);
        double? seconds = rizlona ? 6 : window.Seconds;
        var state = rizlona ? EffectState(hit with { Effects = null }, window.Name) : SpellEffectState.Unknown;
        if (hit.EffectObservations is not { } observations || !observations.TryGetValue(window.Name, out var observation))
        {
            return new(state, rizlona && state == SpellEffectState.Inactive
                ? SpellEffectEvidenceReason.NoActivation : SpellEffectEvidenceReason.Unavailable, null, null, seconds, null);
        }
        double? age = observation.Activation is { } time ? (hit.Damage.Time - time).TotalSeconds : null;
        if (observation.Inactive)
        {
            return new(SpellEffectState.Inactive, SpellEffectEvidenceReason.Fade, observation.ObservedAt, null, seconds, observation.Message);
        }
        if (observation.Activation is null)
        {
            return new(state, observation.Reason, observation.ObservedAt, null, seconds, observation.Message);
        }
        if (seconds is null)
        {
            return new(SpellEffectState.Unknown, SpellEffectEvidenceReason.UnsetWindow,
                observation.Activation, age, null, observation.Message);
        }
        if (!rizlona)
        {
            state = age <= seconds ? SpellEffectState.Active : SpellEffectState.Inactive;
        }
        return new(state, age <= seconds ? SpellEffectEvidenceReason.WithinWindow : SpellEffectEvidenceReason.ExpiredWindow,
            observation.Activation, age, seconds, observation.Message);
    }

    public static SpellEffectState EffectState(SpellDamageHistoryHit hit, string name)
    {
        if (hit.Effects?.TryGetValue(name, out var state) == true)
        {
            return state;
        }
        if (string.Equals(name, RizlonaEffect.Name, StringComparison.OrdinalIgnoreCase))
        {
            return hit.Rizlona switch
            {
                RizlonaState.Active => SpellEffectState.Active,
                RizlonaState.Inactive => SpellEffectState.Inactive,
                _ => SpellEffectState.Unknown,
            };
        }
        return SpellEffectState.Unknown;
    }
}
