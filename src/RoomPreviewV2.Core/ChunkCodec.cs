using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RoomPreviewV2.Core
{
    /// <summary>Application-level chunking for RV2 messages that exceed the P2P text packet budget.
    /// Single frame:  RV2|&lt;ProtocolMessage.Encode()&gt;
    /// Chunk frame:   RV2C|mid|idx|total|len|crc|base64(utf8 bytes of the full message)
    /// </summary>
    public static class ChunkCodec
    {
        public const int MaxSingleFrame = 700;
        public const int ChunkBytes = 420;
        private static int _midSeq;

        public static uint Crc32(string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s ?? "");
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < b.Length; i++)
            {
                crc ^= b[i];
                for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? ((crc >> 1) ^ 0xEDB88320u) : (crc >> 1);
            }
            return ~crc;
        }

        public static List<string> Encode(string message)
        {
            var frames = new List<string>();
            if (string.IsNullOrEmpty(message)) return frames;
            byte[] bytes = Encoding.UTF8.GetBytes(message);
            if (message.Length + 4 <= MaxSingleFrame && message.IndexOf('\n') < 0)
            {
                frames.Add("RV2|" + message);
                return frames;
            }
            int total = (bytes.Length + ChunkBytes - 1) / ChunkBytes;
            if (total <= 0) total = 1;
            string mid = ((_midSeq++) & 0xFFFF).ToString("x4") + ((uint)message.GetHashCode()).ToString("x8");
            uint crc = Crc32(message);
            for (int i = 0; i < total; i++)
            {
                int off = i * ChunkBytes;
                int len = Math.Min(ChunkBytes, bytes.Length - off);
                string b64 = Convert.ToBase64String(bytes, off, len);
                frames.Add("RV2C|" + mid + "|" + i.ToString(CultureInfo.InvariantCulture) + "|" +
                           total.ToString(CultureInfo.InvariantCulture) + "|" +
                           bytes.Length.ToString(CultureInfo.InvariantCulture) + "|" +
                           crc.ToString("x8") + "|" + b64);
            }
            return frames;
        }

        public static bool TryParseSingle(string frame, out string message)
        {
            message = null;
            if (string.IsNullOrEmpty(frame) || frame.Length < 4) return false;
            if (frame.StartsWith("RV2|", StringComparison.Ordinal)) { message = frame.Substring(4); return true; }
            // Be tolerant: frames produced by ProtocolMessage.Encode() start directly with the type.
            if (frame.IndexOf('|') > 0 && char.IsUpper(frame[0])) { message = frame; return true; }
            return false;
        }
    }

    public sealed class ChunkAssembler
    {
        private sealed class Part
        {
            public int Total;
            public int Len;
            public uint Crc;
            public DateTime FirstAt;
            public string[] Chunks;
            public int Got;
        }

        private readonly Dictionary<string, Part> _parts = new Dictionary<string, Part>(StringComparer.Ordinal);
        private readonly int _maxParts;

        public ChunkAssembler(int maxParts = 8) { _maxParts = maxParts < 1 ? 1 : maxParts; }

        public void Reset() { _parts.Clear(); }

        /// <summary>Feed one raw P2P text frame. Returns true with the complete message when ready.</summary>
        public bool Feed(string frame, out string message)
        {
            message = null;
            if (string.IsNullOrEmpty(frame)) return false;
            if (!frame.StartsWith("RV2C|", StringComparison.Ordinal))
            {
                return ChunkCodec.TryParseSingle(frame, out message);
            }
            string[] f = frame.Split('|');
            if (f.Length < 7) return false;
            string mid = f[1];
            int idx, total, len;
            uint crc;
            if (!int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out idx) ||
                !int.TryParse(f[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out total) ||
                !int.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out len) ||
                !uint.TryParse(f[5], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out crc)) return false;
            if (idx < 0 || total <= 0 || total > 512 || idx >= total) return false;
            Expire();
            Part p;
            if (!_parts.TryGetValue(mid, out p))
            {
                if (_parts.Count >= _maxParts) return false;
                p = new Part { Total = total, Len = len, Crc = crc, FirstAt = DateTime.UtcNow, Chunks = new string[total] };
                _parts[mid] = p;
            }
            if (p.Total != total || p.Len != len || p.Crc != crc) return false;
            if (p.Chunks[idx] == null) { p.Chunks[idx] = f[6]; p.Got++; }
            if (p.Got < p.Total) return false;
            _parts.Remove(mid);
            var sb = new StringBuilder();
            for (int i = 0; i < p.Total; i++) sb.Append(p.Chunks[i]);
            byte[] bytes;
            try { bytes = Convert.FromBase64String(sb.ToString()); }
            catch { return false; }
            if (bytes.Length != p.Len) return false;
            string full = Encoding.UTF8.GetString(bytes);
            if (ChunkCodec.Crc32(full) != p.Crc) return false;
            message = full;
            return true;
        }

        private void Expire()
        {
            if (_parts.Count == 0) return;
            var now = DateTime.UtcNow;
            List<string> dead = null;
            foreach (var kv in _parts)
                if ((now - kv.Value.FirstAt).TotalSeconds > 15.0) (dead ?? (dead = new List<string>())).Add(kv.Key);
            if (dead != null) for (int i = 0; i < dead.Count; i++) _parts.Remove(dead[i]);
        }
    }
}
