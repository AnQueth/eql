using EqLog.Core.Triggers;

namespace EqLog.Core.Tests;

public class TriggerMatcherTests
{
    private const string Fell = "[Tue Oct 27 12:00:05 2026] Quethrosar has fallen to the ground.";

    [Fact]
    public void FeignDeathFailedPresetMatchesOnlyYourCharacter()
    {
        var matcher = new TriggerMatcher([FeignDeathFailed()], "Quethrosar");

        var alert = Assert.Single(matcher.Match([Fell, "[Tue Oct 27 12:00:06 2026] Xath has fallen to the ground."]));
        Assert.Equal("FEIGN DEATH FAILED!", alert.Trigger.Text);
        Assert.Equal(new DateTime(2026, 10, 27, 12, 0, 5), alert.LogTime);
        Assert.True(alert.Trigger.Sound);
    }

    [Fact]
    public void FeignDeathBrokenPresetCapturesCause()
    {
        var matcher = new TriggerMatcher([new AlertTrigger
        {
            Pattern = @"^You are no longer feigning death, because (.+)\.$",
            Text = "Feign broken: $1",
        }], "Quethrosar");

        var alert = Assert.Single(matcher.Match(["You are no longer feigning death, because a spell hit you."]));

        Assert.Equal("a spell hit you", alert.Captures.Groups[1].Value);
        Assert.Equal("Feign broken: $1", alert.Trigger.Text);
    }

    [Theory]
    [InlineData("You hit a goblin for 361 points of magic damage by Denon's Desperate Dirge.")]
    [InlineData("You hit a goblin for 361 points of magic damage by Denon's Desperate Dirge X.")]
    [InlineData("You hit a goblin for 722 points of magic damage by Denon's Desperate Dirge X. (Critical)")]
    public void DirgePresetStartsAFifteenSecondRecastTimerOnYourHit(string message)
    {
        var matcher = new TriggerMatcher([Dirge()], "Quethrosar");

        var alert = Assert.Single(matcher.Match([message]));

        Assert.Empty(matcher.Errors);
        Assert.Equal("DDD", alert.Trigger.Name);
        Assert.Equal(15, alert.Trigger.DelaySeconds);
        Assert.False(alert.Trigger.RestartDelay);
        Assert.Equal(2, alert.Trigger.CooldownSeconds);
    }

    [Theory]
    [InlineData("You begin singing Denon's Desperate Dirge X.")]
    [InlineData("Coercer T`vala resisted your Denon's Desperate Dirge X!")]
    [InlineData("Anotherbard hit a goblin for 361 points of magic damage by Denon's Desperate Dirge X.")]
    [InlineData("You hit a goblin for 361 points of magic damage by Rend X.")]
    public void DirgePresetDoesNotStartOnUnrelatedLines(string message)
    {
        var matcher = new TriggerMatcher([Dirge()], "Quethrosar");

        Assert.Empty(matcher.Match([message]));
    }

    [Fact]
    public void CapturedGroupsAndCharacterAreReturnedWithoutFormattingText()
    {
        var matcher = new TriggerMatcher(
        [
            new AlertTrigger { Pattern = @"^You are no longer feigning death, because (.+)\.$", Text = "{C}: FD broken by $1" },
            new AlertTrigger { Pattern = @"^(?<who>\w+) tells you, '(?<msg>.*)'$", Text = "Tell from ${who}" },
        ], "Quethrosar");

        var alerts = matcher.Match(
        [
            "[Tue Oct 27 12:00:05 2026] You are no longer feigning death, because a spell hit you.",
            "[Tue Oct 27 12:00:06 2026] Jagon tells you, 'inc'",
        ]);

        Assert.Equal("a spell hit you", alerts[0].Captures.Groups[1].Value);
        Assert.Equal("Jagon", alerts[1].Captures.Groups["who"].Value);
        Assert.All(alerts, alert => Assert.Equal("Quethrosar", alert.CharacterName));
    }

