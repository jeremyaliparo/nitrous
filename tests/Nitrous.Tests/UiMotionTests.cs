using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using Nitrous.Localization;
using Nitrous.Ui;
using Xunit;
using Size = System.Windows.Size;

namespace Nitrous.Tests;

/// <summary>
/// Unit tests ported from Argus's <c>src-gpui/src/frontend/icon_motion.rs</c>, plus checks that the
/// dedicated ANIMATIONS section and all four controls appear once on both dashboards.
/// </summary>
public sealed class UiMotionTests
{
    private static bool IsAtRest(IconPose pose) =>
        Math.Abs(pose.ScaleX - 1.0) < 1e-4 &&
        Math.Abs(pose.ScaleY - 1.0) < 1e-4 &&
        Math.Abs(pose.AngleDegrees) < 1e-4 &&
        Math.Abs(pose.OffsetX) < 1e-4 &&
        Math.Abs(pose.OffsetY) < 1e-4 &&
        pose.Opacity > 0.9999;

    private static XDocument LoadEmbeddedXaml(string resourceName)
    {
        using var stream = typeof(UiMotionTests).Assembly.GetManifestResourceStream(resourceName);
        Assert.NotNull(stream);
        return XDocument.Load(stream!);
    }

    [Fact]
    public void EveryIconMotionEndsAtRestAndStaysBounded()
    {
        var all = new[]
        {
            IconMotionSpec.Spin(-60.0),
            IconMotionSpec.Spin(360.0),
            IconMotionSpec.Swing(-18.0),
            IconMotionSpec.Nudge(2.0, 0.0),
            IconMotionSpec.Nudge(1.5, -1.5),
            IconMotionSpec.Pop,
            IconMotionSpec.Blink,
            IconMotionSpec.Enter
        };

        foreach (var spec in all)
        {
            Assert.Equal(IconPose.Rest, spec.EvaluatePose(1.0));
            Assert.Equal(IconPose.Rest, spec.EvaluatePose(1.5));
            Assert.InRange(spec.DurationMs, 100, 700);

            var last = spec.EvaluatePose(0.995);
            Assert.True(Math.Abs(last.ScaleX - 1.0) < 0.02, $"{spec} ScaleX={last.ScaleX}");
            Assert.True(Math.Abs(last.ScaleY - 1.0) < 0.02, $"{spec} ScaleY={last.ScaleY}");
            Assert.True(Math.Abs(last.AngleDegrees) < 1.8, $"{spec} Angle={last.AngleDegrees}");
            Assert.True(Math.Abs(last.OffsetX) < 0.1 && Math.Abs(last.OffsetY) < 0.1,
                $"{spec} Offset=({last.OffsetX}, {last.OffsetY})");
            Assert.True(last.Opacity > 0.99, $"{spec} Opacity={last.Opacity}");
        }
    }

    [Fact]
    public void ReturnMotionsStartAtRestAndNudgeStaysWithinTarget()
    {
        Assert.True(Math.Abs(IconMotionMath.ThereAndBack(0.0)) < 1e-5);
        Assert.True(IconMotionMath.ThereAndBack(0.2) > 0.9);

        foreach (var spec in new[] { IconMotionSpec.Swing(-18.0), IconMotionSpec.Nudge(2.0, 0.0), IconMotionSpec.Pop, IconMotionSpec.Blink })
            Assert.True(IsAtRest(spec.EvaluatePose(0.0)), $"{spec} did not start at rest");

        var nudge = IconMotionSpec.Nudge(2.0, -1.0);
        var maxX = 0.0;
        var minY = 0.0;
        for (var step = 0; step <= 100; step++)
        {
            var pose = nudge.EvaluatePose(step / 100.0);
            maxX = Math.Max(maxX, pose.OffsetX);
            minY = Math.Min(minY, pose.OffsetY);
        }

        Assert.True(maxX > 1.9 && maxX <= 2.0 + 1e-9, $"maxX={maxX}");
        Assert.True(minY < -0.95 && minY >= -1.0 - 1e-9, $"minY={minY}");
    }

