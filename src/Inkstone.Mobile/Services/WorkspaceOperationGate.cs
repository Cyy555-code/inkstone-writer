namespace Inkstone.Mobile.Services;

/// <summary>
/// Prevents a workspace replacement from overlapping AI operations that still hold
/// references to the current library. Multiple AI operations may run together, while
/// synchronization is exclusive.
/// </summary>
public sealed class WorkspaceOperationGate
{
    private readonly object _gate = new();
    private int _activeAiOperations;
    private bool _synchronizationActive;

    public int ActiveAiOperationCount
    {
        get
        {
            lock (_gate) return _activeAiOperations;
        }
    }

    public bool IsSynchronizationActive
    {
        get
        {
            lock (_gate) return _synchronizationActive;
        }
    }

    public IDisposable? TryBeginAiOperation()
    {
        lock (_gate)
        {
            if (_synchronizationActive) return null;
            _activeAiOperations++;
            return new Lease(this, synchronization: false);
        }
    }

    public IDisposable? TryBeginSynchronization()
    {
        lock (_gate)
        {
            if (_synchronizationActive || _activeAiOperations > 0) return null;
            _synchronizationActive = true;
            return new Lease(this, synchronization: true);
        }
    }

    private void Release(bool synchronization)
    {
        lock (_gate)
        {
            if (synchronization)
            {
                _synchronizationActive = false;
                return;
            }

            if (_activeAiOperations <= 0)
                throw new InvalidOperationException("AI operation lease count is inconsistent.");
            _activeAiOperations--;
        }
    }

    private sealed class Lease(WorkspaceOperationGate owner, bool synchronization) : IDisposable
    {
        private WorkspaceOperationGate? _owner = owner;

        public void Dispose() =>
            Interlocked.Exchange(ref _owner, null)?.Release(synchronization);
    }
}
