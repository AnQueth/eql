using EqLog.Core.Triggers;
using Xunit;

namespace EqLog.Overlay.Tests;

public sealed class TriggerPresentationTests
{
    [Theory]
    [InlineData("{C}: FD broken by $1", "Que: FD broken by a spell hit you")]
    [InlineData("Tell from ${who}", "Tell from Que")]
    [InlineData("$& / $$", "Que: a spell hit you / $")]
    [InlineData("", "Que: a spell hit you")]
    [InlineData("  ", "Que: a spell hit you")]
    public void Format_AppliesCaptureAndCharacterTemplatesOnlyInPresentation(string template, string expected)
    {
        var matcher = new TriggerMatcher([new AlertTrigger { Pattern = @"^(?<who>\w+): (.+)$", Text = template }], "Que");
        var alert = Assert.Single(matcher.Match(["Que: a spell hit you"]));
        var result = TriggerPresentation.Format(alert);
        Assert.Equal(expected, result.Text);
        Assert.Null(result.Error);
    }

    [Fact]
    public void CompileError_AddsDisplayIdentityToTheDiagnostic()
    {
        Assert.Equal("bad: diagnostic", TriggerPresentation.CompileError(new("bad", "[", "diagnostic")));
        Assert.Equal("[: diagnostic", TriggerPresentation.CompileError(new("", "[", "diagnostic")));
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("broken")]
    [InlineData("dirge")]
    [InlineData("stun")]
    public void AddOrFindPreset_AddsOnceAndKeepsExistingCustomizedRule(string presetName)
    {
        AlertTrigger MakePreset()
        {
            return presetName switch
            {
                "failed" => AlertTriggerPresets.FeignDeathFailed(),
                "broken" => AlertTriggerPresets.FeignDeathBroken(),
                "dirge" => AlertTriggerPresets.Dirge(),
                "stun" => AlertTriggerPresets.Stun(),
                _ => throw new ArgumentOutOfRangeException(nameof(presetName)),
            };
        }

        var triggers = new List<AlertTrigger>();
        var added = MainWindow.AddOrFindPreset(triggers, MakePreset());
        added.Name = "Customized";
        added.Enabled = false;
        var selected = MainWindow.AddOrFindPreset(triggers, MakePreset());

        Assert.Same(added, selected);
        Assert.Single(triggers);
        Assert.Equal("Customized", selected.Name);
        Assert.False(selected.Enabled);
    }

    [Fact]
    public void AddOrFindPreset_DifferentEndConditionCreatesAnotherRule()
    {
        var original = AlertTriggerPresets.Stun();
        original.EndPattern = "another end";
        var triggers = new List<AlertTrigger> { original };

        var added = MainWindow.AddOrFindPreset(triggers, AlertTriggerPresets.Stun());

        Assert.Equal(2, triggers.Count);
        Assert.NotSame(original, added);
    }
}
