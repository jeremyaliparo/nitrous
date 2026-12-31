using System;
using System.Drawing;
using System.Linq;
using System.Xml.Linq;
using Nitrous.Enums;
using Nitrous.Ui;
using Xunit;

namespace Nitrous.Tests;

public sealed class OverlayTests
{
    [Theory]
    [InlineData("Nitrous.Tests.NitrousDashboard.xaml")]
    [InlineData("Nitrous.Tests.DesktopSetupPage.xaml")]
    public void EveryOverlayMetricAppearsExactlyOnceInEachDashboard(string resource)
    {
        var doc = EmbeddedXaml.Load(resource);
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var grid = Assert.Single(doc.Descendants(), element =>
            element.Name.LocalName is "UniformGrid" or "StackPanel" &&
            (string?)element.Attribute(xaml + "Name") == "MonitorMetricsGrid");
        var boxes = grid.Descendants().Where(element => element.Name.LocalName == "CheckBox").ToArray();
        var expected = MonitorOverlayPreferences.MetricDefinitions.Select(def => def.Id).ToArray();
        var actual = boxes.Select(box => (string?)box.Attribute("Tag")).ToArray();
        Assert.Equal(expected, actual);
        Assert.All(boxes, box =>
        {
            Assert.Equal("MonitorMetric_Changed", (string?)box.Attribute("Checked"));
            Assert.Equal("MonitorMetric_Changed", (string?)box.Attribute("Unchecked"));
        });
    }

    [Fact]
    public void ExistingMetricsAndDefaultsArePreserved()
    {
        var old = MonitorOverlayPreferences.ParseMetrics(MonitorOverlayPreferences.DefaultMetricsString);
        Assert.Equal(MonitorMetric.None, old & MonitorMetric.FrameMetrics);
        var all = old | MonitorMetric.FrameMetrics;
        Assert.Equal(all, MonitorOverlayPreferences.ParseMetrics(MonitorOverlayPreferences.SerializeMetrics(all)));
        Assert.Equal("cpu_temp,cpu_load,gpu_temp,gpu_load,ram", MonitorOverlayPreferences.SerializeMetrics(old));
    }

    [Fact]
    public void MonitorOverlayPreferences_RoundTripsMetricsAndCreatesSafeFont()
    {
        var all = MonitorMetric.CpuTemp | MonitorMetric.CpuLoad | MonitorMetric.GpuTemp | MonitorMetric.PowerMode;
        var serialized = MonitorOverlayPreferences.SerializeMetrics(all);
        Assert.Equal(all, MonitorOverlayPreferences.ParseMetrics(serialized));

        using var font = MonitorOverlayPreferences.CreateSafeFont("NonExistentFontFamily_XYZ_123", 12f, FontStyle.Bold);
        Assert.NotNull(font);
        Assert.Equal("Segoe UI", font.FontFamily.Name);
    }

