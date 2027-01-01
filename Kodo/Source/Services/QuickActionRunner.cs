// Licensed under the GNU GPL-v3.0
using System;
using System.Threading.Tasks;

namespace Kodo.QuickActions;

public sealed record QuickActionExecutionResult(bool Succeeded, Exception? Error);

public static class QuickActionRunner
{
    public static Task<QuickActionExecutionResult> RunAsync(Func<Task<bool>> action) =>
        RunAsync(action, static () => { });

    public static async Task<QuickActionExecutionResult> RunAsync(Func<Task<bool>> action, Action? onSuccess)
    {
        ArgumentNullException.ThrowIfNull(action);

        bool succeeded;
        try
        {
            succeeded = await action();
        }
        catch (Exception ex)
        {
            return new QuickActionExecutionResult(false, ex);
        }

        if (!succeeded) return new QuickActionExecutionResult(false, null);

        onSuccess?.Invoke();
        return new QuickActionExecutionResult(true, null);
    }
}

public sealed class QuickActionExecution
{
    private QuickActionExecution(Guid id) => Id = id;

    public Guid Id { get; }

    public static QuickActionExecution Begin() => new(Guid.NewGuid());
}

public static class QuickActionObservation
{
    public static Action Wrap(string actionId, Action? onSuccess, Action<string, Guid> record, QuickActionExecution? execution = null)
    {
        ArgumentNullException.ThrowIfNull(record);

        return () =>
        {
            onSuccess?.Invoke();
            record(actionId, execution?.Id ?? QuickActionExecution.Begin().Id);
        };
    }
}
