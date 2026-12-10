using System;
using System.Buffers;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace LogGrokX.Data;

public class PooledList<T> : IList<T>, IList, IDisposable 
{
    private T[] _data;
    private int _count;
    private const int DefaultCapacity = 128;

    public PooledList() : this(DefaultCapacity)
    {
    }
        
    public PooledList(int capacity)
    {
        _data = ArrayPool<T>.Shared.Rent(capacity);
        _count = 0;
    }

    public Span<T> AllocateSpan(int count)
    {
        while (_data.Length < count)
            Grow();

        _count = Math.Max(count, _count);
        return _data.AsSpan(0, count);
    }

    public void Add(T value)
    {
        if (_count >= _data.Length)
        {
            Grow();
        }

        _data[_count] = value;
        _count++;
    }

    private void Grow()
    {
        var data = _data;
        var pool = ArrayPool<T>.Shared;
        _data = pool.Rent(Math.Max(1, data.Length * 2));
        data.AsSpan(0, _count).CopyTo(_data);
        pool.Return(data, clearArray: true);
    }

    public int Add(object? value)
    {
        if (value is T t)
        {
            Add(t);
            return _count - 1;
        }

        throw new NotSupportedException();
    }

    public void Clear() => _count = 0;
    public bool Contains(object? value) => (value is T t) ? Contains(t) : throw new NotSupportedException();
            
    public int IndexOf(object? value) => (value is T t) ? IndexOf(t) : throw new NotSupportedException(); 

    public void Insert(int index, object? value) =>  throw new NotSupportedException();
    public void Remove(object? value)  => throw new NotSupportedException();  
            
    public bool Contains(T item) => IndexOf(item) >= 0;
    public void CopyTo(T[] array, int arrayIndex) => Array.Copy(_data, 0, array, arrayIndex, _count);
    public bool Remove(T item) => throw new NotSupportedException();
    public void CopyTo(Array array, int index) => throw new NotSupportedException();
    public int Count => _count;
    public bool IsSynchronized => false;
            
    public object SyncRoot { get; } = new object();
    public bool IsReadOnly => false;

    object? IList.this[int index]
    {
        get => this[index];
        set => throw new NotSupportedException();
    }

    public int IndexOf(T? item)
    {
        for (var i = 0; i < _count; i++)
        {
            var value = _data[i];
            if (value != null)
            {
                if (value.Equals(item))
                    return i;
                continue;
            }

            if (item == null)
                return i;
        }

        return - 1;
    }
    public void Insert(int index, T item) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
            
    public bool IsFixedSize => false;

    public T this[int index] 
    {
        get => _data[index];
        set => _data[index] = value;
                
    } 
    public void Dispose()
    {
        ArrayPool<T>.Shared.Return(_data, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
    }
    public IEnumerator<T> GetEnumerator()
    {
        for (var i = 0; i < _count; i++)
        {
            yield return _data[i];
        }
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }
}
