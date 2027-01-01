using System;
using System.Collections.Generic;
using System.Linq;
using LogGrokX.Controls.TextRender;
using LogGrokX.Platform;
using LogGrokX.Symbols;

namespace LogGrokX;

public sealed class DisplaySettingsMonitor : IDisposable
{
    private readonly IUiDispatcher _dispatcher;
    internal SettingsMonitor Settings { get; }
    internal SettingsSnapshot Current => Settings.Current;
    private const int MinimumCleanupInterval = 256;
    private readonly object _sync = new();
    private int _clientsUntilCleanup = MinimumCleanupInterval;
    private int _statesUntilCleanup = MinimumCleanupInterval;
    private readonly List<WeakReference<LinePartViewModel>> _clients = new();
    private readonly List<WeakReference<TextViewSharedFoldingState>> _foldingStates = new();
    private int _lastCollapseLimit;
    private IDisposable? _pending;
    private bool _queued;
    private bool _disposed;

    public DisplaySettingsMonitor(IUiDispatcher dispatcher, SettingsMonitor settings,
        CallStackSymbolService? symbols = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        Symbols = symbols;
        Settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _lastCollapseLimit = Settings.Current.Text.CollapseToLines;
        Settings.Changed += OnChanged;
        if (symbols != null)
            symbols.Reset += OnChanged;
    }

    internal CallStackSymbolService? Symbols { get; }

    internal void Post(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
            return;
        }

        lock (_sync)
        {
            if (_disposed) return;
            try { _dispatcher.Post(action); }
            catch (InvalidOperationException) { }
        }
    }

    internal void Register(LinePartViewModel client)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Add(_clients, client, ref _clientsUntilCleanup);
        }
    }

    internal void RegisterFoldingState(TextViewSharedFoldingState state)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Add(_foldingStates, state, ref _statesUntilCleanup);
        }
    }

    private static void Add<T>(List<WeakReference<T>> entries, T target, ref int remaining) where T : class
    {
        if (remaining == 0)
            RemoveDead(entries, ref remaining);
        entries.Add(new WeakReference<T>(target));
        remaining--;
    }

    private static void RemoveDead<T>(List<WeakReference<T>> entries, ref int remaining) where T : class
    {
        entries.RemoveAll(static reference => !reference.TryGetTarget(out _));
        // Count new registrations, since removing one dead entry can leave the list at the same size.
        remaining = Math.Max(MinimumCleanupInterval, entries.Count / 2);
    }

    private void OnChanged()
    {
        if (_dispatcher.CheckAccess())
        {
            Refresh();
            return;
        }

        lock (_sync)
        {
            if (_disposed || _queued) return;
            _queued = true;
            try { _pending = _dispatcher.Post(Refresh); }
            catch (InvalidOperationException) { _queued = false; }
        }
    }

    private void Refresh()
    {
        LinePartViewModel[] clients;
        TextViewSharedFoldingState[] foldingStates;
        var collapseLimitChanged = false;
        lock (_sync)
        {
            _pending = null;
            _queued = false;
            if (_disposed) return;
            RemoveDead(_clients, ref _clientsUntilCleanup);
            clients = _clients.Select(reference => reference.TryGetTarget(out var client) ? client : null)
                .OfType<LinePartViewModel>().ToArray();
            RemoveDead(_foldingStates, ref _statesUntilCleanup);
            foldingStates = _foldingStates.Select(reference => reference.TryGetTarget(out var state) ? state : null)
                .OfType<TextViewSharedFoldingState>().ToArray();
            var collapseLimit = Settings.Current.Text.CollapseToLines;
            collapseLimitChanged = collapseLimit != _lastCollapseLimit;
            _lastCollapseLimit = collapseLimit;
        }

        if (collapseLimitChanged)
            foreach (var state in foldingStates)
                state.ClearStoredStates();

        foreach (var client in clients)
            client.RefreshSettingsIfNeeded();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _pending?.Dispose();
            _pending = null;
            _clients.Clear();
            _foldingStates.Clear();
        }
        Settings.Changed -= OnChanged;
        if (Symbols != null)
            Symbols.Reset -= OnChanged;
    }
}
