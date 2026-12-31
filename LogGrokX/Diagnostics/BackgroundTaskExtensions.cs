using System;
using System.Threading.Tasks;

namespace LogGrokX.Diagnostics;

internal static class BackgroundTaskExtensions
{
    private static readonly Logger Logger = Logger.Get("BackgroundTask");

    // For work that the user did not start: a failure is logged and shows no message.
    public static async void LogFailure(this Task task, string operation)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e)
        {
            Logger.Error("{0} failed: {1}", operation, e);
        }
    }
}
