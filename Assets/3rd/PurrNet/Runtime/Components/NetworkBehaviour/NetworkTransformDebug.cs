using System.IO;
using PurrNet.Logging;

namespace PurrNet
{
    // One file per transform. Keep the writer lazy so disabling diagnostics needs no allocation.
    internal struct NetworkTransformDebug
    {
        private StreamWriter _writer;

        public static string FormatPosition(in NetworkTransformState state)
        {
            if (state.data.absolutePosition.HasValue)
            {
                var a = state.data.absolutePosition.Value;
                return $"abs:{a.x:F4}|{a.y:F4}|{a.z:F4}";
            }

            var p = state.data.position;
            return p.HasValue ? $"{p.Value.x.value:F4}|{p.Value.y.value:F4}|{p.Value.z.value:F4}" : "na";
        }

        public bool Close()
        {
            if (_writer == null)
                return false;

            _writer.Dispose();
            _writer = null;
            return true;
        }

        public void Write(NetworkTransform source, bool isController, string line)
        {
            if (_writer == null)
            {
                var dir = Path.Combine(Path.GetTempPath(), "purrnet_nt_debug");
                Directory.CreateDirectory(dir);
                string role = source.isServer ? "server" : "client";
                int pid = System.Diagnostics.Process.GetCurrentProcess().Id;
                var path = Path.Combine(dir, $"nt_{role}_{source.name}_{pid}.log");
                _writer = new StreamWriter(path, false) { AutoFlush = true };
                var manager = source.networkManager;
                _writer.WriteLine(
                    $"start,time={System.DateTime.Now:HH:mm:ss.fff},level={source.adaptiveSyncLevel}," +
                    $"tickRate={(manager && manager.tickModule != null ? manager.tickModule.tickRate : 0)}," +
                    $"spacing={source.adaptiveSendSpacing},owner={source.owner},isServer={source.isServer}," +
                    $"isController={isController}");
                PurrLogger.Log($"[NT DEBUG] dumping to {path}", filePath: nameof(NetworkTransform) + ".cs");
            }

            _writer.WriteLine(line);
        }
    }
}
