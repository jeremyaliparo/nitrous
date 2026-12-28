using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Nitrous.Managers;
using Nitrous.Ui;
using Nitrous.Ui.Desktop.Pages;
using Xunit;

namespace Nitrous.Tests;

public sealed class SetupTransitionTests
{
    [Fact]
    public void SetupPage_SystemCategory_SlidesHorizontally()
    {
        StaUi.Run(() =>
        {
            var previousOverride = UiTransitionSettings.ClientAreaAnimationOverride;
            try
            {
                UiTransitionSettings.ClientAreaAnimationOverride = true;

                using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?>
                {
                    ["PageTransitions"] = 1
                });

                UiTransitionSettings.ForceOff = false;
                UiTransitionSettings.Reload();
                Assert.True(UiTransitionSettings.EffectiveEnabled);

                var page = new SetupPage();
                page.SelectCategory("system");

                var panel = Assert.IsAssignableFrom<FrameworkElement>(page.FindName("SetupSystemPanel"));
                var shift = Assert.IsType<TranslateTransform>(panel.RenderTransform);

                Assert.Equal(0, shift.Y);
                Assert.NotEqual(0, shift.X);
            }
            finally
            {
                UiTransitionSettings.ClientAreaAnimationOverride = previousOverride;
            }
        });
    }
}
