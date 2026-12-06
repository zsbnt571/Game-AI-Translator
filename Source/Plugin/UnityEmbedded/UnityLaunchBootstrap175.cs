using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Fusion.UnityEmbedded
{
    // Legacy Mono compatible. This only queries an already listening local
    // broker; ordinary launches do not wait for Fusion or enable translation.
    internal static class UnityLaunchBootstrap175
    {
        static readonly string[] Keys = { "FUSION_UNITY_PIPE", "FUSION_UNITY_SECRET", "FUSION_UNITY_RESUME", "FUSION_UNITY_TRANSLATION_START", "FUSION_UNITY_STARTUP_FILE", "FUSION_GAME_FONT_PATH", "FUSION_GAME_FONT_FAMILY", "FUSION_GAME_FONT_INDEPENDENT" };
        internal static string NameFor(string exe)
        {
            using (var hash = SHA256.Create()) return "fusion-unity-launch-" + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(exe).ToUpperInvariant()))).Replace("-", "");
        }
        internal static bool Prepare()
        {
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FUSION_UNITY_PIPE"))) return true;
            try
            {
                string exe;
                using (var process = Process.GetCurrentProcess()) exe = process.MainModule.FileName;
                using (var pipe = UnityPipeStream.Connect(NameFor(exe), 0, () => false))
                using (var deadline = new Timer(_ => pipe.Dispose(), null, 1500, Timeout.Infinite))
                {
                    byte[] header = Read(pipe, 4);
                    int length = BitConverter.ToInt32(header, 0);
                    if (length <= 0 || length > 16384) return false;
                    var values = BridgeJson.Parse(Encoding.UTF8.GetString(Read(pipe, length))) as Dictionary<string, object>;
                    if (values == null || values.Count > Keys.Length) return false;
                    object pipeValue, secretValue;
                    if (!values.TryGetValue(Keys[0], out pipeValue) || !values.TryGetValue(Keys[1], out secretValue)) return false;
                    string name = pipeValue as string, secret = secretValue as string;
                    if (string.IsNullOrEmpty(name) || name.Length > 200 || name.IndexOfAny(new[] { '\\', '/', '\0' }) >= 0 || secret == null || secret.Length != 64) return false;
                    foreach (var item in values)
                        if (Array.IndexOf(Keys, item.Key) < 0 || !(item.Value is string) || ((string)item.Value).Length > 4096) return false;
                    pipe.Write(new byte[] { 1 }, 0, 1);
                    foreach (string key in Keys) Environment.SetEnvironmentVariable(key, values.ContainsKey(key) ? (string)values[key] : null);
                    return true;
                }
            }
            catch (Exception) { return false; } // Missing/expired broker keeps an ordinary launch ordinary.
        }
        static byte[] Read(Stream stream, int length)
        {
            var bytes = new byte[length]; int offset = 0;
            while (offset < length) { int count = stream.Read(bytes, offset, length - offset); if (count == 0) throw new EndOfStreamException(); offset += count; }
            return bytes;
        }
    }
}
