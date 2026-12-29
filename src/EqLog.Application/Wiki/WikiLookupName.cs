using System.Globalization;
using System.Net;
using System.Text;

namespace EqLog.Application.Wiki;

public enum WikiLookupNameSource
{
    Entered,
    Character,
    Install,
}

/// <summary>The name that signs live lookups and where it came from.</summary>
public sealed record WikiLookupIdentity(string Name, WikiLookupNameSource Source);

/// <summary>Validates the player-chosen name that identifies signed EQLWiki lookups.</summary>
public static class WikiLookupName
{
    public const int MaxUtf8Bytes = 255;
    private const string InstallAlphabet = "ABCDEFGHJKMNPQRSTVWXYZ23456789";

    /// <summary>A unique name for this installation, used when the player has not entered one and no character is known.</summary>
    public static string CreateInstallName()
    {
        return "EqLog-" + System.Security.Cryptography.RandomNumberGenerator.GetString(InstallAlphabet, 10);
    }

    /// <summary>
    /// Picks the name that signs lookups: the entered name, otherwise the detected character, otherwise the install name.
    /// Returns null only when none of them is valid.
    /// </summary>
    public static WikiLookupIdentity? Resolve(string? entered, string? character, string? install)
    {
        if (Normalize(entered) is { } name)
        {
            return new(name, WikiLookupNameSource.Entered);
        }
        if (Normalize(character) is { } characterName)
        {
            return new(characterName, WikiLookupNameSource.Character);
        }
        if (Normalize(install) is { } installName)
        {
            return new(installName, WikiLookupNameSource.Install);
        }
        return null;
    }

    /// <summary>The trimmed name, or null when it is empty or not accepted by EQLWiki.</summary>
    public static string? Normalize(string? name)
    {
        if (Problem(name) is not null)
        {
            return null;
        }
        return name!.Trim();
    }

    /// <summary>Why the name cannot be used, or null when it is valid.</summary>
    public static string? Problem(string? name)
    {
        string trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            return "Enter a name to enable live EQLWiki lookups.";
        }
        if (Encoding.UTF8.GetByteCount(trimmed) > MaxUtf8Bytes)
        {
            return "Use a shorter name (at most 255 bytes).";
        }
        foreach (char c in trimmed)
        {
            var category = char.GetUnicodeCategory(c);
            if (category is UnicodeCategory.Control or UnicodeCategory.Format)
            {
                return "Remove control or formatting characters from the name.";
            }
        }
        if (!trimmed.Any(char.IsLetterOrDigit))
        {
            return "The name needs at least one letter or number.";
        }
        if (IPAddress.TryParse(trimmed, out _))
        {
            return "Use your handle, not an IP address.";
        }
        return null;
    }
}
