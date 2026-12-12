using System.Globalization;
using System.Text;
using EqLog.Application.Sessions;

namespace EqLog.Infrastructure.GameFiles;

public sealed class SpellEffectSource : ISpellEffectSource
{
    public async Task<SpellEffectCatalog> ReadAsync(string logPath, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadCatalogAsync(logPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new([], "Additional effect discovery is unavailable: " + error.Message +
                " Damage history and the built-in Rizlona rule remain available.", error);
        }
    }

    private static async Task<SpellEffectCatalog> ReadCatalogAsync(string logPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? root = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(logPath)));
        string namesPath = Path.Combine(root ?? "", "spells_us.txt");
        string messagesPath = Path.Combine(root ?? "", "spells_us_str.txt");
        if (!File.Exists(namesPath) || !File.Exists(messagesPath))
        {
            return new([], "Additional effect discovery needs spells_us.txt and spells_us_str.txt in the game folder above Logs.");
        }
        var names = new Dictionary<int, (string Name, bool HasDuration)>();
        using (var reader = new StreamReader(namesPath, Encoding.Latin1))
        {
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                var fields = line.Split('^');
                if (fields.Length > 12 && int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) &&
                    int.TryParse(fields[11], NumberStyles.Integer, CultureInfo.InvariantCulture, out int formula) &&
                    !string.IsNullOrWhiteSpace(fields[1]))
                {
                    names[id] = (fields[1], formula != 0);
                }
            }
        }
        var effects = new List<SpellEffectDefinition>();
        using (var reader = new StreamReader(messagesPath, Encoding.Latin1))
        {
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                var fields = line.Split('^');
                if (fields.Length > 5 && int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) &&
                    names.TryGetValue(id, out var spell) && !string.IsNullOrWhiteSpace(fields[3]))
                {
                    effects.Add(new(spell.Name, fields[3], string.IsNullOrWhiteSpace(fields[5]) ? null : fields[5],
                        spell.HasDuration));
                }
            }
        }
        if (effects.Count == 0)
        {
            throw new InvalidDataException("Client spell files contain no usable received-effect definitions.");
        }
        return new(effects.Distinct().ToArray());
    }
}
