using Nitrous.Localization;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class SceneNameStabilityTests
{
    [Fact]
    public void Defaults_AreEnglishUnderRussian()
    {
        Loc.UseLanguage("ru");
        try
        {
            var scenes = SceneStore.Defaults();
            Assert.Equal("Quiet occasion", scenes[0].Name);
            Assert.Equal("Daily occasion", scenes[1].Name);
            Assert.Equal("Gaming occasion", scenes[2].Name);
        }
        finally
        {
            Loc.UseLanguage("en");
        }
    }

    [Theory]
    [InlineData("quiet-occasion", "Тихий случай", "Quiet occasion")]
    [InlineData("daily-occasion", "Повседневный случай", "Daily occasion")]
    [InlineData("gaming-occasion", "Игровой случай", "Gaming occasion")]
    [InlineData("daily-occasion", "Daily", "Daily")]
    [InlineData("quiet-occasion", "Battery", "Battery")]
    [InlineData("custom-id", "Повседневный случай", "Повседневный случай")]
    public void RepairDefaultSceneName_MapsOnlySeededTranslations(string id, string name, string expected)
    {
        Assert.Equal(expected, SceneStore.RepairDefaultSceneName(id, name));
    }

    [Fact]
    public void IsTranslationOf_RecognizesEnglishAndTranslationsOnly()
    {
        Assert.True(Loc.IsTranslationOf("Daily occasion", "Повседневный случай"));
        Assert.True(Loc.IsTranslationOf("Daily occasion", "Daily occasion"));
        Assert.False(Loc.IsTranslationOf("Daily occasion", "Daily"));
    }
}
