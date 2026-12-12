using System.Text.Json;
using EqLog.Application.Settings;
using EqLog.Core.Triggers;

namespace EqLog.Infrastructure.Tests;

public sealed class SettingsRepositoryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "eql-settings-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task LoadedAndRepeatedUnchangedSettingsAreNotRewritten()
    {
        Directory.CreateDirectory(_folder);
        string path = Path.Combine(_folder, "settings.json");
        await File.WriteAllTextAsync(path, """{"FontSize":19,"FutureSetting":true}""");
        var repository = new SettingsRepository(path);
        var settings = await repository.LoadAsync();
        var written = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, written);
        await repository.SaveAsync(settings.Snapshot());
        await repository.SaveAsync(settings.Snapshot());
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        settings.FontSize++;
        await repository.SaveAsync(settings.Snapshot());
        Assert.Equal(20, (await repository.LoadAsync()).FontSize);
        Assert.True(settings.ExtensionData!["FutureSetting"].GetBoolean());
    }

    [Fact]
    public async Task MissingDocumentAndRoundTripUseExistingFormat()
    {
        var repository = new SettingsRepository(Path.Combine(_folder, "settings.json"));
        Assert.NotNull(await repository.LoadAsync());
        await repository.SaveAsync(new()
        {
            FontSize = 19,
            LogPath = "log",
            SpellDamageEffects = new() { ["Amplification"] = new(true, "12.5") },
        });
        var loaded = await repository.LoadAsync();
        Assert.Equal(19, loaded.FontSize);
        Assert.Equal("log", loaded.LogPath);
        Assert.True(loaded.SpellDamageEffects["Amplification"].Selected);
        Assert.Equal("12.5", loaded.SpellDamageEffects["Amplification"].Seconds);
    }

    [Fact]
    public async Task DisplayScaleDefaultsForFreshAndExistingSettingsAndRoundTrips()
    {
        string path = Path.Combine(_folder, "settings.json");
        var repository = new SettingsRepository(path);
        Assert.Equal(1, (await repository.LoadAsync()).DisplayScale);

        Directory.CreateDirectory(_folder);
        await File.WriteAllTextAsync(path, """{"FontSize":15}""");
        repository = new SettingsRepository(path);
        var settings = await repository.LoadAsync();
        Assert.Equal(1, settings.DisplayScale);

        settings.DisplayScale = 1.35;
        await repository.SaveAsync(settings.Snapshot());
        var loaded = await repository.LoadAsync();
        Assert.Equal(1.35, loaded.DisplayScale);
        Assert.Equal(15, loaded.FontSize);
    }

    [Fact]
    public async Task FreshInstallStartsWithoutAlertTriggers()
    {
        var repository = new SettingsRepository(Path.Combine(_folder, "settings.json"));
        var fresh = await repository.LoadAsync();
        Assert.Empty(fresh.Triggers);

        await repository.SaveAsync(fresh.Snapshot());
        var loaded = await repository.LoadAsync();

        Assert.Empty(loaded.Triggers);
    }

    [Fact]
    public async Task PreviouslySavedDefaultRulesArePreserved()
    {
        string path = Path.Combine(_folder, "settings.json");
        var repository = new SettingsRepository(path);
        var settings = new AppSettings
        {
            Triggers =
            [
                new AlertTrigger { Name = "Feign Death failed", Pattern = @"^{C} has fallen to the ground\.$" },
                new AlertTrigger { Name = "Feign Death broken", Pattern = @"^You are no longer feigning death, because (.+)\.$" },
                new AlertTrigger
                {
                    Name = "DDD",
                    Pattern = @"^You hit .+ for \d+ points of magic damage by Denon's Desperate Dirge.*\.(?: \(Critical\))?$",
                    DelaySeconds = 15,
                },
            ],
        };
        settings.Triggers[0].Text = "Customized";
        await repository.SaveAsync(settings.Snapshot());

        var loaded = await new SettingsRepository(path).LoadAsync();

        Assert.Equal(["Feign Death failed", "Feign Death broken", "DDD"], loaded.Triggers.Select(trigger => trigger.Name));
        Assert.Equal("Customized", loaded.Triggers[0].Text);
        Assert.Equal(15, loaded.Triggers[2].DelaySeconds);
    }

    [Fact]
    public async Task StartStopFieldsRoundTripWithoutChangingExistingTimedRules()
    {
        Directory.CreateDirectory(_folder);
        string path = Path.Combine(_folder, "settings.json");
        await File.WriteAllTextAsync(path, """{"Triggers":[{"Name":"Timed","Simple":"hit","Seconds":3}]}""");
        var repository = new SettingsRepository(path);
        var settings = await repository.LoadAsync();
        var onlyTrigger = Assert.Single(settings.Triggers);
        Assert.True(string.IsNullOrEmpty(onlyTrigger.EndSimple));
        Assert.True(string.IsNullOrEmpty(onlyTrigger.EndPattern));
        var stun = new AlertTrigger
        {
            Name = "Stunned",
            Pattern = @"^You are stunned!$",
            EndPattern = @"^You are no longer stunned\.$",
            Text = "STUNNED!",
        };
        stun.EndSimple = "You are no longer stunned.";
        settings.Triggers.Add(stun);

        await repository.SaveAsync(settings.Snapshot());
        var loaded = await repository.LoadAsync();
        var matcher = new TriggerMatcher(loaded.Triggers, "Que");
        var alerts = matcher.Match(["hit", "You are stunned!", "You are no longer stunned."]);

        Assert.Equal([false, false, true], alerts.Select(alert => alert.IsEnd));
        Assert.Equal(3, alerts[0].Trigger.Seconds);
        Assert.Equal(stun.EndSimple, alerts[2].Trigger.EndSimple);
        Assert.Equal(stun.EndPattern, alerts[2].Trigger.EndPattern);
    }

    [Theory]
    [InlineData("""{"Triggers":[]}""")]
    [InlineData("""{"Triggers":[{"Name":"Custom","Simple":"my message"}]}""")]
    public async Task ExistingTriggerListsAreNotReplacedOrGivenAdditionalPresets(string json)
    {
        Directory.CreateDirectory(_folder);
        string path = Path.Combine(_folder, "settings.json");
        await File.WriteAllTextAsync(path, json);
        var repository = new SettingsRepository(path);

        var settings = await repository.LoadAsync();
        await repository.SaveAsync(settings.Snapshot());
        var loaded = await repository.LoadAsync();

        Assert.DoesNotContain(loaded.Triggers, trigger => trigger.Name == "DDD");
        Assert.DoesNotContain(loaded.Triggers, trigger => trigger.Name == "Feign Death failed");
        Assert.Equal(json.Contains("Custom") ? 1 : 0, loaded.Triggers.Count);
    }

    [Fact]
    public async Task SpellTimersKnownSpellsVisibility_DefaultsVisibleAndRoundTrips()
    {
        Directory.CreateDirectory(_folder);
        string path = Path.Combine(_folder, "settings.json");
        await File.WriteAllTextAsync(path, """{"FontSize":15}""");
        var repository = new SettingsRepository(path);

        var settings = await repository.LoadAsync();
        Assert.True(settings.SpellTimersShowKnownSpells);

        settings.SpellTimersShowKnownSpells = false;
        await repository.SaveAsync(settings.Snapshot());
        var hidden = await repository.LoadAsync();
        Assert.False(hidden.SpellTimersShowKnownSpells);
        Assert.Equal(15, hidden.FontSize);

        hidden.SpellTimersShowKnownSpells = true;
        await repository.SaveAsync(hidden.Snapshot());
        Assert.True((await repository.LoadAsync()).SpellTimersShowKnownSpells);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task MalformedDocumentThrowsAndIsNotReplaced(string text)
    {
        Directory.CreateDirectory(_folder);
        string path = Path.Combine(_folder, "settings.json");
        await File.WriteAllTextAsync(path, text);
        await Assert.ThrowsAsync<JsonException>(() => new SettingsRepository(path).LoadAsync());
        Assert.Equal(text, await File.ReadAllTextAsync(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, true);
        }
    }
}