    [Fact]
    public void MatchingIsCaseInsensitiveAndEmptyTextShowsTheMessage()
    {
        var matcher = new TriggerMatcher([new AlertTrigger { Pattern = "FALLEN TO THE GROUND" }], null);
        Assert.Equal("Quethrosar has fallen to the ground.", Assert.Single(matcher.Match([Fell])).Message);
    }

    [Fact]
    public void DisabledAndInvalidTriggersAreSkipped()
    {
        var matcher = new TriggerMatcher(
        [
            new AlertTrigger { Name = "off", Pattern = "fallen", Enabled = false },
            new AlertTrigger { Name = "bad", Pattern = "fallen(" },
            new AlertTrigger { Name = "ok", Pattern = "fallen" },
        ], "Quethrosar");

        Assert.Equal(1, matcher.Count);
        Assert.Equal("bad", Assert.Single(matcher.Errors).Name);
        Assert.NotEmpty(Assert.Single(matcher.Errors).Diagnostic);
        Assert.Equal("ok", Assert.Single(matcher.Match([Fell])).Trigger.Name);
    }

    [Fact]
    public void SimpleTextMatchesLiterallyAnywhereIgnoringCase()
    {
        var matcher = new TriggerMatcher(
        [
            new AlertTrigger { Name = "simple", Simple = "{C} HAS FALLEN", Text = "down" },
            new AlertTrigger { Name = "literal", Simple = "ground." },
            new AlertTrigger { Name = "dots", Simple = "ground..." },
        ], "Quethrosar");

        var names = matcher.Match([Fell]).Select(a => a.Trigger.Name).ToList();
        Assert.Equal(["simple", "literal"], names);
        Assert.Empty(matcher.Errors);
    }

    private static AlertTrigger FeignDeathFailed()
    {
        return new AlertTrigger
        {
            Name = "Feign Death failed",
            Pattern = @"^{C} has fallen to the ground\.$",
            Text = "FEIGN DEATH FAILED!",
            Sound = true,
        };
    }

    private static AlertTrigger Dirge()
    {
        return new AlertTrigger
        {
            Name = "DDD",
            Pattern = @"^You hit .+ for \d+ points of magic damage by Denon's Desperate Dirge.*\.(?: \(Critical\))?$",
            DelaySeconds = 15,
        };
    }

    [Fact]
    public void SimpleTextOrRegexFiresOnceAndPrefersRegexCaptures()
    {
        var matcher = new TriggerMatcher(
        [
            new AlertTrigger { Simple = "fallen to the ground", Pattern = @"^(\w+) has fallen", Text = "$1 fell" },
            new AlertTrigger { Simple = "no such text", Pattern = "fallen", Text = "regex only" },
            new AlertTrigger { Simple = "fallen", Pattern = "no such text", Text = "simple only" },
            new AlertTrigger { Simple = "nope", Pattern = "nope", Text = "neither" },
        ], null);

        var alerts = matcher.Match([Fell]);
        Assert.Equal(["$1 fell", "regex only", "simple only"], alerts.Select(a => a.Trigger.Text));
        Assert.Equal("Quethrosar", alerts[0].Captures.Groups[1].Value);
    }

    [Fact]
    public void InvalidRegexStillAllowsSimpleText()
    {
        var matcher = new TriggerMatcher([new AlertTrigger { Name = "mixed", Simple = "fallen", Pattern = "fallen(" }], null);

        Assert.Equal("mixed", Assert.Single(matcher.Errors).Name);
        Assert.Single(matcher.Match([Fell]));
    }

