using System.Runtime.CompilerServices;

[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace Nitrous.Tests;

internal static class TestModuleInit
{
    [ModuleInitializer]
    internal static void Init()
    {
        Nitrous.Localization.Loc.UseLanguage("en");
        Nitrous.Managers.SettingsManager.SuppressWrites = true;
    }
}
