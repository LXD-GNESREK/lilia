using System.Collections.Concurrent;

namespace Lilia.Application.Concurrency
{
    public sealed class EconomyLockManager : IEconomyLockManager
    {
        private readonly ConcurrentDictionary<ulong, AsyncReaderWriterLock> _guildLocks = new();
        private readonly ConcurrentDictionary<(ulong GuildId, ulong UserId), SemaphoreSlim> _userLocks = new();

        public async Task<IDisposable> AcquireUserLockAsync(ulong guildId, ulong userId, CancellationToken ct = default)
        {
            var guildGate = _guildLocks.GetOrAdd(guildId, static _ => new AsyncReaderWriterLock());
            var sharedGuildLock = await guildGate.EnterReadAsync(ct);

            var userSemaphore = _userLocks.GetOrAdd((guildId, userId), static _ => new SemaphoreSlim(1, 1));
            try
            {
                await userSemaphore.WaitAsync(ct);
            }
            catch
            {
                sharedGuildLock.Dispose();
                throw;
            }

            return new CompositeReleaser(
                new SemaphoreReleaser(userSemaphore),
                sharedGuildLock);
        }

        public async Task<IDisposable> AcquireTwoUserLocksAsync(
            ulong guildId,
            ulong userA,
            ulong userB,
            CancellationToken ct = default)
        {
            if (userA == userB)
            {
                return await AcquireUserLockAsync(guildId, userA, ct);
            }

            ulong firstUser = Math.Min(userA, userB);
            ulong secondUser = Math.Max(userA, userB);

            var guildGate = _guildLocks.GetOrAdd(guildId, static _ => new AsyncReaderWriterLock());
            var sharedGuildLock = await guildGate.EnterReadAsync(ct);

            var firstSemaphore = _userLocks.GetOrAdd((guildId, firstUser), static _ => new SemaphoreSlim(1, 1));
            var secondSemaphore = _userLocks.GetOrAdd((guildId, secondUser), static _ => new SemaphoreSlim(1, 1));

            bool firstAcquired = false;
            try
            {
                await firstSemaphore.WaitAsync(ct);
                firstAcquired = true;
                await secondSemaphore.WaitAsync(ct);
            }
            catch
            {
                if (firstAcquired)
                {
                    firstSemaphore.Release();
                }

                sharedGuildLock.Dispose();
                throw;
            }

            return new CompositeReleaser(
                new SemaphoreReleaser(secondSemaphore),
                new SemaphoreReleaser(firstSemaphore),
                sharedGuildLock);
        }

        public Task<IDisposable> AcquireGuildExclusiveLockAsync(ulong guildId, CancellationToken ct = default)
        {
            var guildGate = _guildLocks.GetOrAdd(guildId, static _ => new AsyncReaderWriterLock());
            return guildGate.EnterWriteAsync(ct);
        }

        private sealed class SemaphoreReleaser : IDisposable
        {
            private readonly SemaphoreSlim _semaphore;
            private int _disposed;

            public SemaphoreReleaser(SemaphoreSlim semaphore)
            {
                _semaphore = semaphore;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    _semaphore.Release();
                }
            }
        }

        private sealed class CompositeReleaser : IDisposable
        {
            private readonly IDisposable[] _releasers;
            private int _disposed;