    [Fact]
    public void SpinStartsAtSymmetryAngleAndMovesMonotonically()
    {
        var gear = IconMotionSpec.Spin(-60.0);
        var start = gear.EvaluatePose(0.0).AngleDegrees;
        Assert.True(Math.Abs(start + 60.0) < 1e-4, $"start={start}");

        var prev = start;
        for (var step = 1; step <= 100; step++)
        {
            var angle = gear.EvaluatePose(step / 100.0).AngleDegrees;
            Assert.True(angle >= prev - 1e-3, $"Non-monotonic spin: {angle} after {prev}");
            prev = angle;
        }

        Assert.True(IconMotionSpec.Spin(360.0).EvaluatePose(0.0).AngleDegrees > 359.9);
    }

    [Fact]
    public void IconsMapToExpectedArgusMotions()
    {
        Assert.Equal(IconMotionSpec.Spin(-60.0), IconMotionMath.SpecForKey("IconGear"));
        Assert.Equal(IconMotionSpec.Spin(-60.0), IconMotionMath.SpecForKey("NavSetIcon"));
        Assert.Equal(IconMotionSpec.Spin(90.0), IconMotionMath.SpecForKey("IconFan"));
        Assert.Equal(IconMotionSpec.Swing(-18.0), IconMotionMath.SpecForKey("IconPin"));
        Assert.Equal(IconMotionSpec.Swing(-18.0), IconMotionMath.SpecForKey("PinIcon"));
        Assert.Equal(IconMotionSpec.Nudge(0.0, 1.5), IconMotionMath.SpecForKey("IconKeyboard"));
        Assert.Equal(IconMotionSpec.Nudge(0.0, 1.5), IconMotionMath.SpecForKey("NavKeyboardIcon"));
        Assert.Equal(IconMotionSpec.Nudge(0.0, 2.0), IconMotionMath.SpecForKey("IconDownload"));
        Assert.Equal(IconMotionSpec.Pop, IconMotionMath.SpecForKey("IconDash"));
        Assert.Equal(IconMotionSpec.Pop, IconMotionMath.SpecForKey("UnknownIcon"));
    }

