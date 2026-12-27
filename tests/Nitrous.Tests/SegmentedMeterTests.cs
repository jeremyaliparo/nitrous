using System.Windows;
using Nitrous.Ui.Controls;
using Xunit;
using Size = System.Windows.Size;

namespace Nitrous.Tests;

public sealed class SegmentedMeterTests
{
    [Fact]
    public void MeasureClampsToFiniteAvailableSize()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // Finite and narrower than the natural size: report only what was offered,
                // so a narrow cell cannot clip the rightmost segments (H12).
                var narrow = new SegmentedMeter();
                narrow.Measure(new Size(82, 4));
                Assert.Equal(new Size(82, 4), narrow.DesiredSize);

                // Finite and larger: keep the natural 120x6 desire.
                var wide = new SegmentedMeter();
                wide.Measure(new Size(200, 20));
                Assert.Equal(new Size(120, 6), wide.DesiredSize);

                // Unconstrained: keep the natural desire (no infinity leaks into DesiredSize).
                var unconstrained = new SegmentedMeter();
                unconstrained.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Assert.Equal(new Size(120, 6), unconstrained.DesiredSize);

                // Zero offered: non-negative result, and arranging at that size is a no-op.
                var zero = new SegmentedMeter { SegmentCount = 10, Value = 100 };
                zero.Measure(new Size(0, 0));
                Assert.Equal(new Size(0, 0), zero.DesiredSize);
                zero.Arrange(new Rect(0, 0, 0, 0));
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
}
