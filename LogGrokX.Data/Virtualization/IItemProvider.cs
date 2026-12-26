using System;

namespace LogGrokX.Data.Virtualization
{
    public interface IItemProvider<T>
    {
        int Count { get; }
        
        void Fetch(int start, Span<T> values);

        // Approximate size of the items in bytes, 0 if they are small or their size is unknown.
        long GetSize(int start, int count) => 0;
    }
}
