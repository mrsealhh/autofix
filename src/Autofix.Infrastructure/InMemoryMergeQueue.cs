using System.Collections.Concurrent;
using Autofix.Application;

namespace Autofix.Infrastructure;

public sealed class InMemoryMergeQueue : IMergeQueue
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _locks = new();

    public async Task<IAsyncDisposable> AcquireAsync(Guid repoId, CancellationToken cancellationToken = default)
    {
        var semaphore = _locks.GetOrAdd(repoId, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(cancellationToken);
        return new Lease(semaphore);
    }

    private sealed class Lease : IAsyncDisposable
    {
        private readonly SemaphoreSlim _semaphore;
        private bool _released;

        public Lease(SemaphoreSlim semaphore)
        {
            _semaphore = semaphore;
        }

        public ValueTask DisposeAsync()
        {
            if (!_released)
            {
                _released = true;
                _semaphore.Release();
            }

            return ValueTask.CompletedTask;
        }
    }
}
