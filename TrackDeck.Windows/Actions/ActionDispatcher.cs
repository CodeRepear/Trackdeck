using System.Threading.Channels;

namespace TrackDeck.Windows.Actions;

/// <summary>
/// Executes IAction instances off the input and hook threads on a dedicated background worker,
/// preserving ordering without ever stalling Raw Input or WH_MOUSE_LL.
/// </summary>
public sealed class ActionDispatcher : IDisposable
{
    private readonly Channel<IAction> _channel = Channel.CreateBounded<IAction>(new BoundedChannelOptions(64)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.DropOldest
    });

    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;
    private bool _disposed;

    public event Action<ActionResult>? ActionExecuted;

    public ActionDispatcher()
    {
        _worker = Task.Factory.StartNew(
            RunLoopAsync,
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();
    }

    public void Enqueue(IAction action)
    {
        if (_disposed)
            return;
        _channel.Writer.TryWrite(action);
    }

    private async Task RunLoopAsync()
    {
        try
        {
            await foreach (var action in _channel.Reader.ReadAllAsync(_cts.Token))
            {
                ActionResult result;
                try
                {
                    result = action.Execute();
                }
                catch (Exception ex)
                {
                    result = new ActionResult(false, $"Action failed: {ex.Message}");
                }

                ActionExecuted?.Invoke(result);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _channel.Writer.TryComplete();
        _cts.Cancel();
        try
        {
            _worker.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Swallow shutdown wait errors.
        }
        _cts.Dispose();
    }
}
