using System;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using LogGrokX.Bootstrap;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LogGrokX.Tests;

[TestClass]
public sealed class SingleInstanceManagerTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    private static Bootstrap.App UnexpectedApp() => throw new InvalidOperationException("A second instance must not start the application.");

    [TestMethod]
    public void PipeNamesAreScopedToTheWindowsSession()
    {
        var consolePipe = SingleInstanceManager.GetPipeName(1);
        var remotePipe = SingleInstanceManager.GetPipeName(2);

        Assert.AreEqual(consolePipe, SingleInstanceManager.GetPipeName(1));
        Assert.AreNotEqual(consolePipe, remotePipe);
    }

    [TestMethod]
    public async Task ListenerReceivesArgumentsFromSuccessiveInstances()
    {
        var pipeName = NewPipeName();
        var mutexName = $@"Local\{pipeName}";
        using var primary = new SingleInstanceManager(mutexName, pipeName);
        using var cancellation = new CancellationTokenSource();
        var received = Channel.CreateUnbounded<string[]>();
        var listener = SingleInstanceManager.ListenAsync(pipeName, args => received.Writer.TryWrite(args), cancellation.Token);
        try
        {
            string[] first = [@"C:\logs\файл с пробелами.log", @"D:\logs\second.log"];
            string[] second = ["--restore-update"];
            using (var secondary = new SingleInstanceManager(mutexName, pipeName))
                secondary.Run(first, UnexpectedApp);
            CollectionAssert.AreEqual(first, await received.Reader.ReadAsync().AsTask().WaitAsync(TestTimeout));

            using (var secondary = new SingleInstanceManager(mutexName, pipeName))
                secondary.Run(second, UnexpectedApp);
            CollectionAssert.AreEqual(second, await received.Reader.ReadAsync().AsTask().WaitAsync(TestTimeout));
        }
        finally
        {
            cancellation.Cancel();
            await listener.WaitAsync(TestTimeout);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ListenerIgnoresInvalidPayloadAndReceivesTheNextMessage(bool emptyPayload)
    {
        var pipeName = NewPipeName();
        using var cancellation = new CancellationTokenSource();
        var received = Channel.CreateUnbounded<string[]>();
        var listener = SingleInstanceManager.ListenAsync(pipeName, args => received.Writer.TryWrite(args), cancellation.Token);
        try
        {
            using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous))
            {
                await client.ConnectAsync(5000);
                if (!emptyPayload)
                    await client.WriteAsync(new byte[] { 0xC3, 0x28 });
            }

            string[] valid = [@"C:\logs\after.log"];
            Assert.IsTrue(SingleInstanceManager.TryTransferArguments(pipeName, valid));
            CollectionAssert.AreEqual(valid, await received.Reader.ReadAsync().AsTask().WaitAsync(TestTimeout));
            Assert.IsFalse(received.Reader.TryRead(out _));
        }
        finally
        {
            cancellation.Cancel();
            await listener.WaitAsync(TestTimeout);
        }
    }

    [TestMethod]
    public async Task InvalidUtf16DoesNotSendAPartialArgumentList()
    {
        var pipeName = NewPipeName();
        using var cancellation = new CancellationTokenSource();
        var received = Channel.CreateUnbounded<string[]>();
        var listener = SingleInstanceManager.ListenAsync(pipeName, args => received.Writer.TryWrite(args), cancellation.Token);
        try
        {
            string[] invalid = [@"C:\logs\before.log", new string('x', 8192) + "\uD800"];
            Assert.IsFalse(SingleInstanceManager.TryTransferArguments(pipeName, invalid));

            string[] valid = [@"C:\logs\after.log"];
            Assert.IsTrue(SingleInstanceManager.TryTransferArguments(pipeName, valid));
            CollectionAssert.AreEqual(valid, await received.Reader.ReadAsync().AsTask().WaitAsync(TestTimeout));
            Assert.IsFalse(received.Reader.TryRead(out _));
        }
        finally
        {
            cancellation.Cancel();
            await listener.WaitAsync(TestTimeout);
        }
    }

    [TestMethod]
    public async Task CancellingListenerStopsWaitingForConnection()
    {
        using var cancellation = new CancellationTokenSource();
        var listener = SingleInstanceManager.ListenAsync(NewPipeName(), _ => { }, cancellation.Token);
        Assert.IsFalse(listener.IsCompleted);

        cancellation.Cancel();

        await listener.WaitAsync(TestTimeout);
    }

    [TestMethod]
    public async Task CancellingListenerStopsReadingFromAConnectedInstance()
    {
        var pipeName = NewPipeName();
        using var cancellation = new CancellationTokenSource();
        var received = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var listener = SingleInstanceManager.ListenAsync(pipeName, args => received.TrySetResult(args), cancellation.Token);
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
        try
        {
            await client.ConnectAsync(5000);
            await client.WriteAsync("partial"u8.ToArray());
            await Task.Run(client.WaitForPipeDrain).WaitAsync(TestTimeout);

            cancellation.Cancel();

            await listener.WaitAsync(TestTimeout);
            Assert.IsFalse(received.Task.IsCompleted);
        }
        finally
        {
            cancellation.Cancel();
            client.Dispose();
            await listener.WaitAsync(TestTimeout);
        }
    }

    [TestMethod]
    public async Task SendingToAnUnavailableFirstInstanceReturnsAfterTheConnectionTimeout()
    {
        var result = await Task.Run(() =>
            SingleInstanceManager.TryTransferArguments(NewPipeName(), ["test.log"], timeoutMilliseconds: 100))
            .WaitAsync(TestTimeout);

        Assert.IsFalse(result);
    }

    private static string NewPipeName() => $"LogGrokX.SingleInstanceTests.{Guid.NewGuid():N}";
}
