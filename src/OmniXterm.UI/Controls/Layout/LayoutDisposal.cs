using System.Runtime.ExceptionServices;

namespace OmniXterm.UI.Controls.Layout;

internal static class LayoutDisposal
{
    public static void DisposeAllSync<T>(IEnumerable<T> items, Action<T> dispose)
    {
        List<Exception>? exceptions = null;
        foreach (T item in items)
        {
            try
            {
                dispose(item);
            }
            catch (Exception ex)
            {
                exceptions ??= [];
                exceptions.Add(ex);
            }
        }

        RethrowIfAny(exceptions);
    }

    public static async ValueTask DisposeAllAsync<T>(IEnumerable<T> items, Func<T, ValueTask> disposeAsync)
    {
        List<Exception>? exceptions = null;
        foreach (T item in items)
        {
            try
            {
                await disposeAsync(item).ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                exceptions ??= [];
                exceptions.Add(ex);
            }
        }

        RethrowIfAny(exceptions);
    }

    private static void RethrowIfAny(List<Exception>? exceptions)
    {
        if (exceptions is null || exceptions.Count == 0)
        {
            return;
        }

        if (exceptions.Count == 1)
        {
            ExceptionDispatchInfo.Capture(exceptions[0]).Throw();
        }

        throw new AggregateException(exceptions);
    }
}
