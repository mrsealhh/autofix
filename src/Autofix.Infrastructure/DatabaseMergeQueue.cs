using System.Collections.Concurrent;
using System.Data;
using Autofix.Application;
using Microsoft.EntityFrameworkCore;

namespace Autofix.Infrastructure;

/// <summary>
/// In-process semaphores on SQLite; PostgreSQL advisory locks for multi-instance
/// deployments. The lock is held for the lifetime of the returned lease.
/// </summary>
public sealed class DatabaseMergeQueue : IMergeQueue
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> LocalLocks = new();
    private readonly AutofixDbContext _db;

    public DatabaseMergeQueue(AutofixDbContext db)
    {
        _db = db;
    }

    public async Task<IAsyncDisposable> AcquireAsync(Guid repoId, CancellationToken cancellationToken = default)
    {
        var provider = _db.Database.ProviderName ?? string.Empty;
        if (!provider.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            var semaphore = LocalLocks.GetOrAdd(repoId, _ => new SemaphoreSlim(1, 1));
            await semaphore.WaitAsync(cancellationToken);
            return new LocalLease(semaphore);
        }

        var connection = _db.Database.GetDbConnection();
        var opened = false;
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
            opened = true;
        }

        var key = BitConverter.ToInt64(repoId.ToByteArray(), 0);
        try
        {
            await _db.Database.ExecuteSqlRawAsync(
                "SELECT pg_advisory_lock({0})",
                new object[] { key },
                cancellationToken);
            return new PostgresLease(_db, key, connection, opened);
        }
        catch
        {
            if (opened)
            {
                await connection.CloseAsync();
            }

            throw;
        }
    }

    private sealed class LocalLease : IAsyncDisposable
    {
        private readonly SemaphoreSlim _semaphore;
        private bool _released;

        public LocalLease(SemaphoreSlim semaphore)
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

    private sealed class PostgresLease : IAsyncDisposable
    {
        private readonly AutofixDbContext _db;
        private readonly long _key;
        private readonly System.Data.Common.DbConnection _connection;
        private readonly bool _opened;
        private bool _released;

        public PostgresLease(AutofixDbContext db, long key, System.Data.Common.DbConnection connection, bool opened)
        {
            _db = db;
            _key = key;
            _connection = connection;
            _opened = opened;
        }

        public async ValueTask DisposeAsync()
        {
            if (_released)
            {
                return;
            }

            _released = true;
            try
            {
                await _db.Database.ExecuteSqlRawAsync(
                    "SELECT pg_advisory_unlock({0})",
                    new object[] { _key });
            }
            finally
            {
                if (_opened && _connection.State == ConnectionState.Open)
                {
                    await _connection.CloseAsync();
                }
            }
        }
    }
}
