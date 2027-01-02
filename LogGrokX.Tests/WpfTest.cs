#nullable enable
using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using LogGrokX.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

// Runs a test on its own STA thread with a dispatcher and keeps all windows outside of the screen.
internal static class WpfTest
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ConditionTimeout = TimeSpan.FromSeconds(30);

    public static void Run(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try
            {
                action();
            }
            catch (Exception exception)
            {
                error = exception;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(Timeout), "The UI test did not finish.");
        if (error != null)
            ExceptionDispatchInfo.Capture(error).Throw();
    }

    // A thread pool thread may keep a dispatcher of another test that nobody runs, so code that yields to the dispatcher
    // would wait forever there.
    public static void RunAsync(Func<Task> action) => Run(() =>
    {
        var task = action();
        PumpUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    });

    // Windows of the application need the resources of App.xaml. WPF allows one Application per process and AvalonDock
    // binds its theme to the first thread, so all these tests share both. The application is detached between the
    // tests: the others expect that there is none.
    public static void RunWithApplication(Action<Application> action)
    {
        var completed = ApplicationThread.Value.InvokeAsync(() =>
        {
            _application ??= new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown,
                Resources = ProfileColumnSizingTests.LoadAppResources()
            };
            SetCurrentApplication(_application);
            try
            {
                action(_application);
            }
            finally
            {
                foreach (var window in _application.Windows.Cast<Window>().ToArray())
                    window.Close();
                _application.MainWindow = null;
                Flush();
                Mouse.OverrideCursor = null;
                SetCurrentApplication(null);
            }
        }).Task;
        Assert.AreEqual(0, Task.WaitAny([completed], Timeout), "The UI test did not finish.");
        completed.GetAwaiter().GetResult();
    }

    private static Application? _application;

    private static readonly Lazy<Dispatcher> ApplicationThread = new(() =>
    {
        Dispatcher? dispatcher = null;
        using var started = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            started.Set();
            Dispatcher.Run();
        })
        { IsBackground = true, Name = "Application tests" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        started.Wait();
        return dispatcher!;
    });

    // Relative pack URIs such as "/app.ico" are looked up in the application assembly instead of the test host.
    private static void SetCurrentApplication(Application? application)
    {
        var resources = application == null ? null : typeof(MainWindow).Assembly;
        GetPrivateField(typeof(Application), "_appInstance").SetValue(null, application);
        GetPrivateField(typeof(Application), "_resourceAssembly").SetValue(null, resources);
        typeof(BaseUriHelper).GetProperty("ResourceAssembly", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, resources);
        GetPrivateField(typeof(Application).Assembly.GetType("MS.Internal.AppModel.ResourceContainer", true)!,
            "s_applicationResourceManagerWrapper").SetValue(null, null);
    }

    private static FieldInfo GetPrivateField(Type type, string name) =>
        type.GetField(name, BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingFieldException($"WPF has no {type.Name}.{name} in this .NET version, update {nameof(WpfTest)}.");

    public static T ShowOffscreen<T>(T window) where T : Window
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20000;
        window.Top = -20000;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Show();
        Flush();
        return window;
    }

    public static Window Host(object content, double width = 400, double height = 300) =>
        ShowOffscreen(new Window { Content = content, Width = width, Height = height, Style = new Style(typeof(Window)) });

    public static void Flush() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.SystemIdle);

    public static void PumpUntil(Func<bool> condition, string message = "The condition was not met in time.")
    {
        var frame = new DispatcherFrame();
        var stopwatch = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) =>
        {
            if (condition() || stopwatch.Elapsed >= ConditionTimeout)
                frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Assert.IsTrue(condition(), message);
    }

    public static T Find<T>(DependencyObject root, Func<T, bool>? predicate = null) where T : DependencyObject =>
        root.GetVisualChildren<T>().First(child => predicate == null || predicate(child));

    public static void Click(ButtonBase button) =>
        typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);

    public static KeyEventArgs PressKey(UIElement target, Key key, ModifierKeys modifiers = ModifierKeys.None)
    {
        using var _ = HoldKeys(modifiers);
        var source = PresentationSource.FromVisual(target)!;
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(preview);
        if (preview.Handled)
            return preview;
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
        target.RaiseEvent(args);
        return args;
    }

    // Changes only the keyboard state of the test thread.
    public static IDisposable HoldKeys(ModifierKeys modifiers)
    {
        var previous = new byte[256];
        GetKeyboardState(previous);
        var state = (byte[])previous.Clone();
        Set(ModifierKeys.Shift, 0x10, 0xA0, 0xA1);
        Set(ModifierKeys.Control, 0x11, 0xA2, 0xA3);
        Set(ModifierKeys.Alt, 0x12, 0xA4, 0xA5);
        // Input to another process makes Windows replace the state of this thread at the next read.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            SetKeyboardState(state);
            if (Keyboard.Modifiers == modifiers)
                break;
        }
        return new Restore(() => SetKeyboardState(previous));

        void Set(ModifierKeys modifier, byte generic, byte left, byte right)
        {
            var value = modifiers.HasFlag(modifier) ? (byte)0x80 : (byte)0;
            state[generic] = state[left] = value;
            state[right] = 0;
        }
    }

    // Without mouse input WPF assumes that the cursor is at the origin of the screen. The content of the offscreen window
    // is shifted there, so neither the real cursor nor the desktop is touched.
    public static void PlaceCursor(FrameworkElement element, Point point)
    {
        var window = Window.GetWindow(element)!;
        var root = (UIElement)VisualTreeHelper.GetChild(window, 0);
        var shift = root.RenderTransform as TranslateTransform ?? new TranslateTransform();
        var target = window.PointFromScreen(new Point(0, 0));
        var actual = element.TranslatePoint(point, window);
        root.RenderTransform = new TranslateTransform(shift.X + target.X - actual.X, shift.Y + target.Y - actual.Y);
        window.UpdateLayout();
        var position = Mouse.GetPosition(element);
        Assert.IsTrue((position - point).Length < 1, $"The cursor is at {position} instead of {point}.");
    }

    // An inactive mouse device does not track the element under the cursor by itself.
    public static IDisposable SetMouseOver(UIElement element)
    {
        var field = GetPrivateField(typeof(MouseDevice), "_mouseOver");
        var previous = field.GetValue(Mouse.PrimaryDevice);
        field.SetValue(Mouse.PrimaryDevice, element);
        return new Restore(() => field.SetValue(Mouse.PrimaryDevice, previous));
    }

    public static MouseButtonEventArgs PressMouse(UIElement target, RoutedEvent routedEvent,
        MouseButton button = MouseButton.Left, int clickCount = 1)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, button) { RoutedEvent = routedEvent };
        GetPrivateField(typeof(MouseButtonEventArgs), "_count").SetValue(args, clickCount);
        target.RaiseEvent(args);
        DeactivateMouse();
        return args;
    }

    public static void MoveMouse(UIElement target, RoutedEvent routedEvent, Action? whileActive = null)
    {
        try
        {
            target.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = routedEvent });
            whileActive?.Invoke();
        }
        finally
        {
            DeactivateMouse();
        }
    }

    // Capturing the mouse activates its device, and WPF would read the position of the real cursor.
    private static void DeactivateMouse() =>
        GetPrivateField(typeof(MouseDevice), "_inputSource").SetValue(Mouse.PrimaryDevice, null);

    [DllImport("user32.dll")]
    private static extern bool GetKeyboardState(byte[] state);

    [DllImport("user32.dll")]
    private static extern bool SetKeyboardState(byte[] state);

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
