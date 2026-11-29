using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using EqLog.Core.Parsing;

namespace EqLog.Core.Triggers;

/// <summary>A user-defined rule: when a log message matches <see cref="Pattern"/>, show <see cref="Text"/>.</summary>
public sealed class AlertTrigger
{
    public bool Enabled { get; set; } = true;

    public string Name { get; set; } = "";

    /// <summary>
    /// Regex matched (case-insensitive) against the message text after the "[timestamp] " prefix.
    /// <c>{C}</c> is replaced with your character's name.
    /// </summary>
    public string Pattern { get; set; } = "";

    /// <summary>
    /// Plain text matched (case-insensitive) anywhere in the message, with no regex rules. <c>{C}</c> is your
    /// character's name. The trigger fires when this <em>or</em> <see cref="Pattern"/> matches.
    /// </summary>
    public string Simple { get; set; } = "";

    /// <summary>Optional plain text that stops this alert, using the same rules as <see cref="Simple"/>.</summary>
    public string EndSimple { get; set; } = "";

    /// <summary>Optional regex that stops this alert, using the same rules as <see cref="Pattern"/>.</summary>
    public string EndPattern { get; set; } = "";

    /// <summary>Alert text. <c>$1</c> / <c>${name}</c> insert captured groups and <c>{C}</c> your name. Empty shows the matched line.</summary>
    public string Text { get; set; } = "";

    public double Seconds { get; set; } = 8;

    /// <summary>
    /// Seconds to wait after a match before showing the alert, such as a recast timer. 0 shows it right away.
    /// </summary>
    public double DelaySeconds
    {
        get; set;
    }

    /// <summary>
    /// When a delayed trigger matches again while it is still counting down, start the countdown over.
    /// Otherwise repeats are ignored until the alert shows.
    /// </summary>
    public bool RestartDelay
    {
        get; set;
    }

    /// <summary>
    /// Seconds after a match during which further matches of this trigger are ignored, so a burst of lines
    /// shows one alert. 0 alerts on every match.
    /// </summary>
    public double CooldownSeconds { get; set; } = 2;

    public bool Sound
    {
        get; set;
    }

    /// <summary>A WPF color name or #RRGGBB value.</summary>
    public string Color { get; set; } = "#FF5A5A";

    /// <summary>How the alert text moves while it is on screen.</summary>
    public AlertEffect Effect { get; set; } = AlertEffect.None;

    /// <summary>Trigger settings from a newer version, kept so saving does not delete them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData
    {
        get; set;
    }

    public AlertTrigger Clone()
    {
        var copy = (AlertTrigger)MemberwiseClone();
        copy.ExtensionData = ExtensionData is null
            ? null
            : new Dictionary<string, JsonElement>(ExtensionData, ExtensionData.Comparer);
        return copy;
    }

}

/// <summary>Animation applied to an alert's text in the Alerts overlay.</summary>
public enum AlertEffect
{
    None,
    Pulse,
    Flash,
    Shake,
    Wobble,
    Spin,
    Bounce,
    PopIn,
    Glow,
}

/// <summary>Matched input and captures; presentation applies the user-authored text template.</summary>
public sealed record TriggerAlert(AlertTrigger Trigger, Match Captures, string CharacterName, DateTime LogTime, string Message,
    bool IsEnd = false);
public sealed record TriggerCompileError(string Name, string Pattern, string Diagnostic);

