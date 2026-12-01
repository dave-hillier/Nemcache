using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Nemcache.Storage.IO;
using Nemcache.Storage.Notifications;
using ProtoBuf;

namespace Nemcache.Storage.Persistence
{
    /// <summary>
    /// Appends cache notifications to a length-prefixed protobuf log, compacting the log down to the
    /// cache's current state once it grows past the threshold.
    /// </summary>
    /// <remarks>
    /// The log is opened lazily, on the first write, in append mode. That lets <see cref="CacheRestorer"/>
    /// read and compact the existing log during start-up before anything holds it open, and it means
    /// new entries never overwrite what is already there.
    /// </remarks>
    public class StreamArchiver : IObserver<ICacheNotification>, IDisposable
    {
        private readonly IFileSystem _fileSystem;
        private readonly string _cacheArchivePath;
        private readonly MemCache _memCache;
        private readonly long _compactThreshold;
        private Stream? _outputStream;
        private int _lastVersion;

        public StreamArchiver(IFileSystem fileSystem, string cacheArchivePath, MemCache memCache, long compactThreshold)
        {
            _fileSystem = fileSystem;
            _cacheArchivePath = cacheArchivePath;
            _memCache = memCache;
            _compactThreshold = compactThreshold;
        }

        public void OnNext(ICacheNotification value)
        {
            if (value is RetrieveNotification)
                return;

            var entry = CreateArchiveEntry(value);
            OnNotification(value.EventId, entry);
        }

        public void OnError(Exception error) => CloseOutput();

        public void OnCompleted() => CloseOutput();

        public void Dispose() => CloseOutput();

        private void OnNotification(int version, ArchiveEntry archiveEntry)
        {
            if (_lastVersion > version)
                return;

            if (Full)
            {
                // The compacted log is a snapshot of the cache, which already includes this change.
                CompactCache();
            }
            else
            {
                WriteSingleNotification(archiveEntry);
                _lastVersion = version;
            }
        }

        private Stream Output => _outputStream ??= _fileSystem.File.Open(_cacheArchivePath, FileMode.Append, FileAccess.Write);

        private bool Full => Output.Length > _compactThreshold;

        private void CloseOutput()
        {
            _outputStream?.Dispose();
            _outputStream = null;
        }

        private void CompactCache()
        {
            // Write the snapshot beside the log: File.Replace cannot move a file across file systems,
            // and the system temp directory is often a different one.
            var tempFileName = _cacheArchivePath + ".tmp";
            using (var newCache = _fileSystem.File.Open(tempFileName, FileMode.Create, FileAccess.Write))
            {
                var currentState = _memCache.CurrentState;
                var archiveEntries = currentState.Item2.Select(e => CreateArchiveEntry(e.Key, e.Value));
                WriteToFile(newCache, archiveEntries);
                _lastVersion = currentState.Item1;
            }

            // Close the current log before swapping it out, so later writes go to the new file rather
            // than the replaced one (and so the replace works on Windows, which refuses open files).
            CloseOutput();
            var destinationBackupFileName = _cacheArchivePath + ".bak";
            _fileSystem.File.Delete(destinationBackupFileName);
            _fileSystem.File.Replace(tempFileName, _cacheArchivePath, destinationBackupFileName, true);
        }

        public ArchiveEntry CreateArchiveEntry(string key, CacheEntry entry)
        {
            return new ArchiveEntry
                {
                    Store = new StoreNotification
                        {
                            Data = entry.Data,
                            EventId = entry.EventId,
                            Expiry = entry.Expiry,
                            Flags = entry.Flags,
                            Key = key,
                            Operation = StoreOperation.Add
                        }
                };
        }

        private void WriteToFile(Stream stream, IEnumerable<ArchiveEntry> newLog)
        {
            foreach (var archiveEntry in newLog)
            {
                Serializer.SerializeWithLengthPrefix(stream, archiveEntry, PrefixStyle.Fixed32);
            }
        }

        private void WriteSingleNotification(ArchiveEntry archiveEntry)
        {
            Serializer.SerializeWithLengthPrefix(Output, archiveEntry, PrefixStyle.Fixed32);
            Output.Flush();
        }

        private static ArchiveEntry CreateArchiveEntry(ICacheNotification notification)
        {
            var archiveEntry = new ArchiveEntry
                {
                    Store = notification as StoreNotification,
                    Clear = notification as ClearNotification,
                    Remove = notification as RemoveNotification,
                    Touch = notification as TouchNotification
                };
            return archiveEntry;
        }
    }
}