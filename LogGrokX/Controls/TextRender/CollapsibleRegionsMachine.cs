using System;
using System.Collections;
using System.Collections.Generic;

namespace LogGrokX.Controls.TextRender;

public abstract class Outline
{
    private static readonly Outline NoneInstance = new None();

    public static Outline None => NoneInstance;
}

public sealed class None : Outline
{
}

public abstract class Expandable : Outline
{
    private readonly int _index;
    private readonly Action<int> _toggle;
 
    protected Expandable(int index, Action<int> toggle)
    {
        _index = index;
        _toggle = toggle;
    }

    public void Toggle()
    {
        _toggle(_index);
    }   
}

public sealed class ExpandedUpper : Expandable
{
    public ExpandedUpper(int index, Action<int> toggle) 
        : base(index, toggle)
    {
    }
}
public sealed class ExpandedLower : Expandable
{
    public ExpandedLower(int index, Action<int> toggle) 
        : base(index, toggle)
    {
    }
}

public sealed class Collapsed : Expandable
{
    public Collapsed(int index, Action<int> toggle) : base(index, toggle)
    {
    }
}

public class CollapsibleRegionsMachine : IEnumerable<(Outline outline, int index)>
{
    private readonly int _lineCount;
    private readonly Func<HashSet<int>?> _collapsedLineIndicesGetter;
    public (Outline, int) this[int index] => _regions[index];
    public int LineCount => _regions.Count;

    private readonly List<(Outline, int)> _regions;
    private readonly Dictionary<int, int> _collapsibleRegions = new();
    private readonly Action<int> _toggleAction;

    private readonly HashSet<int> _collapsedLines = new();

    public CollapsibleRegionsMachine(int lineCount, (int start, int length)[] collapsibleRegions,
        Func<HashSet<int>?> collapsedLineIndicesGetter)
    {
        _lineCount = lineCount;
        _collapsedLineIndicesGetter = collapsedLineIndicesGetter;
        foreach (var (start, length) in collapsibleRegions)
        {
            if (length > _collapsibleRegions.GetValueOrDefault(start))
                _collapsibleRegions[start] = length;
        }

        _regions = new List<(Outline, int)>(_collapsibleRegions.Count);
        _toggleAction = Toggle;
        if (collapsedLineIndicesGetter() is { } collapsedLines)
            UpdateCollapsedLines(collapsedLines);
        else
            Update();
    }

    public void UpdateCollapsedLines(HashSet<int> collapsedLines)
    {
        _collapsedLines.Clear();
        foreach (var start in collapsedLines)
        {
            if (_collapsibleRegions.ContainsKey(start))
                _collapsedLines.Add(start);
        }

        Update();
    }

    public bool IsCollapsed(int sourceLineNumber)
    {
        return _collapsedLines.Contains(sourceLineNumber);
    }

    public event Action? Changed;

    private void Update()
    {
        _regions.Clear();
        var expandedStartsByEnd = new Dictionary<int, int>();
        for (var i = 0; i < _lineCount; i++)
        {
            if (_collapsibleRegions.TryGetValue(i, out var length))
            {
                if (_collapsedLines.Contains(i))
                {
                    _regions.Add((new Collapsed(i, _toggleAction), i));
                    i += length - 1;
                }
                else
                {
                    _regions.Add((new ExpandedUpper(i, _toggleAction), i));
                    expandedStartsByEnd[i + length - 1] = i;
                }
            }
            else if (expandedStartsByEnd.TryGetValue(i, out var start))
            {
                _regions.Add((new ExpandedLower(start, _toggleAction), i));
            }
            else
            {
                _regions.Add((Outline.None, i));
            }
        }

        if (_collapsedLineIndicesGetter() is { } shared)
        {
            shared.Clear();
            shared.UnionWith(_collapsedLines);
        }

        Changed?.Invoke();
    }

    private void Toggle(int start)
    {
        if (!_collapsedLines.Remove(start))
            _collapsedLines.Add(start);
        Update();
    }

    public void ExpandRecursively()
    {
        _collapsedLines.Clear();
        Update();
    }

    public bool HasCollapsedRegions() => _collapsedLines.Count != 0;

    public void CollapseRecursively()
    {
        _collapsedLines.UnionWith(_collapsibleRegions.Keys);
        Update();
    }

    public bool HasExpandedRegions() => _collapsedLines.Count < _collapsibleRegions.Count;

    public IEnumerator<(Outline, int)> GetEnumerator()
    {
        for (var i = 0; i < LineCount; i++)
        {
            yield return this[i];
        }
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }
}
