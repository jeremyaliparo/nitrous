using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using Nitrous.Localization;
using Nitrous.Managers;
using Nitrous.Ui.Desktop.Pages;
using Xunit;

using ComboBox = System.Windows.Controls.ComboBox;
using Size = System.Windows.Size;
using TextBox = System.Windows.Controls.TextBox;

namespace Nitrous.Tests;

public sealed class HardwareSandboxScenesUiTests
{
    private static T Named<T>(FrameworkElement page, string name) where T : class =>
        Assert.IsType<T>(page.FindName(name));

    private static bool ContainsText(DependencyObject node, string text)
    {
        if (node is TextBlock tb && tb.Text == text) return true;
        foreach (var child in LogicalTreeHelper.GetChildren(node))
            if (child is DependencyObject dep && ContainsText(dep, text)) return true;
        return false;
    }

    [Theory]
    [InlineData("anv15-52")]
    [InlineData("an16s-61")]
    [InlineData("anv15-41")]
    [InlineData("anv16-41")]
    public void ScenesPage_Constructs_UnderEveryProfile(string profile)
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use(profile);
            var page = new ScenesPage();
            page.Measure(new Size(1200, 800));
            page.Arrange(new Rect(0, 0, 1200, 800));
            Assert.NotNull(page.FindName("ScenesScroller"));
        });
    }

    [Fact]
    public void ScenesPage_DescriptionBoxContentFitsOnFirstRender()
    {
        StaUi.Run(() =>
        {
            var scene = new Scene { Id = "daily-occasion", Name = "Daily", Description = "Balanced profile for everyday tasks" };
            var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
            var seed = new Dictionary<string, object?>
            {
                [SceneStore.ScenesKey] = JsonSerializer.Serialize(new List<Scene> { scene }, options),
                ["ScenesSeeded"] = 1
            };
            using var sandbox = HardwareSandbox.Use("an16s-61", seed);

            var page = new ScenesPage();
            page.Visibility = Visibility.Visible;
            page.OnShown();
            page.Measure(new Size(1400, 900));
            page.Arrange(new Rect(0, 0, 1400, 900));
            page.UpdateLayout();

            var desc = Named<TextBox>(page, "SceneDescriptionBox");
            Assert.Equal(scene.Description, desc.Text);
            Assert.False(desc.IsKeyboardFocused);
            desc.ApplyTemplate();
            var host = Assert.IsType<ScrollViewer>(desc.Template!.FindName("PART_ContentHost", desc));
            Assert.True(host.ViewportHeight > 0, "Description content host has no viewport height.");
            Assert.True(host.ViewportHeight >= host.ExtentHeight - 0.01,
                $"Description text is clipped: viewport {host.ViewportHeight:F2} < extent {host.ExtentHeight:F2}.");
        });
    }

    [Fact]
    public void LightPage_An16s61_OnShownLoadsAsync_AndEnablesContent()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("an16s-61");

            var page = new LightPage();
            page.OnShown();
            StaUi.PumpUntil(() => !page.IsLoading, 3000);

            Assert.True(Named<Grid>(page, "LightContent").IsEnabled);
            Assert.Equal(Loc.T("Controller ready"), Named<TextBlock>(page, "LightStatusTag").Text);
            Assert.NotEmpty(Named<ComboBox>(page, "KbEffectBox").Items);
        });
    }

    [Fact]
    public void ScenesPage_ExternalActiveChange_RefreshesIndicatorsAndPreservesEditor()
    {
        StaUi.Run(() =>
        {
            using var sandbox = HardwareSandbox.Use("anv15-52", new Dictionary<string, object?> { ["ManageCpuPower"] = 0 });
            SceneStore.Save(SceneStore.Defaults());
            SettingsManager.Save(SceneStore.ActiveKey, "daily-occasion");

            var page = new ScenesPage();
            page.ShowEditorForCapture();
            Assert.Equal(Loc.T("Not active"), Named<TextBlock>(page, "EditorActiveText").Text);

            SettingsManager.Save(SceneStore.ActiveKey, "quiet-occasion");

            Assert.True(page.RefreshActiveSceneState());
            Assert.Equal("Quiet occasion", Named<TextBlock>(page, "ActiveSceneNameText").Text);
            Assert.Equal(Loc.T("Active"), Named<TextBlock>(page, "EditorActiveText").Text);
            Assert.Equal("Quiet occasion", Named<TextBox>(page, "SceneNameBox").Text);

            var cards = Named<StackPanel>(page, "SceneCards");
            Assert.NotEmpty(cards.Children);
            Assert.True(ContainsText((DependencyObject)cards.Children[0], Loc.T("Active")));

            Assert.False(page.RefreshActiveSceneState());
        });
    }
}