/// <summary>Compiled set of enabled triggers for one character.</summary>
public sealed class TriggerMatcher
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(50);

    private readonly List<(AlertTrigger Trigger, Regex? Regex, Regex? Simple, Regex? EndRegex, Regex? EndSimple)> _compiled = [];
    private readonly string _characterName;

    public TriggerMatcher(IEnumerable<AlertTrigger> triggers, string? characterName)
    {
        _characterName = characterName ?? "";
        foreach (var source in triggers)
        {
            var t = source.Clone();
            bool hasPattern = !string.IsNullOrWhiteSpace(t.Pattern);
            bool hasSimple = !string.IsNullOrWhiteSpace(t.Simple);
            if (!t.Enabled || (!hasPattern && !hasSimple))
            {
                continue;
            }

            Regex? regex = null;
            if (hasPattern && !TryCompile(t.Pattern, characterName, out regex, out string? error))
            {
                regex = null;
                Errors.Add(new(t.Name, t.Pattern, error!));
            }

            Regex? simple = hasSimple ? CompileSimple(t.Simple, characterName) : null;
            Regex? endRegex = null;
            if (!string.IsNullOrWhiteSpace(t.EndPattern) &&
                !TryCompile(t.EndPattern, characterName, out endRegex, out string? endError))
            {
                Errors.Add(new(t.Name, t.EndPattern, $"End regex: {endError}"));
            }

            Regex? endSimple = !string.IsNullOrWhiteSpace(t.EndSimple) ? CompileSimple(t.EndSimple, characterName) : null;
            bool hasEnd = !string.IsNullOrWhiteSpace(t.EndSimple) || !string.IsNullOrWhiteSpace(t.EndPattern);
            if (hasEnd && endRegex is null && endSimple is null)
            {
                continue;
            }

            if (regex is not null || simple is not null)
            {
                _compiled.Add((t, regex, simple, endRegex, endSimple));
            }
        }
    }

    public static TriggerMatcher Empty { get; } = new([], null);

    /// <summary>Triggers that were skipped because their pattern is not a valid regex.</summary>
    public List<TriggerCompileError> Errors { get; } = [];

    public int Count
    {
        get
        {
            return _compiled.Count;
        }
    }

    public static bool TryCompile(string pattern, string? characterName, out Regex regex, out string? error)
    {
        // Without a known name, {C} matches any single-word name.
        string name = string.IsNullOrEmpty(characterName) ? "[A-Za-z]+" : Regex.Escape(characterName);
        try
        {
            regex = new Regex(pattern.Replace("{C}", name, StringComparison.Ordinal),
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
            error = null;
            return true;
        }
        catch (ArgumentException ex)
        {
            regex = null!;
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Builds a starting regex that matches <paramref name="message"/> exactly, with your name replaced by <c>{C}</c>
    /// and, optionally, numbers generalized to <c>\d+</c>.
    /// </summary>
    public static string PatternFromMessage(string message, string? characterName, bool generalizeNumbers = true)
    {
        string escaped = Regex.Escape(message).Replace(@"\ ", " ", StringComparison.Ordinal);
        if (!string.IsNullOrEmpty(characterName))
        {
            escaped = Regex.Replace(escaped, $@"\b{Regex.Escape(characterName)}\b", "{C}", RegexOptions.IgnoreCase);
        }

        if (generalizeNumbers)
        {
            escaped = Regex.Replace(escaped, @"(?<![\\{])\d+", @"\d+");
        }

        return $"^{escaped}$";
    }

    /// <summary>Checks raw log lines ("[timestamp] message"); lines without a timestamp are matched as-is.</summary>
    public List<TriggerAlert> Match(IReadOnlyList<string> rawLines)
    {
        var alerts = new List<TriggerAlert>();
        if (_compiled.Count == 0)
        {
            return alerts;
        }

        foreach (string raw in rawLines)
        {
            var (time, message) = LogLine.TryParse(raw, out var line) ? (line.Timestamp, line.Message) : (DateTime.Now, raw.Trim());
            foreach (var (trigger, regex, simple, endRegex, endSimple) in _compiled)
            {
                var end = TryMatch(endRegex, message) ?? TryMatch(endSimple, message);
                if (end is not null)
                {
                    alerts.Add(new TriggerAlert(trigger.Clone(), end, _characterName, time, message, IsEnd: true));
                    continue;
                }

                // Either match fires the trigger; the regex is tried first so its captured groups are available.
                var m = TryMatch(regex, message) ?? TryMatch(simple, message);
                if (m is not null)
                {
                    alerts.Add(new TriggerAlert(trigger.Clone(), m, _characterName, time, message));
                }
            }
        }

        return alerts;
    }

    private static Regex CompileSimple(string text, string? characterName)
    {
        string name = string.IsNullOrEmpty(characterName) ? "[A-Za-z]+" : Regex.Escape(characterName);
        string pattern = Regex.Escape(text.Trim()).Replace(@"\{C}", name, StringComparison.Ordinal);
        return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
    }

    private static Match? TryMatch(Regex? regex, string message)
    {
        if (regex is null)
        {
            return null;
        }

        try
        {
            var m = regex.Match(message);
            return m.Success ? m : null;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

}
