using System;
using Nitrous.Enums;
using Nitrous.Helpers;
using Nitrous.Managers;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public sealed class PowerResumeTests
{
    private static readonly DateTime SampleResumeUtc =
        new(2026, 12, 24, 14, 42, 8, 749, DateTimeKind.Utc);

    private const string HibernationXml =
        """
        <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'>
          <System>
            <Provider Name='Microsoft-Windows-Power-Troubleshooter' Guid='{cdc05e28-c449-49c6-b9d2-88cf761644df}'/>
            <EventID>1</EventID>
            <TimeCreated SystemTime='2026-12-24T14:42:09.7037544Z'/>
          </System>
          <EventData>
            <Data Name='SleepTime'>2026-12-24T13:21:13.9887605Z</Data>
            <Data Name='WakeTime'>2026-12-24T14:42:08.7492259Z</Data>
            <Data Name='BiosInitDuration'>3903</Data>
            <Data Name='HiberReadDuration'>2079</Data>
            <Data Name='TargetState'>5</Data>
            <Data Name='EffectiveState'>5</Data>
          </EventData>
        </Event>
        """;

    private const string SleepXml =
        """
        <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'>
          <System>
            <Provider Name='Microsoft-Windows-Power-Troubleshooter' Guid='{cdc05e28-c449-49c6-b9d2-88cf761644df}'/>
            <EventID>1</EventID>
            <TimeCreated SystemTime='2026-12-24T14:42:09.0000000Z'/>
          </System>
          <EventData>
            <Data Name='WakeTime'>2026-12-24T14:42:08.7492259Z</Data>
            <Data Name='HiberReadDuration'>0</Data>
            <Data Name='TargetState'>4</Data>
            <Data Name='EffectiveState'>4</Data>
          </EventData>
        </Event>
        """;

    [Fact]
    public void Classify_RealHibernationXml_ReturnsHibernation()
    {
        var kind = PowerResumeDetector.ClassifyPowerTroubleshooterXml(
            HibernationXml,
            SampleResumeUtc,
            TimeSpan.FromMinutes(2));

        Assert.Equal(PowerResumeKind.Hibernation, kind);
    }

    [Fact]
    public void Classify_SleepXml_ReturnsSleep()
    {
        var kind = PowerResumeDetector.ClassifyPowerTroubleshooterXml(
            SleepXml,
            SampleResumeUtc,
            TimeSpan.FromMinutes(2));

        Assert.Equal(PowerResumeKind.Sleep, kind);
    }

    [Fact]
    public void Classify_PositiveHiberReadDuration_ReturnsHibernationEvenWithEffectiveState4()
    {
        const string xml =
            """
            <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'>
              <System>
                <TimeCreated SystemTime='2026-12-24T14:42:09Z'/>
              </System>
              <EventData>
                <Data Name='WakeTime'>2026-12-24T14:42:08Z</Data>
                <Data Name='HiberReadDuration'>1500</Data>
                <Data Name='TargetState'>4</Data>
                <Data Name='EffectiveState'>4</Data>
              </EventData>
            </Event>
            """;

        var kind = PowerResumeDetector.ClassifyPowerTroubleshooterXml(
            xml,
            SampleResumeUtc,
            TimeSpan.FromMinutes(2));

        Assert.Equal(PowerResumeKind.Hibernation, kind);
    }

    [Theory]
    [InlineData(5, nameof(PowerResumeKind.Hibernation))]
    [InlineData(4, nameof(PowerResumeKind.Sleep))]
    [InlineData(3, nameof(PowerResumeKind.Sleep))]
    [InlineData(2, nameof(PowerResumeKind.Sleep))]
    public void Classify_MissingEffectiveState_FallsBackToTargetState(int targetState, string expectedName)
    {
        var expected = Enum.Parse<PowerResumeKind>(expectedName);
        var xml =
            $$"""
            <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'>
              <System>
                <TimeCreated SystemTime='2026-12-24T14:42:09Z'/>
              </System>
              <EventData>
                <Data Name='WakeTime'>2026-12-24T14:42:08Z</Data>
                <Data Name='TargetState'>{{targetState}}</Data>
              </EventData>
            </Event>
            """;

        var kind = PowerResumeDetector.ClassifyPowerTroubleshooterXml(
            xml,
            SampleResumeUtc,
            TimeSpan.FromMinutes(2));

        Assert.Equal(expected, kind);
    }

    [Fact]
    public void Classify_MissingWakeTime_FallsBackToTimeCreated()
    {
        const string xml =
            """
            <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'>
              <System>
                <TimeCreated SystemTime='2026-12-24T14:42:20Z'/>
              </System>
              <EventData>
                <Data Name='EffectiveState'>5</Data>
              </EventData>
            </Event>
            """;

        var kind = PowerResumeDetector.ClassifyPowerTroubleshooterXml(
            xml,
            SampleResumeUtc,
            TimeSpan.FromMinutes(2));

        Assert.Equal(PowerResumeKind.Hibernation, kind);
    }

    [Fact]
    public void Classify_StaleTimestamp_ReturnsUnknown()
    {
        var kind = PowerResumeDetector.ClassifyPowerTroubleshooterXml(
            HibernationXml,
            SampleResumeUtc.AddMinutes(5),
            TimeSpan.FromMinutes(2));

        Assert.Equal(PowerResumeKind.Unknown, kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("<not valid xml")]
    [InlineData("<!DOCTYPE foo [<!ENTITY xxe 'bad'>]><Event/>")]
    public void Classify_NullEmptyMalformedOrDtd_ReturnsUnknown(string? xml)
    {
        var kind = PowerResumeDetector.ClassifyPowerTroubleshooterXml(
            xml,
            SampleResumeUtc,
            TimeSpan.FromMinutes(2));

        Assert.Equal(PowerResumeKind.Unknown, kind);
    }

    [Fact]
    public void ReadLatestPowerTroubleshooterXml_DoesNotThrow()
    {
        var xml = PowerResumeDetector.ReadLatestPowerTroubleshooterXml();
        Assert.True(xml is null || xml.Contains("Event", StringComparison.Ordinal));
    }

    [Fact]
    public void ChooseResumeScene_AppRuleOwnsAnything_ReturnsNone()
    {
        var choice = TrayApplication.ChooseResumeScene(
            autoSwitchEnabled: true,
            appRuleOwnsAnything: true,
            wasOnAcPower: true,
            isOnline: true,
            activeSceneId: "manual",
            autoSwitchSceneId: "daily",
            activeSceneExists: true);

        Assert.Equal(TrayApplication.ResumeSceneChoice.None, choice);
    }

    [Fact]
    public void ChooseResumeScene_AutoSwitchSameSourceAndSameScene_ReturnsAutoSwitch()
    {
        var choice = TrayApplication.ChooseResumeScene(
            autoSwitchEnabled: true,
            appRuleOwnsAnything: false,
            wasOnAcPower: true,
            isOnline: true,
            activeSceneId: "daily",
            autoSwitchSceneId: "daily",
            activeSceneExists: true);

        Assert.Equal(TrayApplication.ResumeSceneChoice.AutoSwitch, choice);
    }

    [Fact]
    public void ChooseResumeScene_AutoSwitchSameSourceDifferentExistingManualScene_ReturnsActiveScene()
    {
        var choice = TrayApplication.ChooseResumeScene(
            autoSwitchEnabled: true,
            appRuleOwnsAnything: false,
            wasOnAcPower: true,
            isOnline: true,
            activeSceneId: "manual",
            autoSwitchSceneId: "daily",
            activeSceneExists: true);

        Assert.Equal(TrayApplication.ResumeSceneChoice.ActiveScene, choice);
    }

    [Fact]
    public void ChooseResumeScene_AutoSwitchSameSourceDeletedActiveScene_ReturnsAutoSwitch()
    {
        var choice = TrayApplication.ChooseResumeScene(
            autoSwitchEnabled: true,
            appRuleOwnsAnything: false,
            wasOnAcPower: true,
            isOnline: true,
            activeSceneId: "deleted",
            autoSwitchSceneId: "daily",
            activeSceneExists: false);

        Assert.Equal(TrayApplication.ResumeSceneChoice.AutoSwitch, choice);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ChooseResumeScene_AutoSwitchSourceChanged_ReturnsAutoSwitch(bool wasAc, bool isAc)
    {
        var choice = TrayApplication.ChooseResumeScene(
            autoSwitchEnabled: true,
            appRuleOwnsAnything: false,
            wasOnAcPower: wasAc,
            isOnline: isAc,
            activeSceneId: "manual",
            autoSwitchSceneId: "auto",
            activeSceneExists: true);

        Assert.Equal(TrayApplication.ResumeSceneChoice.AutoSwitch, choice);
    }

    [Fact]
    public void ChooseResumeScene_AutoSwitchOffWithExistingActiveScene_ReturnsActiveScene()
    {
        var choice = TrayApplication.ChooseResumeScene(
            autoSwitchEnabled: false,
            appRuleOwnsAnything: false,
            wasOnAcPower: true,
            isOnline: false,
            activeSceneId: "manual",
            autoSwitchSceneId: null,
            activeSceneExists: true);

        Assert.Equal(TrayApplication.ResumeSceneChoice.ActiveScene, choice);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("deleted", false)]
    public void ChooseResumeScene_AutoSwitchOffWithoutExistingActiveScene_ReturnsNone(string? activeId, bool exists)
    {
        var choice = TrayApplication.ChooseResumeScene(
            autoSwitchEnabled: false,
            appRuleOwnsAnything: false,
            wasOnAcPower: true,
            isOnline: true,
            activeSceneId: activeId,
            autoSwitchSceneId: null,
            activeSceneExists: exists);

        Assert.Equal(TrayApplication.ResumeSceneChoice.None, choice);
    }

    [Fact]
    public void ResolveReassertProfile_AppRuleWinsOverActiveSceneAndBase()
    {
        var scene = new Scene { Id = "manual", Name = "Manual", SetProfile = true, Profile = PowerProfile.Quiet };
        var result = TrayApplication.ResolveReassertProfile(PowerProfile.Turbo, scene, PowerProfile.Balanced);
        Assert.Equal(PowerProfile.Turbo, result);
    }

    [Fact]
    public void ResolveReassertProfile_ActiveSceneWithSetProfileWinsOverBase()
    {
        var scene = new Scene { Id = "manual", Name = "Manual", SetProfile = true, Profile = PowerProfile.Quiet };
        var result = TrayApplication.ResolveReassertProfile(null, scene, PowerProfile.Performance);
        Assert.Equal(PowerProfile.Quiet, result);
    }

    [Fact]
    public void ResolveReassertProfile_ActiveSceneWithoutSetProfileFallsBackToBase()
    {
        var scene = new Scene { Id = "manual", Name = "Manual", SetProfile = false, Profile = PowerProfile.Quiet };
        var result = TrayApplication.ResolveReassertProfile(null, scene, PowerProfile.Performance);
        Assert.Equal(PowerProfile.Performance, result);
    }

    [Fact]
    public void ResolveReassertProfile_ManualSceneWinsOverAutoSwitchBase()
    {
        // AutoSwitch base is Balanced; a manual Gaming scene on Turbo must win in the tray menu.
        var scene = new Scene { Id = "gaming", Name = "Gaming", SetProfile = true, Profile = PowerProfile.Turbo };
        var result = TrayApplication.ResolveReassertProfile(null, scene, PowerProfile.Balanced);
        Assert.Equal(PowerProfile.Turbo, result);
    }

    [Fact]
    public void ResolveReassertProfile_NullActiveSceneFallsBackToBase()
    {
        var result = TrayApplication.ResolveReassertProfile(null, null, PowerProfile.Balanced);
        Assert.Equal(PowerProfile.Balanced, result);
    }
}