            public CompositeReleaser(params IDisposable[] releasers)
            {
                _releasers = releasers;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    foreach (var releaser in _releasers)
                    {
                        releaser.Dispose();
                    }
                }
            }
        }

        private sealed class AsyncReaderWriterLock
        {
            private readonly object _sync = new();
            private int _activeReaders;
            private bool _writerActive;
            private readonly LinkedList<TaskCompletionSource> _waitingWriters = new();
            private readonly LinkedList<TaskCompletionSource> _waitingReaders = new();

            public Task<IDisposable> EnterReadAsync(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();

                TaskCompletionSource tcs;
                LinkedListNode<TaskCompletionSource> node;

                lock (_sync)
                {
                    if (!_writerActive && _waitingWriters.Count == 0)
                    {
                        _activeReaders++;
                        return Task.FromResult<IDisposable>(new Releaser(this, isWriter: false));
                    }

                    tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    node = _waitingReaders.AddLast(tcs);
                }

                return WaitForReadAsync(tcs, node, ct);
            }

            private async Task<IDisposable> WaitForReadAsync(
                TaskCompletionSource tcs,
                LinkedListNode<TaskCompletionSource> node,
                CancellationToken ct)
            {
                using var registration = ct.Register(() =>
                {
                    lock (_sync)
                    {
                        if (node.List == _waitingReaders)
                        {
                            _waitingReaders.Remove(node);
                            tcs.TrySetCanceled(ct);
                        }
                    }
                });

                await tcs.Task.ConfigureAwait(false);
                return new Releaser(this, isWriter: false);
            }

            public Task<IDisposable> EnterWriteAsync(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();

                TaskCompletionSource tcs;
                LinkedListNode<TaskCompletionSource> node;

                lock (_sync)
                {
                    if (!_writerActive && _activeReaders == 0)
                    {
                        _writerActive = true;
                        return Task.FromResult<IDisposable>(new Releaser(this, isWriter: true));
                    }

                    tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    node = _waitingWriters.AddLast(tcs);
                }

                return WaitForWriteAsync(tcs, node, ct);
            }

            private async Task<IDisposable> WaitForWriteAsync(
                TaskCompletionSource tcs,
                LinkedListNode<TaskCompletionSource> node,
                CancellationToken ct)
            {
                using var registration = ct.Register(() =>
                {
                    List<TaskCompletionSource>? readersToWake = null;

                    lock (_sync)
                    {
                        if (node.List == _waitingWriters)
                        {
                            _waitingWriters.Remove(node);
                            tcs.TrySetCanceled(ct);

                            if (!_writerActive && _waitingWriters.Count == 0 && _waitingReaders.Count > 0)
                            {
                                readersToWake = DrainWaitingReadersLocked();
                            }
                        }
                    }

                    if (readersToWake != null)
                    {
                        foreach (var reader in readersToWake)
                        {
                            reader.TrySetResult();
                        }
                    }
                });

                await tcs.Task.ConfigureAwait(false);
                return new Releaser(this, isWriter: true);
            }

            private void ExitRead()
            {
                TaskCompletionSource? writerToWake = null;

                lock (_sync)
                {
                    _activeReaders--;
                    if (_activeReaders == 0 && _waitingWriters.Count > 0)
                    {
                        writerToWake = _waitingWriters.First!.Value;
                        _waitingWriters.RemoveFirst();
                        _writerActive = true;
                    }
                }

                writerToWake?.TrySetResult();
            }

            private void ExitWrite()
            {
                TaskCompletionSource? writerToWake = null;
                List<TaskCompletionSource>? readersToWake = null;

                lock (_sync)
                {
                    _writerActive = false;

                    if (_waitingWriters.Count > 0)
                    {
                        writerToWake = _waitingWriters.First!.Value;
                        _waitingWriters.RemoveFirst();
                        _writerActive = true;
                    }
                    else if (_waitingReaders.Count > 0)
                    {
                        readersToWake = DrainWaitingReadersLocked();
                    }
                }

                writerToWake?.TrySetResult();

                if (readersToWake != null)
                {
                    foreach (var reader in readersToWake)
                    {
                        reader.TrySetResult();
                    }
                }
            }

            private List<TaskCompletionSource> DrainWaitingReadersLocked()
            {
                var readers = new List<TaskCompletionSource>(_waitingReaders.Count);
                foreach (var reader in _waitingReaders)
                {
                    readers.Add(reader);
                }

                _activeReaders += readers.Count;
                _waitingReaders.Clear();
                return readers;
            }

            private sealed class Releaser : IDisposable
            {
                private readonly AsyncReaderWriterLock _owner;
                private readonly bool _isWriter;
                private int _disposed;

                public Releaser(AsyncReaderWriterLock owner, bool isWriter)
                {
                    _owner = owner;
                    _isWriter = isWriter;
                }

                public void Dispose()
                {
                    if (Interlocked.Exchange(ref _disposed, 1) == 0)
                    {
                        if (_isWriter)
                        {
                            _owner.ExitWrite();
                        }
                        else
                        {
                            _owner.ExitRead();
                        }
                    }
                }
            }
        }
    }
}
