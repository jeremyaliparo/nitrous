using System.Linq;
using Nitrous.Localization;
using Nitrous.Managers;
using Xunit;

namespace Nitrous.Tests;

public sealed class SceneBoostNameTests
{
    [Fact]
    public void CanonicalBoostModeName_MapsKnownValueAndKeepsUnknownLabel()
    {
        Assert.Equal("Aggressive", CpuPowerManager.CanonicalBoostModeName(2, "Агрессивный"));
        Assert.Equal("Custom boost", CpuPowerManager.CanonicalBoostModeName(99, "Custom boost"));
    }

    [Fact]
    public void BoostModeDisplayName_LocalizesKnownValueFromStoredName()
    {
        Loc.UseLanguage("ru");
        try
        {
            var display = CpuPowerManager.BoostModeDisplayName(2, "Агрессивный");
            Assert.Equal(Loc.T("Aggressive"), display);
            Assert.NotEqual("Aggressive", display);
        }
        finally
        {
            Loc.UseLanguage("en");
        }
    }

    [Fact]
    public void Summary_UsesLocalizedBoostNameForKnownValue()
    {
        Loc.UseLanguage("en");
        try
        {
            var scene = new Scene
            {
                Name = "Gaming",
                SetCpu = true,
                CpuBoost = 2,
                CpuBoostName = "Агрессивный"
            };

            Assert.Contains("CPU Aggressive", scene.Summary);
        }
        finally
        {
            Loc.UseLanguage("en");
        }
    }

    [Fact]
    public void Sanitize_CanonicalizesKnownValueAndKeepsUnknownLabel()
    {
        var scenes = SceneStore.Sanitize(
        [
            new Scene { Name = "Known", CpuBoost = 2, CpuBoostName = "Агрессивный" },
            new Scene { Name = "Unknown", CpuBoost = 99, CpuBoostName = "Custom boost" }
        ]);

        Assert.Equal("Aggressive", scenes.Single(scene => scene.Name == "Known").CpuBoostName);
        Assert.Equal("Custom boost", scenes.Single(scene => scene.Name == "Unknown").CpuBoostName);
    }
}
