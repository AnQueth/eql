using System.Text;
using EqLog.Application.Sessions;
using EqLog.Infrastructure.GameFiles;

namespace EqLog.Infrastructure.Tests;

public sealed class LogHistorySourceTests
{
    [Fact]
    public async Task DiscoversDurationEffectsFromClientMessagesWithoutDroppingAmbiguityCandidates()
    {
        string root = Path.Combine(Path.GetTempPath(), "EqLog-effects-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Logs"));
        string namesPath = Path.Combine(root, "spells_us.txt");
        string messagesPath = Path.Combine(root, "spells_us_str.txt");
        string logPath = Path.Combine(root, "Logs", "selected.txt");
        try
        {
            await File.WriteAllTextAsync(namesPath,
                "1^Amplification^0^0^0^0^0^0^0^0^0^6^5\n" +
                "2^Instant^0^0^0^0^0^0^0^0^0^0^0\n" +
                "3^Other rank^0^0^0^0^0^0^0^0^0^5^2\n");
            await File.WriteAllTextAsync(messagesPath,
                "#SPELLINDEX^CASTERMETXT^CASTEROTHERTXT^CASTEDMETXT^CASTEDOTHERTXT^SPELLGONE^\n" +
                "1^^^Your voice booms.^^^\n2^^^Shared.^^Instant fades.^\n3^^^Shared.^^Other fades.^\n");
            var source = new SpellEffectSource();
            var catalog = await source.ReadAsync(Path.Combine(root, "Logs", "selected.txt"), CancellationToken.None);
            Assert.Null(catalog.Notice);
            Assert.Equal(3, catalog.Effects.Count);
            var amplification = Assert.Single(catalog.Effects, effect => effect.Name == "Amplification");
            Assert.Equal("Your voice booms.", amplification.Received);
            Assert.Null(amplification.Fade);
            Assert.True(amplification.HasDuration);
            Assert.False(Assert.Single(catalog.Effects, effect => effect.Name == "Instant").HasDuration);
            Assert.Equal(2, catalog.Effects.Count(effect => effect.Received == "Shared."));
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                source.ReadAsync(Path.Combine(root, "Logs", "selected.txt"), canceled.Token));
            await File.WriteAllTextAsync(messagesPath, "invalid client metadata\n");
            catalog = await source.ReadAsync(logPath, CancellationToken.None);
            Assert.IsType<InvalidDataException>(catalog.Error);
            Assert.Contains("unavailable", catalog.Notice);
            await File.WriteAllTextAsync(logPath,
                "[Wed Oct 21 17:07:04 2026] Rizlona's embers pulse through your body.\n" +
                "[Wed Oct 21 17:07:05 2026] You hit a goblin for 100 points of fire damage by Fire.\n");
            var history = await new SpellDamageHistory(new LogHistorySource(), source)
                .ReadAsync(logPath, "Que", _ => { }, CancellationToken.None);
            Assert.Single(history.Events);
            Assert.Equal(RizlonaState.Active, Assert.Single(history.RizlonaStates!));
            Assert.IsType<InvalidDataException>(history.EffectError);
            Assert.Contains("unavailable", history.EffectNotice);
            File.Delete(messagesPath);
            catalog = await source.ReadAsync(Path.Combine(root, "Logs", "selected.txt"), CancellationToken.None);
            Assert.Empty(catalog.Effects);
            Assert.Contains("Additional effect discovery", catalog.Notice);
        }
        finally
        {
            File.Delete(namesPath);
            File.Delete(messagesPath);
            File.Delete(logPath);
            Directory.Delete(Path.Combine(root, "Logs"));
            Directory.Delete(root);
        }
    }

    [Fact]
    public async Task ReadsLatin1CompleteLinesAcrossBuffersAndStopsAtInitialLength()
    {
        string path = Path.GetTempFileName();
        try
        {
            string longLine = new('x', 70000);
            string text = "caf\u00e9\r\n" + longLine + "\r\nsame\nsame\npartial";
            await File.WriteAllBytesAsync(path, Encoding.Latin1.GetBytes(text));
            var lines = new List<string>();
            var updates = new List<TailProgress>();
            var source = new LogHistorySource();

            await source.ReadAsync(path, batch => lines.AddRange(batch), progress =>
            {
                if (updates.Count == 0)
                {
                    File.AppendAllText(path, "\nappended\n", Encoding.Latin1);
                }
                updates.Add(progress);
            }, CancellationToken.None);

            Assert.Equal(["caf\u00e9", longLine, "same", "same"], lines);
            Assert.True(updates[^1].CaughtUp);
            Assert.Equal(4, updates[^1].LinesRead);
            Assert.Equal(Encoding.Latin1.GetByteCount(text), updates[^1].BytesRead);
            Assert.Equal(updates[^1].TotalBytes, updates[^1].BytesRead);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("line\n")]
    public async Task CancellationAndReadErrorsPropagate(string text)
    {
        string path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, text);
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            var source = new LogHistorySource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                source.ReadAsync(path, _ => { }, _ => { }, cancellation.Token));
            File.Delete(path);
            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                source.ReadAsync(path, _ => { }, _ => { }, CancellationToken.None));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
