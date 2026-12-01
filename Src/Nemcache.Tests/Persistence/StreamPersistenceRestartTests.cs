using System.Text;
using NUnit.Framework;
using Nemcache.Storage;
using Nemcache.Storage.IO;
using Nemcache.Storage.Persistence;

namespace Nemcache.Tests.Persistence
{
    /// <summary>
    /// End-to-end tests of the stream-log persistence against the real file system, wired the way the
    /// service wires it: restore first, then subscribe the persistence to the cache's notifications.
    /// </summary>
    [TestFixture]
    public class StreamPersistenceRestartTests
    {
        private string _dir = null!;
        private string _logPath = null!;
        private readonly IFileSystem _fs = new FileSystemWrapper();

        private sealed class Node : IDisposable
        {
            private readonly ICachePersistence _persistence;
            private readonly IDisposable _subscription;
            public MemCache Cache { get; }

            public Node(IFileSystem fs, string logPath, long compactThreshold)
            {
                Cache = new MemCache(1024 * 1024);
                var archiver = new StreamArchiver(fs, logPath, Cache, compactThreshold);
                var restorer = new CacheRestorer(Cache, fs, logPath);
                _persistence = new StreamPersistence(archiver, restorer);
                _persistence.Restore();
                _subscription = Cache.Notifications.Subscribe(_persistence);
            }

            public void Set(string key, string value) =>
                Cache.Store(key, 0, Encoding.UTF8.GetBytes(value), DateTime.MaxValue);

            public string? Get(string key) =>
                Cache.TryGet(key, out var entry) ? Encoding.UTF8.GetString(entry.Data) : null;

            public void Dispose()
            {
                _subscription.Dispose();
                _persistence.Dispose();
                Cache.Dispose();
            }
        }

        private Node Start(long compactThreshold = 1024 * 1024) => new(_fs, _logPath, compactThreshold);

        [SetUp]
        public void Setup()
        {
            _dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
            Directory.CreateDirectory(_dir);
            _logPath = Path.Combine(_dir, "cachelog.bin");
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, true);
        }

        [Test]
        public void StartsWithAnExistingLog()
        {
            using (var node = Start())
                node.Set("a", "1");

            Assert.DoesNotThrow(() => Start().Dispose());
        }

        [Test]
        public void ValuesSurviveRestart()
        {
            using (var node = Start())
            {
                node.Set("a", "1");
                node.Set("b", "2");
            }

            using (var node = Start())
            {
                Assert.That(node.Get("a"), Is.EqualTo("1"));
                Assert.That(node.Get("b"), Is.EqualTo("2"));
            }
        }

        [Test]
        public void WritesAfterARestartAreAppendedNotOverwritten()
        {
            using (var node = Start())
            {
                node.Set("a", "1");
                node.Set("b", "2");
            }

            using (var node = Start())
                node.Set("c", "3");

            using (var node = Start())
            {
                Assert.That(node.Get("a"), Is.EqualTo("1"));
                Assert.That(node.Get("b"), Is.EqualTo("2"));
                Assert.That(node.Get("c"), Is.EqualTo("3"));
            }
        }

        [Test]
        public void UpdatesAndDeletesSurviveRestart()
        {
            using (var node = Start())
            {
                node.Set("a", "old");
                node.Set("b", "gone");
                node.Set("a", "new");
                node.Cache.Remove("b");
            }

            using (var node = Start())
            {
                Assert.That(node.Get("a"), Is.EqualTo("new"));
                Assert.That(node.Get("b"), Is.Null);
            }
        }

        [Test]
        public void CompactionKeepsTheLatestValues()
        {
            // A tiny threshold forces several compactions while writing.
            using (var node = Start(compactThreshold: 256))
            {
                for (int i = 0; i < 200; i++)
                    node.Set($"key{i % 10}", $"value{i}");
            }

            using (var node = Start(compactThreshold: 256))
            {
                for (int k = 0; k < 10; k++)
                    Assert.That(node.Get($"key{k}"), Is.EqualTo($"value{190 + k}"));
            }
        }
    }
}
