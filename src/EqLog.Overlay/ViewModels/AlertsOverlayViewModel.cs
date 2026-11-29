using System.Windows.Media;
using EqLog.Core.Triggers;
using EqLog.Overlay.Messaging;

namespace EqLog.Overlay.ViewModels;

/// <summary>The alerts overlay: keeps recent trigger alerts until they expire and renders them.</summary>
public sealed class AlertsOverlayViewModel : PresenterOverlayViewModel, IMessageReceiver<TriggerAlertsMessage>
{
    /// <summary>The usual alert limit; older timed alerts are dropped, but start/stop alerts are retained.</summary>
    public const int MaxAlerts = 6;

    private const double DefaultSeconds = 8;

    /// <summary>The longest allowed alert delay (one day).</summary>
    private const double MaxDelaySeconds = 86_400;

    private readonly List<ActiveAlert> _active = [];
    private readonly List<PendingAlert> _pending = [];
    private readonly Dictionary<string, DateTime> _lastMatched = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Brush> _brushes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action _playSound;
    private readonly Action<string> _reportTemplateError;
    private readonly Func<DateTime> _clock;

    /// <summary>Creates the alerts overlay.</summary>
    /// <param name="definition">The presenter.</param>
    /// <param name="actions">Shell actions.</param>
    /// <param name="source">Shared shell state.</param>
    /// <param name="playSound">Plays the alert sound.</param>
    /// <param name="reportTemplateError">Shows an invalid alert template message.</param>
    /// <param name="clock">The current time; defaults to <see cref="DateTime.Now"/>.</param>
    public AlertsOverlayViewModel(OverlayDefinition definition, IOverlayActions actions, IOverlayViewSource source,
        Action playSound, Action<string> reportTemplateError, Func<DateTime>? clock = null)
        : base(definition, actions, source)
    {
        ArgumentNullException.ThrowIfNull(playSound);
        ArgumentNullException.ThrowIfNull(reportTemplateError);
        _playSound = playSound;
        _reportTemplateError = reportTemplateError;
        _clock = clock ?? (() => DateTime.Now);
    }

    /// <summary>The alerts currently shown, oldest first.</summary>
    public IReadOnlyList<ActiveAlert> ActiveAlerts
    {
        get
        {
            return [.. _active];
        }
    }

    /// <summary>The longest finite preview time; start/stop alerts use the default preview duration instead of Secs.</summary>
    public static double DisplaySeconds(IEnumerable<EqLog.Core.Triggers.TriggerAlert> alerts)
    {
        ArgumentNullException.ThrowIfNull(alerts);
        return alerts.Select(alert => Delay(alert.Trigger.DelaySeconds) +
                (HasEnd(alert.Trigger) ? DefaultSeconds : Seconds(alert.Trigger.Seconds)))
            .DefaultIfEmpty(DefaultSeconds).Max();
    }

    /// <summary>Delayed alerts still counting down, soonest first.</summary>
    public IReadOnlyList<ActiveAlert> WaitingAlerts
    {
        get
        {
            return Waiting(_clock()).Reverse().ToArray();
        }
    }

    /// <summary>Clears start/stop alerts whose rules were removed or disabled; an empty set clears them on a log change.</summary>
    public void RetainStartStopAlerts(IEnumerable<AlertTrigger> triggers)
    {
        ArgumentNullException.ThrowIfNull(triggers);
        var keys = triggers.Where(trigger => trigger.Enabled && HasEnd(trigger)).Select(TimerKey).ToHashSet(StringComparer.Ordinal);
        foreach (string key in _active.Where(alert => alert.UntilEndKey is not null).Select(alert => alert.UntilEndKey!)
            .Concat(_pending.Where(pending => pending.UntilEnd).Select(pending => pending.Key)).Distinct().ToArray())
        {
            if (!keys.Contains(key))
            {
                _active.RemoveAll(alert => alert.UntilEndKey == key);
                _pending.RemoveAll(pending => pending.UntilEnd && pending.Key == key);
                _lastMatched.Remove(key);
            }
        }
    }

    /// <inheritdoc />
    public void Receive(TriggerAlertsMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var now = _clock();
        // Apply end events before releasing overdue start/stop alerts, so cancelled waits cannot play a sound.
        bool sound = Release(now, includeUntilEnd: false);
        foreach (var alert in message.Alerts)
        {
            string key = TimerKey(alert.Trigger);
            if (alert.IsEnd)
            {
                _active.RemoveAll(active => active.UntilEndKey == key);
                _pending.RemoveAll(pending => pending.Key == key);
                _lastMatched.Remove(key);
                continue;
            }

            if (HasEnd(alert.Trigger) &&
                (_active.Any(active => active.UntilEndKey == key) || _pending.Any(pending => pending.Key == key)))
            {
                continue;
            }

            var text = TriggerPresentation.Format(alert);
            if (text.Error is not null)
            {
                _reportTemplateError(
                    $"Invalid alert text template: {text.Error.Message}. Showing the template without capture substitutions.");
            }

            double delay = Delay(alert.Trigger.DelaySeconds);
            if (InCooldown(alert.Trigger, now))
            {
                continue;
            }

            if (delay > 0)
            {
                Schedule(alert.Trigger, text.Text, now, delay);
                continue;
            }

            bool untilEnd = HasEnd(alert.Trigger);
            var expires = untilEnd ? DateTime.MaxValue : now.AddSeconds(Seconds(alert.Trigger.Seconds));
            _active.Add(new ActiveAlert(text.Text, Brush(alert.Trigger.Color), expires,
                alert.Trigger.Effect, UntilEndKey: untilEnd ? key : null, Id: Guid.NewGuid()));
            sound |= alert.Trigger.Sound;
        }
        sound |= Release(now);
        Prune(now);
        if (sound)
        {
            _playSound();
        }
    }