    [Fact]
    public void PatternFromMessageMatchesTheLineAndSimilarOnes()
    {
        string pattern = TriggerMatcher.PatternFromMessage("Quethrosar hit a goblin (x2) for 345 points of damage.", "Quethrosar");
        Assert.Equal(@"^{C} hit a goblin \(x\d+\) for \d+ points of damage\.$", pattern);

        var matcher = new TriggerMatcher([new AlertTrigger { Pattern = pattern, Text = "hit" }], "Quethrosar");
        Assert.Single(matcher.Match(["[Tue Oct 27 12:00:05 2026] Quethrosar hit a goblin (x3) for 9 points of damage."]));
        Assert.Empty(matcher.Match(["[Tue Oct 27 12:00:05 2026] Xath hit a goblin (x3) for 9 points of damage."]));
    }

    [Fact]
    public void UnknownCharacterNameMatchesAnyName()
    {
        var matcher = new TriggerMatcher([FeignDeathFailed()], null);
        Assert.Single(matcher.Match(["[Tue Oct 27 12:00:06 2026] Xath has fallen to the ground."]));
    }

    [Fact]
    public void MatchedTemplatesAreDetachedFromEditsAndOtherAlerts()
    {
        var trigger = new AlertTrigger { Pattern = "fallen", Text = "original" };
        var matcher = new TriggerMatcher([trigger], "Que");
        var first = Assert.Single(matcher.Match([Fell]));
        trigger.Text = "edited";
        first.Trigger.Text = "changed result";
        var second = Assert.Single(matcher.Match([Fell]));
        Assert.Equal("original", second.Trigger.Text);
        Assert.Equal("Que", first.CharacterName);
    }

    [Fact]
    public void StunPresetMatchesOnlyPlayerTransitionsInLogOrder()
    {
        var matcher = new TriggerMatcher([new AlertTrigger
        {
            Pattern = @"^You are stunned!$",
            EndPattern = @"^You are no longer stunned\.$",
            Text = "STUNNED!",
        }], "Quethrosar");
        var alerts = matcher.Match(
        [
            "[Wed Oct 21 19:31:39 2026] You are stunned!",
            "[Wed Oct 21 19:31:39 2026] For a few heartbeats, further stuns will not take hold.",
            "[Wed Oct 21 19:31:40 2026] You can't cast spells while stunned!",
            "[Wed Oct 21 19:31:43 2026] You remain stunned, but another stun fails to take hold.",
            "[Wed Oct 21 19:31:46 2026] You are no longer stunned.",
            "You avoid the stunning blow.",
            "You resist a scareling pet's Stun!",
            "a goblin is stunned by scintillating colors.",
            "You say, 'You are stunned!'",
        ]);

        Assert.Equal([false, true], alerts.Select(alert => alert.IsEnd));
        Assert.Equal(7, (alerts[1].LogTime - alerts[0].LogTime).TotalSeconds);
        Assert.Empty(matcher.Errors);
    }

    [Fact]
    public void EndMatchersUseLiteralTextOrRegexAndEndTakesPriority()
    {
        var matcher = new TriggerMatcher(
        [
            new AlertTrigger
            {
                Simple = "status",
                EndSimple = "{C} status ended.",
                EndPattern = @"^status (?<state>done)$",
            },
        ], "Que");

        var alerts = matcher.Match(["status started", "QUE STATUS ENDED.", "status done", "status endedX"]);

        Assert.Equal([false, true, true, false], alerts.Select(alert => alert.IsEnd));
        Assert.Equal("done", alerts[2].Captures.Groups["state"].Value);
    }

    [Fact]
    public void InvalidEndRegexReportsErrorAndSkipsRuleUnlessEndTextWorks()
    {
        var matcher = new TriggerMatcher(
        [
            new AlertTrigger { Name = "bad", Simple = "start", EndPattern = "[" },
            new AlertTrigger { Name = "fallback", Simple = "start", EndPattern = "[", EndSimple = "end" },
        ], null);

        Assert.Equal(2, matcher.Errors.Count);
        Assert.All(matcher.Errors, error => Assert.Contains("End regex", error.Diagnostic));
        Assert.Equal(1, matcher.Count);
        Assert.Equal([false, true], matcher.Match(["start", "end"]).Select(alert => alert.IsEnd));
    }
}
