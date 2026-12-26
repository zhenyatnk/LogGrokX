#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using LogGrokX.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
[DoNotParallelize]
public class UnhandledExceptionHandlerTests
{
    [TestMethod]
    public void DispatcherExceptionIsShownAndDoesNotStopTheDispatcher() => Run(context =>
    {
        var error = new InvalidOperationException("boom");

        context.Throw(error);

        CollectionAssert.AreEqual(new[] { ((Exception)error, false) }, context.Shown);
    });

    [TestMethod]
    public void AsyncVoidExceptionIsShown() => Run(context =>
    {
        var error = new InvalidOperationException("async boom");
        async void Fail()
        {
            await Task.Yield();
            throw error;
        }

        Dispatcher.CurrentDispatcher.BeginInvoke(Fail);
        context.Pump();
        context.Pump();

        CollectionAssert.AreEqual(new[] { ((Exception)error, false) }, context.Shown);
    });

    [TestMethod]
    [DataRow("A", "A")]
    [DataRow("A", "B")]
    [DataRow("A", "B", "C", "D")]
    public void NextMessageIsShownOnlyAfterErrorsStopForAWhile(params string[] messages) => Run(context =>
    {
        for (var i = 0; i < 10; i++)
        {
            context.Throw(new InvalidOperationException(messages[i % messages.Length]));
            context.Time.Advance(UnhandledExceptionHandler.QuietInterval / 2);
        }
        Assert.AreEqual(1, context.Shown.Count);

        context.Time.Advance(UnhandledExceptionHandler.QuietInterval);
        context.Throw(new InvalidOperationException("later"));
        Assert.AreEqual(2, context.Shown.Count);
        Assert.AreEqual("later", context.Shown[1].Error.Message);
    });

    [TestMethod]
    public void AlternatingErrorsRaisedWhileAMessageIsOpenDoNotOpenTheNextOne() => Run(context =>
    {
        context.OnShow = () =>
        {
            context.Throw(new InvalidOperationException("B"));
            context.Time.Advance(UnhandledExceptionHandler.QuietInterval * 2);
        };

        context.Throw(new InvalidOperationException("A"));
        context.Throw(new InvalidOperationException("B"));
        context.Throw(new InvalidOperationException("A"));

        Assert.AreEqual(1, context.Shown.Count);
    });

    [TestMethod]
    public void ErrorsRaisedWhileAMessageIsOpenAreNotShown() => Run(context =>
    {
        context.OnShow = () => context.Throw(new InvalidOperationException("nested"));

        context.Throw(new InvalidOperationException("first"));

        Assert.AreEqual(1, context.Shown.Count);
        Assert.AreEqual("first", context.Shown[0].Error.Message);
    });

    [TestMethod]
    public void ErrorBeforeTheMainWindowIsLoadedIsShownAndStaysFatal() => Run(context =>
    {
        context.CanContinue = false;
        var error = new InvalidOperationException("startup");

        Assert.AreSame(error, Assert.ThrowsExactly<InvalidOperationException>(() => context.Throw(error)));

        CollectionAssert.AreEqual(new[] { ((Exception)error, true) }, context.Shown);
    });

    [TestMethod]
    public void ErrorIsNotHandledWhenCrashDumpsAreEnabled() => Run(context =>
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => context.Throw(new InvalidOperationException("dump")));

        Assert.AreEqual(0, context.Shown.Count);
    }, keepCrashDumps: true);

    [TestMethod]
    public void UnobservedTaskExceptionIsObservedWithoutAMessage() => Run(context =>
    {
        var message = Guid.NewGuid().ToString();
        var observed = -1;
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs args)
        {
            if (args.Exception.InnerException?.Message == message)
                Volatile.Write(ref observed, args.Observed ? 1 : 0);
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            FaultTask(message);
            Assert.IsTrue(SpinWait.SpinUntil(() =>
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                return Volatile.Read(ref observed) >= 0;
            }, TimeSpan.FromSeconds(5)), "The task exception was not reported.");
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }

        Assert.AreEqual(1, observed);
        Assert.AreEqual(0, context.Shown.Count);
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FaultTask(string message)
    {
        var task = Task.Run(() => throw new InvalidOperationException(message));
        ((IAsyncResult)task).AsyncWaitHandle.WaitOne();
    }

    private static void Run(Action<Context> test, bool keepCrashDumps = false)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            var context = new Context();
            using (new UnhandledExceptionHandler(dispatcher, () => context.CanContinue, keepCrashDumps,
                       context.Show, context.Time))
            {
                try
                {
                    test(context);
                }
                catch (Exception exception)
                {
                    failure = exception;
                }
            }
            dispatcher.InvokeShutdown();
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(30)), "The dispatcher did not stop.");
        if (failure != null)
            throw new AssertFailedException(failure.Message, failure);
    }

    private sealed class Context
    {
        public bool CanContinue { get; set; } = true;
        public Action? OnShow { get; set; }
        public ManualTime Time { get; } = new();
        public List<(Exception Error, bool IsFatal)> Shown { get; } = [];

        public void Show(Exception error, bool isFatal)
        {
            Shown.Add((error, isFatal));
            OnShow?.Invoke();
        }

        public void Throw(Exception error)
        {
            Dispatcher.CurrentDispatcher.BeginInvoke(() => ThrowCore(error));
            Pump();
        }

        public void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
        }

        private static void ThrowCore(Exception error) => throw error;
    }

    private sealed class ManualTime : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }
}
