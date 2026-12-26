using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using LogGrokX.Data.Symbols;
using LogGrokX.Localization;
using LogGrokX.Platform;

namespace LogGrokX.Symbols;

// Shows the PDB downloads of all call stacks in the title bar. Searches report from worker threads; the properties
// change only on the UI dispatcher.
public sealed class SymbolDownloadMonitor : ViewModelBase, IProgress<SymbolDownloadProgress>
{
    // Files found on the server quickly do not flash in the title bar.
    public static readonly TimeSpan IndicatorDelay = TimeSpan.FromMilliseconds(500);

    private readonly IUiDispatcher _dispatcher;
    private readonly object _sync = new();
    private readonly SortedDictionary<long, SymbolDownloadProgress> _downloads = new();
    private bool _updateQueued;
    private IUiTimer? _delay;
    private bool _isVisible;
    private bool _isIndeterminate = true;
    private double _progress;
    private string _text = string.Empty;
    private string _toolTip = string.Empty;

    public SymbolDownloadMonitor(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        CancelCommand = new DelegateCommand(() => CancelRequested?.Invoke());
    }

    public event Action? CancelRequested;

    public ICommand CancelCommand { get; }

    public bool IsVisible
    {
        get => _isVisible;
        private set => SetAndRaiseIfChanged(ref _isVisible, value);
    }

    // The size of at least one file is not known yet.
    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        private set => SetAndRaiseIfChanged(ref _isIndeterminate, value);
    }

    public double Progress
    {
        get => _progress;
        private set => SetAndRaiseIfChanged(ref _progress, value);
    }

    public string Text
    {
        get => _text;
        private set => SetAndRaiseIfChanged(ref _text, value);
    }

    public string ToolTip
    {
        get => _toolTip;
        private set => SetAndRaiseIfChanged(ref _toolTip, value);
    }

    public void Report(SymbolDownloadProgress value)
    {
        lock (_sync)
        {
            if (value.State == SymbolDownloadState.Finished)
                _downloads.Remove(value.Id);
            else
                _downloads[value.Id] = value;
            if (_updateQueued)
                return;
            _updateQueued = true;
        }

        if (_dispatcher.CheckAccess())
        {
            Update();
            return;
        }

        try
        {
            _dispatcher.Post(Update);
        }
        catch (InvalidOperationException)
        {
            // The application is shutting down.
        }
    }

    private void Update()
    {
        SymbolDownloadProgress[] downloads;
        lock (_sync)
        {
            _updateQueued = false;
            downloads = _downloads.Values.ToArray();
        }

        if (downloads.Length == 0)
        {
            _delay?.Dispose();
            _delay = null;
            IsVisible = false;
            return;
        }

        IsIndeterminate = downloads.Any(download => download.Total == null);
        Progress = IsIndeterminate ? 0 : GetPercent(downloads);
        Text = downloads.Length == 1
            ? Format(downloads[0])
            : $"{(IsIndeterminate ? FormatSize(downloads.Sum(download => download.Received)) : FormatPercent(Progress))} \u00B7 " +
              Strings.Format("SymbolDownloadFiles", downloads.Length);
        ToolTip = string.Join(Environment.NewLine, downloads.Select(Format).Prepend(Strings.Get("SymbolDownloadTitle")));
        if (!IsVisible && _delay == null)
            StartDelay();
    }

    private void StartDelay()
    {
        IUiTimer? timer = null;
        timer = _dispatcher.CreateTimer(IndicatorDelay, () =>
        {
            timer!.Dispose();
            if (!ReferenceEquals(_delay, timer))
                return;
            _delay = null;
            IsVisible = true;
        });
        _delay = timer;
        timer.Start();
    }

    // The status goes first, so a long file name does not push it out of the indicator.
    private static string Format(SymbolDownloadProgress download) => download switch
    {
        { State: SymbolDownloadState.Connecting } => Strings.Format("SymbolDownloadSearching", download.FileName),
        { Total: null } => $"{FormatSize(download.Received)} \u00B7 {download.FileName}",
        _ => $"{FormatPercent(GetPercent(download))} \u00B7 {download.FileName}"
    };

    private static double GetPercent(params SymbolDownloadProgress[] downloads) =>
        Math.Min(100, 100.0 * downloads.Sum(download => download.Received) / downloads.Sum(download => download.Total!.Value));

    private static string FormatPercent(double percent) => $"{Math.Floor(percent):0}%";

    private static string FormatSize(long bytes) =>
        Strings.Format("SymbolDownloadSize", bytes / (1024.0 * 1024.0));
}
