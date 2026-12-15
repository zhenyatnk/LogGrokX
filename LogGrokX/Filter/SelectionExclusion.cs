using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using LogGrokX.Localization;

namespace LogGrokX.Filter;

internal sealed class ExclusionCommand(Func<int, bool, Task> execute, bool excludeAllBut) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => parameter is int;

    public Task ExecuteAsync(int field) => execute(field, excludeAllBut);

    async void ICommand.Execute(object? parameter)
    {
        if (parameter is not int field)
            throw new InvalidOperationException($"Unexpected parameter: {parameter}");

        await ExecuteAsync(field);
    }
}

internal static class SelectionExclusion
{
    public static async Task ApplyAsync<T>(IEnumerable? selected, long count, object owner,
        BulkOperationService operations, Func<T, string> getValue, int indexedField,
        IFilterSettings filters, bool excludeAllBut)
    {
        var token = operations.Begin(Strings.Get(excludeAllBut ? "ExcludeAllBut" : "Exclude"), count, owner);
        try
        {
            var values = new HashSet<string>();
            await BulkSelection.ProcessAsync(selected?.OfType<T>() ?? Enumerable.Empty<T>(),
                line => values.Add(getValue(line) ?? string.Empty), token, operations.Report);
            token.ThrowIfCancellationRequested();
            if (excludeAllBut)
                filters.ExcludeAllExcept(indexedField, values);
            else
                filters.AddExclusions(indexedField, values);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            operations.Complete(token);
        }
    }
}
