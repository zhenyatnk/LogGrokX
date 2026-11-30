using System;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace LogGrokX.Data;

public static class ChannelExtensions
{
    public static Task StartConsumers<T>(this Channel<T> channel,
        Func<ChannelReader<T>, Task> producerFactory, int consumerCount)
    {
        var consumers = new Task[consumerCount];
        for (var i = 0; i < consumers.Length; i++)
            consumers[i] = Task.Run(ConsumeAsync);

        return Task.WhenAll(consumers);

        async Task ConsumeAsync()
        {
            try
            {
                await producerFactory(channel.Reader).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }
}
