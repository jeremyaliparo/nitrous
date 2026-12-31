using System;
using Nitrous.Managers;
using Nitrous.Ui;
using Nitrous.Ui.Controls;
using Xunit;

namespace Nitrous.Tests;

public sealed class LightingTests
{
    [Fact]
    public void Zone_BeforeLoad_DoesNotThrow()
    {
        var section = new LightingSection();
        var zone = Record.Exception(() => section.Zone(0));
        Assert.Null(zone);
    }

    [Fact]
    public void EveryAllEffect_RoundTripsThroughSavedName()
    {
        foreach (var (name, effect) in LightingSection.AllEffects)
        {
            Assert.Equal(name, LightingSection.EffectName(effect));
            Assert.Equal(effect, AcerKeyboard.ParseEffect(name));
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
    public void OldEnumNames_StillParse(string saved, KeyboardEffect expected) =>
        Assert.Equal(expected, AcerKeyboard.ParseEffect(saved));

    [Theory]
    [InlineData(0.0, 1.0, 0.85, 0.55)]
    [InlineData(0.24, 0.0, 0.85, 0.55)]
    [InlineData(0.25, 0.40, 0.25, 0.40)]
    [InlineData(0.80, 0.60, 0.80, 0.60)]
    public void NeonPalette_ForcesVividBelowThresholdAndPreservesAbove(
        double saturation, double lightness, double expectedSat, double expectedLight)
    {
        Assert.Equal((expectedSat, expectedLight), KeyboardPreviewControl.NeonPalette(saturation, lightness));
    }

    [Theory]
    [InlineData(false, false, false, true, false)]
    [InlineData(true, true, false, true, false)]
    [InlineData(true, false, true, true, false)]
    [InlineData(true, false, false, false, false)]
    [InlineData(true, false, false, true, true)]
    public void ShouldRestoreBrightnessOnStartup_RequiresOptInNoControllerNoWorkerAndBrightness(
        bool enabled, bool hasController, bool workerRunning, bool brightnessAvailable, bool expected)
        => Assert.Equal(expected, LightingSync.ShouldRestoreBrightnessOnStartup(
            enabled, hasController, workerRunning, brightnessAvailable));

    [Fact]
    public void SpectrumAnalyzer_RespondsToLowFrequencySineWave()
    {
        var analyzer = new LightingSync.SpectrumAnalyzer();
        var samples = new float[LightingSync.SpectrumAnalyzer.Size];
        const int sampleRate = 48000;
        for (var i = 0; i < samples.Length; i++)
            samples[i] = 0.5f * MathF.Sin(2f * MathF.PI * 100f * i / sampleRate);

        var levels = new int[4];
        analyzer.Analyze(samples, sampleRate, sensitivity: 5, ceiling: 100, levels);

        Assert.True(levels[0] > 0);
        Assert.True(levels[0] > levels[3]);
        Assert.True(analyzer.Bass > 0f);
    }
}
