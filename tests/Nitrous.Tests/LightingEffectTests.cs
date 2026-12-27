using Nitrous.Managers;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public class LightingEffectTests
{
    [Fact]
    public void EveryAllEffect_RoundTripsThroughSavedName()
    {
        foreach (var (name, effect) in LightingSection.AllEffects)
        {
            Assert.Equal(name, LightingSection.EffectName(effect));
            Assert.Equal(effect, AcerKeyboard.ParseEffect(name));
            Assert.Equal(effect, AcerKeyboard.ParseEffect(LightingSection.EffectName(effect)));
        }
    }

    [Fact]
    public void EveryLogoEffect_RoundTripsThroughSavedName()
    {
        foreach (var (name, effect) in LightingSection.LogoEffects)
        {
            Assert.Equal(name, LightingSection.EffectName(effect));
            Assert.Equal(effect, AcerKeyboard.ParseEffect(name));
        }
    }

    [Fact]
    public void CanonicalNames_ForRenamedEffects()
    {
        Assert.Equal("Ripple", LightingSection.EffectName(KeyboardEffect.Shifting));
        Assert.Equal("Snake", LightingSection.EffectName(KeyboardEffect.Meteor));
        Assert.Equal("Disco", LightingSection.EffectName(KeyboardEffect.Twinkling));
    }

    [Theory]
    [InlineData("Shifting", KeyboardEffect.Shifting)]
    [InlineData("Meteor", KeyboardEffect.Meteor)]
    [InlineData("Twinkling", KeyboardEffect.Twinkling)]
    public void OldEnumNames_StillParse(string saved, KeyboardEffect expected)
    {
        Assert.Equal(expected, AcerKeyboard.ParseEffect(saved));
    }
}