    /// <inheritdoc />
    protected override OverlayView CreateView(OverlayFrameMessage frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (Release(frame.Now))
        {
            _playSound();
        }
        Prune(frame.Now);
        return base.CreateView(frame) with { Alerts = [.. Waiting(frame.Now), .. _active] };
    }

    /// <inheritdoc />
    protected override bool OnDismissAlert(Guid id)
    {
        int activeIndex = _active.FindIndex(alert => alert.Id == id);
        if (activeIndex >= 0)
        {
            var alert = _active[activeIndex];
            _active.RemoveAt(activeIndex);
            if (alert.UntilEndKey is { } key)
            {
                _lastMatched.Remove(key);
            }
            return true;
        }

        int pendingIndex = _pending.FindIndex(alert => alert.Id == id);
        if (pendingIndex >= 0)
        {
            var pending = _pending[pendingIndex];
            _pending.RemoveAt(pendingIndex);
            _lastMatched.Remove(pending.Key);
            return true;
        }

        return false;
    }

    private static double Seconds(double seconds)
    {
        return seconds > 0 ? seconds : DefaultSeconds;
    }

    private static double Delay(double seconds)
    {
        return double.IsFinite(seconds) && seconds > 0 ? Math.Min(seconds, MaxDelaySeconds) : 0;
    }

    private static string TimerKey(AlertTrigger trigger)
    {
        return string.Join('\u001f', trigger.Name, trigger.Simple, trigger.Pattern, trigger.EndSimple, trigger.EndPattern);
    }

    private static bool HasEnd(AlertTrigger trigger)
    {
        return !string.IsNullOrWhiteSpace(trigger.EndSimple) || !string.IsNullOrWhiteSpace(trigger.EndPattern);
    }

    /// <summary>Whether <paramref name="trigger"/> fired too recently; otherwise records this match as its latest.</summary>
    private bool InCooldown(AlertTrigger trigger, DateTime now)
    {
        string key = TimerKey(trigger);
        double cooldown = Delay(trigger.CooldownSeconds);
        if (cooldown > 0 && _lastMatched.TryGetValue(key, out var last) && now >= last && (now - last).TotalSeconds < cooldown)
        {
            return true;
        }

        _lastMatched[key] = now;
        return false;
    }

    private void Schedule(AlertTrigger trigger, string text, DateTime now, double delay)
    {
        string key = TimerKey(trigger);
        int index = _pending.FindIndex(p => p.Key == key);
        if (index >= 0 && !trigger.RestartDelay)
        {
            return;
        }

        string label = string.IsNullOrWhiteSpace(trigger.Name) ? text : trigger.Name.Trim();
        var pending = new PendingAlert(Guid.NewGuid(), key, label, text, Brush(trigger.Color), now, now.AddSeconds(delay),
            HasEnd(trigger) ? 0 : Seconds(trigger.Seconds), trigger.Effect, trigger.Sound, HasEnd(trigger));
        if (index >= 0)
        {
            _pending[index] = pending;
        }
        else
        {
            _pending.Add(pending);
        }
    }

    /// <summary>Moves delayed alerts whose wait is over onto the screen; returns whether one wants a sound.</summary>
    private bool Release(DateTime now, bool includeUntilEnd = true)
    {
        bool sound = false;
        foreach (var pending in _pending.Where(p => p.Due <= now && (includeUntilEnd || !p.UntilEnd)).OrderBy(p => p.Due).ToArray())
        {
            _pending.Remove(pending);
            var expires = pending.UntilEnd ? DateTime.MaxValue : pending.Due.AddSeconds(pending.Seconds);
            if (!pending.UntilEnd && expires <= now)
            {
                continue;
            }

            _active.Add(new ActiveAlert(pending.Text, pending.Color, expires, pending.Effect,
                UntilEndKey: pending.UntilEnd ? pending.Key : null, Id: pending.Id));
            sound |= pending.Sound;
        }
        return sound;
    }

    /// <summary>Countdown rows for delayed alerts, latest due first so they read soonest-first once reversed for display.</summary>
    private IEnumerable<ActiveAlert> Waiting(DateTime now)
    {
        return _pending.Where(p => p.Due > now).OrderByDescending(p => p.Due).Select(p =>
        {
            double total = (p.Due - p.Started).TotalSeconds;
            double left = (p.Due - now).TotalSeconds;
            double progress = total > 0 ? Math.Clamp(1 - (left / total), 0, 1) : 1;
            return new ActiveAlert(p.Label, p.Color, p.Due, Countdown: $"{Math.Ceiling(left):0}s", Progress: progress, Id: p.Id);
        });
    }

    private void Prune(DateTime now)
    {
        _active.RemoveAll(alert => alert.UntilEndKey is null && alert.Expires <= now);
        while (_active.Count > MaxAlerts)
        {
            int oldestTimed = _active.FindIndex(alert => alert.UntilEndKey is null);
            if (oldestTimed < 0)
            {
                break;
            }

            _active.RemoveAt(oldestTimed);
        }
    }

    private Brush Brush(string? color)
    {
        string key = string.IsNullOrWhiteSpace(color) ? AlertColors.Default : color.Trim();
        if (!_brushes.TryGetValue(key, out var brush))
        {
            brush = AlertColors.ToBrush(key);
            _brushes[key] = brush;
        }
        return brush;
    }

    private sealed record PendingAlert(Guid Id, string Key, string Label, string Text, Brush Color, DateTime Started, DateTime Due,
        double Seconds, AlertEffect Effect, bool Sound, bool UntilEnd);
}
