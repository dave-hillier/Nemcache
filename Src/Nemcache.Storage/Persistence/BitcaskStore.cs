using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Nemcache.Storage.IO;

namespace Nemcache.Storage.Persistence
{
    /// <summary>
    /// Minimal bitcask style store. Each Put appends a record to a data file and
    /// updates the in-memory index mapping keys to file offsets.
    /// This is a proof of concept only and not production ready.
    /// </summary>
    public class BitcaskStore : IDisposable
    {
        private readonly IFileSystem _fileSystem;
        private readonly string _directory;
        private readonly long _maxFileSize;
        private FileStream? _currentFile;
        private readonly bool _flushAfterWrite;
        private int _currentFileId;
        private readonly Dictionary<string, (int fileId, long offset, int length)> _index = new();
        public IEnumerable<string> Keys => _index.Keys;

        public BitcaskStore(IFileSystem fileSystem, string directory, long maxFileSize, bool flushAfterWrite = true)
        {
            _fileSystem = fileSystem;
            _directory = directory;
            _maxFileSize = maxFileSize;
            _flushAfterWrite = flushAfterWrite;
            Directory.CreateDirectory(directory);
            LoadIndex();
        }

        public void Put(string key, byte[] value)
        {
            EnsureFile();
            var offset = _currentFile!.Position;
            WriteEntry(_currentFile, key, value);
            if (_flushAfterWrite)
                _currentFile!.Flush();
            _index[key] = (_currentFileId, offset, value.Length);
        }

        public bool TryGet(string key, out byte[]? value)
        {
            value = null;
            if (!_index.TryGetValue(key, out var info))
                return false;

            var path = DataFilePath(info.fileId);
            using var stream = _fileSystem.File.Open(path, FileMode.Open, FileAccess.Read) as FileStream;
            stream!.Seek(info.offset, SeekOrigin.Begin);
            value = ReadEntry(stream).value;
            return true;
        }

        public void Delete(string key)
        {
            _index.Remove(key);
            EnsureFile();
            WriteEntry(_currentFile!, key, Array.Empty<byte>()); // tombstone
            if (_flushAfterWrite)
                _currentFile!.Flush();
        }

        public IEnumerable<KeyValuePair<string, byte[]>> Entries()
        {
            foreach (var key in _index.Keys)
            {
                if (TryGet(key, out var val) && val != null && val.Length > 0)
                    yield return new KeyValuePair<string, byte[]>(key, val);
            }
        }

        private void EnsureFile()
        {
            if (_currentFile == null || _currentFile.Length >= _maxFileSize)
            {
                _currentFileId++;
                var path = DataFilePath(_currentFileId);
                _currentFile = _fileSystem.File.Open(path, FileMode.OpenOrCreate, FileAccess.Write) as FileStream;
                _currentFile.Seek(0, SeekOrigin.End);
            }
        }

        private string DataFilePath(int id) => Path.Combine(_directory, $"data.{id}");

        private static void WriteEntry(Stream stream, string key, byte[] value)
        {
            var keyBytes = System.Text.Encoding.UTF8.GetBytes(key);
            var header = BitConverter.GetBytes(keyBytes.Length).Concat(BitConverter.GetBytes(value.Length)).ToArray();
            stream.Write(header, 0, header.Length);
            stream.Write(keyBytes, 0, keyBytes.Length);
            stream.Write(value, 0, value.Length);
        }

        private static (string key, byte[] value) ReadEntry(Stream stream)
        {
            Span<byte> header = stackalloc byte[8];
            stream.ReadExactly(header);
            var keyLen = BitConverter.ToInt32(header.Slice(0, 4));
            var valLen = BitConverter.ToInt32(header.Slice(4, 4));
            var keyBytes = new byte[keyLen];
            stream.ReadExactly(keyBytes);
            var valBytes = new byte[valLen];
            stream.ReadExactly(valBytes);
            return (System.Text.Encoding.UTF8.GetString(keyBytes), valBytes);
        }

        private void LoadIndex()
        {
            // Replay files oldest first. Order by numeric id: a string sort puts data.10 before data.2.
            foreach (var file in Directory.GetFiles(_directory, "data.*").OrderBy(ExtractId))
            {
                _currentFileId = Math.Max(_currentFileId, ExtractId(file));
                var fileId = ExtractId(file);
                long goodLength, fileLength;
                using (var stream = _fileSystem.File.Open(file, FileMode.Open, FileAccess.Read))
                {
                    goodLength = fileLength = stream.Length;
                    while (stream.Position < stream.Length)
                    {
                        var offset = stream.Position;
                        if (!TryReadEntry(stream, out var key, out var value))
                        {
                            goodLength = offset;
                            break;
                        }
                        if (value.Length == 0)
                            _index.Remove(key); // tombstone written by Delete
                        else
                            _index[key] = (fileId, offset, value.Length);
                    }
                }
                if (goodLength < fileLength)
                    TruncateTornTail(file, goodLength);
            }
        }

        /// <summary>
        /// Reads one record, or returns false if the stream ends part-way through it (a torn write).
        /// </summary>
        private static bool TryReadEntry(Stream stream, out string key, out byte[] value)
        {
            key = string.Empty;
            value = Array.Empty<byte>();
            Span<byte> header = stackalloc byte[8];
            if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length)
                return false;
            var keyLen = BitConverter.ToInt32(header.Slice(0, 4));
            var valLen = BitConverter.ToInt32(header.Slice(4, 4));
            if (keyLen < 0 || valLen < 0 || (long)keyLen + valLen > stream.Length - stream.Position)
                return false;
            var keyBytes = new byte[keyLen];
            stream.ReadExactly(keyBytes);
            value = new byte[valLen];
            stream.ReadExactly(value);
            key = System.Text.Encoding.UTF8.GetString(keyBytes);
            return true;
        }

        private void TruncateTornTail(string path, long length)
        {
            using var stream = _fileSystem.File.Open(path, FileMode.Open, FileAccess.Write);
            stream.SetLength(length);
        }

        private static int ExtractId(string path)
        {
            var name = Path.GetFileName(path);
            var parts = name.Split('.');
            return int.Parse(parts[1]);
        }

        public void Dispose()
        {
            _currentFile?.Dispose();
        }
    }
}
