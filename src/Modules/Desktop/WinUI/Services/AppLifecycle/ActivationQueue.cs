using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppLifecycle;

namespace NiTorrent.App.Services.AppLifecycle;

public sealed class ActivationQueue(
    IServiceProvider services,
    ILogger<ActivationQueue> logger) : IActivationQueue, IDisposable
{
    private readonly Queue<AppActivationArguments> _pending = new();
    private readonly HashSet<AppActivationArguments> _accepted = new(ReferenceComparer.Instance);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private Task? _worker;
    private bool _ready;
    private bool _accepting = true;

    public void Enqueue(AppActivationArguments activationArgs)
    {
        ArgumentNullException.ThrowIfNull(activationArgs);

        lock (_gate)
        {
            if (!_accepting)
            {
                logger.LogWarning("Ignoring activation event because shutdown is in progress");
                return;
            }

            if (!_accepted.Add(activationArgs))
            {
                logger.LogDebug("Ignoring duplicate activation event");
                return;
            }

            _pending.Enqueue(activationArgs);
            logger.LogInformation("[Lifecycle] Activation queued: {ActivationKind}", ActivationLogFormatter.Describe(activationArgs));
            StartWorkerIfNeeded();
        }
    }

    public void StartProcessing()
    {
        lock (_gate)
        {
            _ready = true;
            StartWorkerIfNeeded();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Task? worker;
        lock (_gate)
        {
            _accepting = false;
            _pending.Clear();
            _accepted.Clear();
            worker = _worker;
        }

        _stop.Cancel();
        logger.LogInformation("[Lifecycle] Activation queue stopped accepting events");
        if (worker is not null)
            await worker.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private void StartWorkerIfNeeded()
    {
        if (_ready && _accepting && _pending.Count > 0 && _worker is null)
            _worker = Task.Run(ProcessPendingAsync);
    }

    private async Task ProcessPendingAsync()
    {
        var cancellationToken = _stop.Token;
        while (true)
        {
            AppActivationArguments activationArgs;
            lock (_gate)
            {
                if (!_accepting || !_pending.TryDequeue(out var pending))
                {
                    _worker = null;
                    return;
                }

                activationArgs = pending;
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                logger.LogInformation("[Lifecycle] Activation processing started: {ActivationKind}", ActivationLogFormatter.Describe(activationArgs));
                var activationService = services.GetRequiredService<IAppActivationService>();
                await activationService.HandleAsync(activationArgs, cancellationToken).ConfigureAwait(false);
                logger.LogInformation(
                    "[Lifecycle] Activation processed in {ElapsedMs} ms: {ActivationKind}",
                    elapsed.ElapsedMilliseconds,
                    ActivationLogFormatter.Describe(activationArgs));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogError(ex, "[Lifecycle] Activation processing failed: {ActivationKind}", ActivationLogFormatter.Describe(activationArgs));
            }
        }
    }

    public void Dispose() => _stop.Dispose();

    private sealed class ReferenceComparer : IEqualityComparer<AppActivationArguments>
    {
        public static ReferenceComparer Instance { get; } = new();

        public bool Equals(AppActivationArguments? x, AppActivationArguments? y)
            => ReferenceEquals(x, y);

        public int GetHashCode(AppActivationArguments obj)
            => RuntimeHelpers.GetHashCode(obj);
    }
}
