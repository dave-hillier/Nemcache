using NUnit.Framework;
using Moq;
using Nemcache.Storage;
using Nemcache.Storage.IO;
using Nemcache.Storage.Persistence;
using ProtoBuf;
using System;
using System.IO;
using System.Text;

namespace Nemcache.Tests.Persistence
{
    [TestFixture]
    public class StreamArchiverTests
    {
        private MemCache _originalCache;
        private StreamArchiver _streamArchiver;
        private Mock<IFile> _mockFile;
        private MemoryStream _writeStream;
        private Mock<IFileSystem> _mockFileSystem;

        [TearDown]
        public void TearDown()
        {
            _streamArchiver.Dispose();
            _originalCache.Dispose();
        }

        [SetUp]
        public void Setup()
        {
            // TODO: test the archiver without a cache
            _originalCache = new MemCache(1000);
            _mockFile = new Mock<IFile>();

            _writeStream = new MemoryStream();
            _mockFile.Setup(s => s.Open(
                It.IsAny<string>(),
                It.Is<FileMode>(fm => fm == FileMode.Append),
                It.Is<FileAccess>(fa => fa == FileAccess.Write))).Returns(_writeStream);

            _mockFileSystem = new Mock<IFileSystem>();
            _mockFileSystem.SetupGet(fs => fs.File).Returns(_mockFile.Object);


            _streamArchiver = new StreamArchiver(_mockFileSystem.Object, "path", _originalCache, 1000);
            _originalCache.Notifications.Subscribe(_streamArchiver);
        }

        [Test]
        public void EnsureStoreWritesToJournal()
        {
            _originalCache.Store("my_key", 911, Encoding.ASCII.GetBytes("Payload"), new DateTime(2013, 04, 26));

            var output = _writeStream.ToArray();

            var notification = Serializer.DeserializeWithLengthPrefix<ArchiveEntry>(
                new MemoryStream(output), PrefixStyle.Fixed32);
            Assert.That(notification.Store, Is.Not.Null);
            Assert.That(notification.Store.Key, Is.EqualTo("my_key"));
            // TODO: rest of the data
        }

        [Test]
        public void LogIsNotOpenedUntilTheFirstWrite()
        {
            // The restorer reads the existing log at start-up, so the archiver must not hold it open yet.
            _mockFile.Verify(f => f.Open(It.IsAny<string>(), It.IsAny<FileMode>(), It.IsAny<FileAccess>()), Times.Never());
        }

        [Test]
        public void CompleteWillDisposeStream()
        {
            _originalCache.Store("my_key", 0, Encoding.ASCII.GetBytes("Payload"), DateTime.MaxValue);
            _streamArchiver.OnCompleted();
            Assert.That(_writeStream.CanWrite, Is.False); // TODO: Replace with a test double?
        }

        [Test]
        public void ErrorWillDisposeStream()
        {
            _originalCache.Store("my_key", 0, Encoding.ASCII.GetBytes("Payload"), DateTime.MaxValue);
            _streamArchiver.OnError(new Exception());
            Assert.That(_writeStream.CanWrite, Is.False); // TODO: Replace with a test double?
        }

        // 
    }
}