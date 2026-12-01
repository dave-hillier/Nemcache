using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Nemcache.DynamoService.Routing
{
    /// <summary>
    /// Simple consistent hash ring for mapping keys to nodes.
    /// </summary>
    public class ConsistentHashRing : IRing
    {
        private readonly SortedDictionary<uint, string> _ring = new();
        private readonly int _virtualNodes;

        public ConsistentHashRing(IEnumerable<string> nodes, int virtualNodes = 100)
        {
            _virtualNodes = virtualNodes;
            foreach (var n in nodes)
            {
                AddNode(n);
            }
        }

        private static uint Hash(string key)
        {
            using var md5 = MD5.Create();
            var bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(key));
            return BitConverter.ToUInt32(bytes, 0);
        }

        public void AddNode(string node)
        {
            for (int i = 0; i < _virtualNodes; i++)
            {
                _ring[Hash($"{node}-{i}")] = node;
            }
        }

        public void RemoveNode(string node)
        {
            for (int i = 0; i < _virtualNodes; i++)
            {
                _ring.Remove(Hash($"{node}-{i}"));
            }
        }

        public string GetNode(string key)
        {
            if (_ring.Count == 0)
            {
                throw new InvalidOperationException("Hash ring is empty");
            }

            uint hash = Hash(key);
            foreach (var kv in _ring)
            {
                if (kv.Key >= hash)
                    return kv.Value;
            }
            return _ring[_ring.First().Key];
        }

        /// <summary>
        /// Returns <paramref name="count"/> nodes for <paramref name="key"/>: distinct physical nodes,
        /// walking clockwise from the key's position. Adjacent virtual nodes often belong to the same
        /// physical node, so those are skipped. If more nodes are requested than exist, the sequence of
        /// distinct nodes repeats.
        /// </summary>
        public IEnumerable<string> GetNodes(string key, int count)
        {
            if (_ring.Count == 0) throw new InvalidOperationException("Hash ring is empty");

            var keys = _ring.Keys.ToList();
            int start = keys.BinarySearch(Hash(key));
            if (start < 0) start = ~start;

            var distinct = new List<string>();
            var seen = new HashSet<string>();
            for (int i = 0; i < keys.Count && distinct.Count < count; i++)
            {
                var node = _ring[keys[(start + i) % keys.Count]];
                if (seen.Add(node))
                    distinct.Add(node);
            }

            return Enumerable.Range(0, count).Select(i => distinct[i % distinct.Count]).ToList();
        }
    }
}
