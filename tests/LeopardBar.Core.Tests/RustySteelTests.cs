using System.Text;
using System.Text.Json;
using LeopardBar.Core.Audio;
using LeopardBar.Core.Settings;
using Xunit;

namespace LeopardBar.Core.Tests;

public class RustySteelTests
{
    [Theory]
    [InlineData("""{"output":"main","outputs":[[1,"game"],[3,"chat"],[4,"media"]]}""", "media")]
    [InlineData("""{"output":"main","outputs":[[3,"chat"],[1,"game"]]}""", "game")]
    [InlineData("""{"output":"main","outputs":[[3,"chat"]]}""", "main")]
    [InlineData("""{"output":"main","outputs":[]}""", "main")]
    [InlineData("""{"output":"main","outputs":[[4,null],["4","x"],[4],7]}""", "main")]
    [InlineData("""{"output":null,"outputs":[]}""", null)]
    [InlineData("null", null)]
    public void ActiveOutputPrefersMediaThenGameThenMain(string sound, string? expected) =>
        Assert.Equal(expected, RustySteelParser.ActiveOutput(Encoding.UTF8.GetBytes(
            """{"type":"status","status":{"version":"0.3.5","sound":""" + sound + "}}\n")));

    [Theory]
    [InlineData("""{"type":"error","message":"no"}""")]
    [InlineData("""{"type":"status","status":null}""")]
    [InlineData("[]")]
    [InlineData("{nope")]
    public void OtherAnswersAreJsonErrors(string line) =>
        Assert.ThrowsAny<JsonException>(() => RustySteelParser.ActiveOutput(Encoding.UTF8.GetBytes(line)));

    [Fact]
    public void SavedSonarBecomesAutoOnlyOnce()
    {
        string path = Path.Combine(Path.GetTempPath(), "lb-migrate-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, """{"brightness": 80, "theme": "mytheme", "audioSource": "sonar"}""");
            AgentSettings migrated = AgentSettings.Load(_ => { }, path);
            Assert.Equal("auto", migrated.AudioSource);
            Assert.Equal(80, migrated.Brightness);
            Assert.Equal("mytheme", migrated.Theme);
            Assert.Contains("\"audioSource\": \"auto\"", File.ReadAllText(path), StringComparison.Ordinal);

            // Chosen again by the user, even through a client that does not know the version key.
            new AgentSettings { AudioSource = "sonar" }.Save(path);
            Assert.Equal("sonar", AgentSettings.Load(_ => { }, path).AudioSource);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void OtherSavedSourcesAreNotMigrated()
    {
        string path = Path.Combine(Path.GetTempPath(), "lb-migrate-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, """{"audioSource": "windows"}""");
            Assert.Equal("windows", AgentSettings.Load(_ => { }, path).AudioSource);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
