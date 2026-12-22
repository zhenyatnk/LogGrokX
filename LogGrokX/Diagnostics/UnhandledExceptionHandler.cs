using System;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace LogGrokX.Diagnostics;

internal sealed class UnhandledExceptionHandler : IDisposable
{
    internal static readonly TimeSpan RepeatInterval = TimeSpan.FromSeconds(5);
    private static readonly Logger Logger = Logger.Get(nameof(UnhandledExceptionHandler));

    private readonly Dispatcher _dispatcher;
    private readonly Func<bool> _canContinue;
    private readonly Func<bool> _keepCrashDumps;
    private readonly Action<Exception, bool> _show;
    private readonly TimeProvider _time;
    private bool _isShowing;
    private (Type Type, string Message, string? StackTrace)? _lastError;
    private long _lastErrorTimestamp;

    public UnhandledExceptionHandler(Dispatcher dispatcher, Func<bool> canContinue, Func<bool> keepCrashDumps,
        Action<Exception, bool> show, TimeProvider? time = null)
    {
        _dispatcher = dispatcher;
        _canContinue = canContinue;
        _keepCrashDumps = keepCrashDumps;
        _show = show;
        _time = time ?? TimeProvider.System;
        _dispatcher.UnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    public void Dispose()
    {
        _dispatcher.UnhandledException -= OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        Logger.Error("Unhandled UI exception: {0}", args.Exception);
        Logger.Flush();

        if (_keepCrashDumps() || _dispatcher.HasShutdownStarted)
            return;

        if (!_canContinue())
        {
            _show(args.Exception, true);
            return;
        }

        args.Handled = true;
        if (_isShowing || IsRepeated(args.Exception))
            return;

        // The message box runs a nested message loop, so it is opened after the failed operation has unwound.
        _isShowing = true;
        _dispatcher.BeginInvoke(() =>
        {
            try
            {
                _show(args.Exception, false);
            }
            finally
            {
                _isShowing = false;
                _lastErrorTimestamp = _time.GetTimestamp();
            }
        });
    }

    private bool IsRepeated(Exception exception)
    {
        var error = (exception.GetType(), exception.Message, exception.StackTrace);
        var isRepeated = error == _lastError && _time.GetElapsedTime(_lastErrorTimestamp) < RepeatInterval;
        _lastError = error;
        _lastErrorTimestamp = _time.GetTimestamp();
        return isRepeated;
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs args)
    {
        Logger.Error("Unobserved task exception: {0}", args.Exception);
        args.SetObserved();
    }
}