    [Fact]
    public void HardwareOverlayForm_RenderPreviewResult_ScalesAppliesThermalAndHandlesAllMetrics()
    {
        var allMetrics = Enum.GetValues<MonitorMetric>()
            .Aggregate(MonitorMetric.None, (acc, flag) => acc | flag);

        MonitorOverlayConfig MakeConfig(
            OverlayDesign design,
            OverlayLayout layout,
            int sizePercent,
            bool thermalColor,
            MonitorMetric metrics) => new(
            Enabled: true,
            Design: design,
            Layout: layout,
            Position: "Top left",
            SizePercent: sizePercent,
            OpacityPercent: 85,
            ThemeMode: OverlayThemeMode.Dark,
            FontChoice: MonitorOverlayPreferences.FontAuto,
            IntervalMs: 1000,
            ThermalColor: thermalColor,
            Metrics: metrics);

        using (var small = HardwareOverlayForm.RenderPreviewResult(
                   MakeConfig(OverlayDesign.Pill, OverlayLayout.Horizontal, 80, true, MonitorMetric.CpuTemp | MonitorMetric.GpuLoad), 2f))
        using (var large = HardwareOverlayForm.RenderPreviewResult(
                   MakeConfig(OverlayDesign.Pill, OverlayLayout.Horizontal, 150, true, MonitorMetric.CpuTemp | MonitorMetric.GpuLoad), 2f))
        {
            Assert.True(large.LogicalWidth > small.LogicalWidth);
            Assert.True(large.LogicalHeight > small.LogicalHeight);
            Assert.Equal(Math.Max(1, (int)Math.Round(small.Bitmap.Width / 2f)), small.LogicalWidth);
            Assert.Equal(Math.Max(1, (int)Math.Round(large.Bitmap.Height / 2f)), large.LogicalHeight);
        }

        using (var on = HardwareOverlayForm.RenderPreviewResult(
                   MakeConfig(OverlayDesign.Nitro, OverlayLayout.Horizontal, 100, true, MonitorMetric.CpuTemp | MonitorMetric.GpuLoad), 1f))
        using (var off = HardwareOverlayForm.RenderPreviewResult(
                   MakeConfig(OverlayDesign.Nitro, OverlayLayout.Horizontal, 100, false, MonitorMetric.CpuTemp | MonitorMetric.GpuLoad), 1f))
        {
            Assert.Equal(on.Bitmap.Width, off.Bitmap.Width);
            Assert.Equal(on.Bitmap.Height, off.Bitmap.Height);
            Assert.True(BitmapTestHelper.PixelsDiffer(on.Bitmap, off.Bitmap));
        }

        foreach (var design in Enum.GetValues<OverlayDesign>())
            foreach (var layout in Enum.GetValues<OverlayLayout>())
            {
                using var full = HardwareOverlayForm.RenderPreviewResult(
                    MakeConfig(design, layout, 100, true, allMetrics), 1f);
                Assert.True(full.LogicalWidth >= 16);
                Assert.True(full.LogicalHeight >= 16);
            }

        using (var empty = HardwareOverlayForm.RenderPreviewResult(
                   MakeConfig(OverlayDesign.Card, OverlayLayout.Horizontal, 100, true, MonitorMetric.None), 1f))
        {
            Assert.True(empty.LogicalWidth >= 16);
            Assert.True(empty.LogicalHeight >= 16);
        }
    }

    [Fact]
    public void OsdForm_RenderPreview_SupportsAllDesignsSizesAndColours()
    {
        var perf = Color.FromArgb(224, 30, 55);
        var eco = Color.FromArgb(52, 199, 89);

        using var cardSmall = OsdForm.RenderPreview(UiPreferences.ToastDesign.Card, PowerProfile.Performance, perf, 80, 1f);
        using var cardLarge = OsdForm.RenderPreview(UiPreferences.ToastDesign.Card, PowerProfile.Performance, perf, 120, 1f);
        using var compact = OsdForm.RenderPreview(UiPreferences.ToastDesign.Compact, PowerProfile.Performance, perf, 100, 1f);
        using var minimal = OsdForm.RenderPreview(UiPreferences.ToastDesign.Minimal, PowerProfile.Performance, perf, 100, 1f);
        using var nitro = OsdForm.RenderPreview(UiPreferences.ToastDesign.Nitro, PowerProfile.Performance, perf, 100, 1f);
        using var cardEco = OsdForm.RenderPreview(UiPreferences.ToastDesign.Card, PowerProfile.Eco, eco, 100, 1f);
        using var cardPerf = OsdForm.RenderPreview(UiPreferences.ToastDesign.Card, PowerProfile.Performance, perf, 100, 1f);

        Assert.True(cardLarge.Width > cardSmall.Width);
        Assert.True(cardLarge.Height > cardSmall.Height);
        Assert.True(minimal.Width < compact.Width && compact.Width < cardPerf.Width);
        Assert.Equal(cardPerf.Size, nitro.Size);
        Assert.True(BitmapTestHelper.PixelsDiffer(cardPerf, nitro));
        Assert.True(BitmapTestHelper.PixelsDiffer(cardPerf, cardEco));
    }
}