    [Theory]
    [InlineData("Nitrous.Tests.NitrousDashboard.xaml", "TogPageTransitions", "TogIconAnimations")]
    [InlineData("Nitrous.Tests.DesktopSetupPage.xaml", "TogThemeTransitions", "TogThemeIconAnim")]
    public void AnimationsCardAndAllFourControlsAppearExactlyOnce(
        string resource,
        string transitionsToggle,
        string iconsToggle)
    {
        var doc = LoadEmbeddedXaml(resource);
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

        Assert.Single(doc.Descendants(), e =>
            ((string?)e.Attribute("Text") ?? "").Contains("S0678"));
        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "TextBlock" && ((string?)e.Attribute("Text") ?? "").Contains("S0680"));
        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "TextBlock" && ((string?)e.Attribute("Text") ?? "").Contains("S0682"));

        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "CheckBox" && (string?)e.Attribute(xaml + "Name") == transitionsToggle);
        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "CheckBox" && (string?)e.Attribute(xaml + "Name") == iconsToggle);
    }

    [Fact]
    public void AnimationsLocalizationKeysResolve()
    {
        Assert.Equal("ANIMATIONS", Loc.X("S0678"));
        foreach (var key in new[] { "S0679", "S0680", "S0681", "S0682", "S0683", "S0684", "S0685" })
        {
            var value = Loc.X(key);
            Assert.False(string.IsNullOrWhiteSpace(value), $"{key} is empty");
            Assert.NotEqual(key, value);
        }
    }

    [Fact]
    public void WindowFadeShowAndHideCurvesMatchArgusInvariants()
    {
        var showDuration = WindowFadeMath.ComputeDurationMs(0, 255, showing: true);
        Assert.Equal(WindowFadeMath.ShowDurationMs, showDuration, precision: 6);
        var (showStart, showStartDone) = WindowFadeMath.SampleAlpha(0, 255, true, 0.0, showDuration);
        Assert.Equal(0, showStart);
        Assert.False(showStartDone);
        var (showMid, showMidDone) = WindowFadeMath.SampleAlpha(0, 255, true, 90.0, showDuration);
        Assert.InRange(showMid, 210, 235);
        Assert.False(showMidDone);
        Assert.Equal((255, true), WindowFadeMath.SampleAlpha(0, 255, true, showDuration, showDuration));

        var hideDuration = WindowFadeMath.ComputeDurationMs(255, 0, showing: false);
        Assert.Equal(WindowFadeMath.HideDurationMs, hideDuration, precision: 6);
        var (hideStart, hideStartDone) = WindowFadeMath.SampleAlpha(255, 0, false, 0.0, hideDuration);
        Assert.Equal(255, hideStart);
        Assert.False(hideStartDone);
        var (hideMid, _) = WindowFadeMath.SampleAlpha(255, 0, false, 70.0, hideDuration);
        Assert.InRange(hideMid, 180, 200);
        Assert.Equal((0, true), WindowFadeMath.SampleAlpha(255, 0, false, hideDuration, hideDuration));

        // Interrupted fade starts at current alpha and takes proportional time.
        var resumeDuration = WindowFadeMath.ComputeDurationMs(hideMid, 255, showing: true);
        Assert.True(resumeDuration > 0.0 && resumeDuration < showDuration);
        var (resumeStart, _) = WindowFadeMath.SampleAlpha(hideMid, 255, true, 0.0, resumeDuration);
        Assert.Equal(hideMid, resumeStart);
        Assert.Equal((255, true), WindowFadeMath.SampleAlpha(hideMid, 255, true, resumeDuration + 5.0, resumeDuration));
    }

    [Theory]
    [InlineData("Nitrous.Tests.NitrousDashboard.xaml", "TogWindowTransitions")]
    [InlineData("Nitrous.Tests.DesktopSetupPage.xaml", "TogThemeWindowTransitions")]
    public void WindowTransitionsToggleAppearsExactlyOnceInBothDashboards(string resource, string toggleName)
    {
        var doc = LoadEmbeddedXaml(resource);
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "TextBlock" && ((string?)e.Attribute("Text") ?? "").Contains("S0684"));
        Assert.Single(doc.Descendants(), e =>
            e.Name.LocalName == "CheckBox" && (string?)e.Attribute(xaml + "Name") == toggleName);
    }

    [Fact]
    public void ToggleCheckedBeforeTemplateAppliedShowsOnAfterLayout()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // Pack-URI resource load is unavailable in the test host (no WPF Application
                // registers the pack scheme), so build the real ToggleSwitch template's parts.
                string xaml =
                    "<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"" +
                    " xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" TargetType=\"{x:Type CheckBox}\">" +
                    "<Grid Background=\"Transparent\">" +
                    "<Border x:Name=\"TrackOn\" Opacity=\"0\"/>" +
                    "<Grid x:Name=\"Knob\"><Grid.RenderTransform><TranslateTransform x:Name=\"KnobShift\"/></Grid.RenderTransform>" +
                    "<Border x:Name=\"KnobOn\" Opacity=\"0\"/></Grid></Grid></ControlTemplate>";
                var template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
                var style = new Style(typeof(System.Windows.Controls.CheckBox));
                style.Setters.Add(new Setter(System.Windows.Controls.Control.TemplateProperty, template));
                var cb = new System.Windows.Controls.CheckBox { Style = style };
                ToggleKnobMotion.SetTravel(cb, 19);
                cb.IsChecked = true; // fires Checked before the template is applied (first reveal)
                cb.Measure(new Size(36, 19));
                cb.Arrange(new Rect(0, 0, 36, 19));

                var shift = Assert.IsType<TranslateTransform>(cb.Template!.FindName("KnobShift", cb));
                var trackOn = Assert.IsAssignableFrom<UIElement>(cb.Template.FindName("TrackOn", cb));
                var knobOn = Assert.IsAssignableFrom<UIElement>(cb.Template.FindName("KnobOn", cb));
                Assert.Equal(ToggleKnobMotion.GetTravel(cb), shift.X);
                Assert.Equal(1.0, trackOn.Opacity);
                Assert.Equal(1.0, knobOn.Opacity);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void CompactModernToggleUsesKnobShiftAndSlidingIndicatorsPresent()
    {
        var compact = LoadEmbeddedXaml("Nitrous.Tests.NitrousDashboard.xaml");
        var setup = LoadEmbeddedXaml("Nitrous.Tests.DesktopSetupPage.xaml");
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

        Assert.Single(compact.Descendants(), e => (string?)e.Attribute(xaml + "Name") == "KnobShift");
        Assert.Single(compact.Descendants(), e => (string?)e.Attribute(xaml + "Name") == "BottomNavIndicator");
        Assert.Contains(compact.Descendants().SelectMany(e => e.Attributes()), a =>
            a.Name.LocalName == "SlidingTrack.Mode" && a.Value == "BottomBar");
        Assert.Contains(setup.Descendants().SelectMany(e => e.Attributes()), a =>
            a.Name.LocalName == "SlidingTrack.Mode" && a.Value == "BottomBar");
    }

    [Fact]
    public void SlidingTrackRestoresIndicatorAfterParentCollapsedAndReopened()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            System.Windows.Interop.HwndSource? source = null;
            try
            {
                const int wsPopup = unchecked((int)0x80000000);
                const int wsVisible = 0x10000000;
                var parameters = new System.Windows.Interop.HwndSourceParameters("SlidingTrackTest")
                {
                    PositionX = -10000,
                    PositionY = -10000,
                    Width = 240,
                    Height = 60,
                    WindowStyle = wsPopup | wsVisible
                };
                source = new System.Windows.Interop.HwndSource(parameters);

                var tab1 = new System.Windows.Controls.RadioButton { Width = 80, Height = 30, GroupName = "G" };
                var tab2 = new System.Windows.Controls.RadioButton { Width = 80, Height = 30, GroupName = "G", IsChecked = true };
                var strip = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
                strip.Children.Add(tab1);
                strip.Children.Add(tab2);

                var border = new Border { Height = 34, Child = strip };
                SlidingTrack.SetMode(border, SlidingTrackMode.BottomBar);

                var page = new Grid { Width = 200, Height = 40 };
                page.Children.Add(border);
                source.RootVisual = page;

                PumpDispatcher(System.Windows.Threading.DispatcherPriority.Loaded);

                var host = Assert.IsType<Grid>(border.Child);
                var indicator = host.Children.OfType<Border>().Single();
                var shift = Assert.IsType<TranslateTransform>(indicator.RenderTransform);

                Assert.Equal(Visibility.Visible, indicator.Visibility);
                Assert.True(indicator.Width > 0, $"expected indicator.Width > 0, got {indicator.Width}");
                Assert.True(shift.X > 80, $"expected indicator over tab2 (X > 80), got {shift.X}");

                // Navigate away (collapse parent page) and return (make visible again).
                page.Visibility = Visibility.Collapsed;
                PumpDispatcher(System.Windows.Threading.DispatcherPriority.Loaded);

                page.Visibility = Visibility.Visible;
                Assert.Equal(Visibility.Visible, indicator.Visibility);
                Assert.True(indicator.Width > 0, $"expected immediate indicator.Width > 0, got {indicator.Width}");
                Assert.True(shift.X > 80, $"expected immediate indicator over tab2 (X > 80), got {shift.X}");

                PumpDispatcher(System.Windows.Threading.DispatcherPriority.Loaded);
                Assert.Equal(Visibility.Visible, indicator.Visibility);
                Assert.True(indicator.Width > 0, $"expected settled indicator.Width > 0, got {indicator.Width}");
                Assert.True(shift.X > 80, $"expected settled indicator over tab2 (X > 80), got {shift.X}");

                // A genuinely collapsed checked tab must still hide the indicator.
                tab2.Visibility = Visibility.Collapsed;
                page.Visibility = Visibility.Collapsed;
                PumpDispatcher(System.Windows.Threading.DispatcherPriority.Loaded);
                page.Visibility = Visibility.Visible;
                PumpDispatcher(System.Windows.Threading.DispatcherPriority.Loaded);
                Assert.Equal(Visibility.Collapsed, indicator.Visibility);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                source?.Dispose();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    private static void PumpDispatcher(System.Windows.Threading.DispatcherPriority priority)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            priority,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
}
