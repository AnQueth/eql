using EqLog.Application.Wiki;

namespace EqLog.Application.Tests;

public sealed class WikiLookupNameTests
{
    [Theory]
    [InlineData(" Handle ", "Bob", "EqLog-X", "Handle", WikiLookupNameSource.Entered)]
    [InlineData("", "Bob", "EqLog-X", "Bob", WikiLookupNameSource.Character)]
    [InlineData("10.0.0.1", null, "EqLog-X", "EqLog-X", WikiLookupNameSource.Install)]
    public void ResolvePrefersEnteredThenCharacterThenInstallName(string entered, string? character, string install,
        string expected, WikiLookupNameSource source)
    {
        Assert.Equal(new WikiLookupIdentity(expected, source), WikiLookupName.Resolve(entered, character, install));
    }

    [Fact]
    public void InstallNamesAreValidAndDistinct()
    {
        string first = WikiLookupName.CreateInstallName();
        Assert.Equal(first, WikiLookupName.Normalize(first));
        Assert.NotEqual(first, WikiLookupName.CreateInstallName());
    }
}
