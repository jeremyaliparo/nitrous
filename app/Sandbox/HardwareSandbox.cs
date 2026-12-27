using System;
using System.Collections.Generic;

namespace Nitrous.Managers;

/// <summary>Installs a <see cref="VirtualLaptop"/> and a settings overlay as a disposable scope.</summary>
internal static class HardwareSandbox
{
    private static readonly object Gate = new();
    private static VirtualLaptop? _laptop;

    public static bool Active
    {
        get { lock (Gate) return _laptop is not null; }
    }

    public static VirtualLaptop Laptop =>
        _laptop ?? throw new InvalidOperationException("Hardware sandbox is not active; call HardwareSandbox.Use first.");

    public static LaptopProfile Profile => Laptop.Profile;

    public static IReadOnlyList<string> AvailableProfiles => LaptopProfiles.Ids;

    public static IDisposable Use(string profileId, IReadOnlyDictionary<string, object?>? settings = null)
    {
        lock (Gate)
        {
            var previous = _laptop;
            var laptop = new VirtualLaptop(LaptopProfiles.Load(profileId));
            var overlay = SettingsManager.UseOverlay(settings);
            _laptop = laptop;
            return new Scope(previous, overlay);
        }
    }

    private sealed class Scope : IDisposable
    {
        private readonly VirtualLaptop? _previous;
        private readonly IDisposable _overlay;
        private bool _disposed;

        public Scope(VirtualLaptop? previous, IDisposable overlay)
        {
            _previous = previous;
            _overlay = overlay;
        }

        public void Dispose()
        {
            lock (Gate)
            {
                if (_disposed) return;
                _disposed = true;
                _laptop = _previous;
                _overlay.Dispose();
            }
        }
    }
}
