using System;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Nitrous.Managers;
using Nitrous.Ui.Theme;

using Application = System.Windows.Application;

namespace Nitrous.Tests;

/// <summary>
/// One background STA thread running a real WPF <see cref="Application"/>, so page-construction
/// regressions can be exercised against the shipped XAML. The thread is background and the app
/// never shuts down explicitly, so the test process can still exit.
/// </summary>
internal static class StaUi
{
    private static readonly object Gate = new();
    private static readonly ManualResetEventSlim Ready = new(false);
    private static Thread? _thread;
    private static Dispatcher? _dispatcher;
    private static Application? _app;
    private static Exception? _startupError;
    private static Exception? _uiError;

    private static void EnsureStarted()
    {
        lock (Gate)
        {
            if (_thread is not null)
            {
                if (_startupError is not null)
                    throw new InvalidOperationException("STA UI thread failed to start.", _startupError);
                return;
            }

            _thread = new Thread(Start) { IsBackground = true, Name = "Nitrous.Tests.StaUi" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        Ready.Wait();
        if (_startupError is not null)
            throw new InvalidOperationException("STA UI thread failed to start.", _startupError);
        if (_dispatcher is null)
            throw new InvalidOperationException("STA UI thread did not publish a dispatcher.");
    }

    private static void Start()
    {
        try
        {
            // Pages load pack://application:,,,/assets/logo.png, which resolves against
            // Application.ResourceAssembly. Under the test host that defaults away from the
            // Nitrous assembly (which embeds the logo), so point it there explicitly.
            SetResourceAssembly(typeof(HardwareSandbox).Assembly);
            SettingsProfile.Use("Desktop");
            _app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            _app.DispatcherUnhandledException += (_, e) =>
            {
                _uiError ??= e.Exception;
                e.Handled = true;
            };
            ThemeManager.Initialise(_app);
            _dispatcher = _app.Dispatcher;
            Ready.Set();
            Dispatcher.Run();
        }
        catch (Exception ex)
        {
            _startupError = ex;
            Ready.Set();
        }
    }

    /// <summary>Runs <paramref name="action"/> on the STA thread, rethrowing its exceptions here.</summary>
    public static void Run(Action action)
    {
        EnsureStarted();
        var dispatcher = _dispatcher!;
        if (dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.Invoke(action);
        }

        ThrowIfUiError();
    }

    /// <summary>
    /// Pumps the STA dispatcher (a nested <see cref="DispatcherFrame"/>) until
    /// <paramref name="condition"/> holds or <paramref name="timeoutMs"/> elapses. Needed for
    /// async-void handlers that await <see cref="System.Threading.Tasks.Task.Delay(int)"/> and
    /// resume on the dispatcher synchronization context.
    /// </summary>
    public static void PumpUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        EnsureStarted();
        var dispatcher = _dispatcher!;
        if (dispatcher.CheckAccess())
        {
            PumpCore(condition, timeoutMs);
        }
        else
        {
            dispatcher.Invoke(() => PumpCore(condition, timeoutMs));
        }

        ThrowIfUiError();
    }

    /// <summary>Pumps the STA dispatcher for a fixed interval.</summary>
    public static void Pump(int milliseconds) => PumpUntil(() => false, milliseconds);

    /// <summary>
    /// Raises <see cref="FrameworkElement.UnloadedEvent"/> on dispose so unhosted WPF pages
    /// (notably <c>SetupPage</c>) release registered wait handles, kernel events, and debouncers.
    /// </summary>
    public static IDisposable AutoUnload(FrameworkElement element) => new UnloadScope(element);

    private sealed class UnloadScope(FrameworkElement element) : IDisposable
    {
        private FrameworkElement? _element = element;

        public void Dispose()
        {
            var el = Interlocked.Exchange(ref _element, null);
            if (el is null) return;
            if (el.Dispatcher.CheckAccess())
                el.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            else
                el.Dispatcher.Invoke(() => el.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent)));
        }
    }

    private static void PumpCore(Func<bool> condition, int timeoutMs)
    {
        if (condition())
            return;

        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.CurrentDispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(20)
        };
        timer.Tick += (_, _) =>
        {
            if (condition() || DateTime.UtcNow >= deadline)
                frame.Continue = false;
        };
        timer.Start();
        try
        {
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            timer.Stop();
        }
    }

    private static void SetResourceAssembly(Assembly assembly)
    {
        var type = typeof(Application);

        // The property setter refuses once the value has been read (WPF caches the entry
        // assembly), so set the backing field directly.
        foreach (var field in type.GetFields(BindingFlags.Static | BindingFlags.NonPublic))
        {
            if (field.FieldType == typeof(Assembly) &&
                field.Name.IndexOf("resource", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                field.SetValue(null, assembly);
                return;
            }
        }

        var property = type.GetProperty("ResourceAssembly",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        if (property is { CanWrite: true })
        {
            try { property.SetValue(null, assembly); }
            catch (TargetInvocationException) { /* already set; nothing more we can do */ }
        }
    }

    private static void ThrowIfUiError()
    {
        var error = Interlocked.Exchange(ref _uiError, null);
        if (error is not null)
            throw new InvalidOperationException("Unhandled exception on the STA UI thread.", error);
    }
}
