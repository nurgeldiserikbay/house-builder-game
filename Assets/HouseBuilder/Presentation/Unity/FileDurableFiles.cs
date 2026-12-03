using System.Collections.Generic;
using System.IO;
using HouseBuilder.Infrastructure.Persistence;

namespace HouseBuilder.Presentation.Unity
{
    /// <summary>
    /// Prototype file adapter for <see cref="IDurableFiles"/> (S3/IMP-07 smoke). Write keeps bytes pending in memory;
    /// Flush writes them with FileStream and Flush(true) (fsync on Android). NOT yet proven durable under power
    /// loss / process kill: that is the on-device crash test (SAVE-T20), not this smoke.
    /// </summary>
    public sealed class FileDurableFiles : IDurableFiles
    {
        private readonly string _root;
        private readonly Dictionary<string, byte[]> _pending = new Dictionary<string, byte[]>();

        public FileDurableFiles(string root)
        {
            _root = root;
            Directory.CreateDirectory(root);
        }

        private string PathOf(string name) => Path.Combine(_root, name);

        public byte[] Read(string name)
        {
            if (_pending.TryGetValue(name, out var p)) return (byte[])p.Clone();
            string path = PathOf(name);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }

        public void Write(string name, byte[] bytes) => _pending[name] = (byte[])bytes.Clone();

        public void Flush(string name)
        {
            if (!_pending.TryGetValue(name, out var bytes)) return;
            using (var fs = new FileStream(PathOf(name), FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            _pending.Remove(name);
        }
    }
}
