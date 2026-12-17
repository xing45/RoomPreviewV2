using System;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

namespace RoomPreview
{
    /// <summary>Local player avatar thumbnail (native multiplayer icon source) + network-safe JPEG shrink.
    /// Native game pipeline: CurrentAvatarSlotData.SlotId -> AvatarThumbnailLocalFileRepository.Load(slot)
    /// -> RoomMultiUserIconBytesShrinker.ShrinkToNetworkSafePngBytes -> RoomMultiUserProfile.UserIconBytes.
    /// We read the same on-disk thumbnail ({slot}_at.png) and shrink it to a small JPEG for RV2 ICON.</summary>
    internal static class AvatarIcons
    {
        // CurrentAvatarCustomsSlotDataLocalFileRepository.GetFilePassword() constant (4.1.2 GameAssembly)
        private const string SlotPassword = "Cjzhc!bvKV7N8HSnD%jrd6NhePp3rRky8Nb+2WsG";
        private const string SlotFileName = "CurrentAvatarCustomsSlotData.bin";
        private const string ThumbFolder = "AvatarSlotThumbnailImage";
        private const int NetSize = 128;
        private const int NetQuality = 85;

        private static DateTime _nextResolveAt = DateTime.MinValue;
        private static string _resolvedPath = "";
        private static int _resolvedSlot = -1;

        private static string _jpegKey = "";
        private static string _jpegHash = "";
        private static byte[] _jpegBytes;


        private static string SaveDataDir()
        {
            try
            {
                string dir; int accounts; string via, err;
                if (SaveStore.TrySelectWriteDir(out dir, out accounts, out via, out err) && !string.IsNullOrEmpty(dir))
                    return dir;
            }
            catch { }
            try { return SaveStore.DefaultDir(); } catch { return null; }
        }

        private static int ReadCurrentSlot(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return -1;
                byte[] raw = File.ReadAllBytes(path);
                if (raw.Length < 33) return -1;
                byte[] salt = new byte[16];
                byte[] iv = new byte[16];
                byte[] ct = new byte[raw.Length - 32];
                Array.Copy(raw, 0, salt, 0, 16);
                Array.Copy(raw, 16, iv, 0, 16);
                Array.Copy(raw, 32, ct, 0, ct.Length);
                foreach (int keyLen in new[] { 16, 32 })
                {
                    try
                    {
                        using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(SlotPassword, salt, 1000, HashAlgorithmName.SHA1))
                        using (Aes aes = Aes.Create())
                        {
                            aes.Key = kdf.GetBytes(keyLen);
                            aes.IV = iv;
                            aes.Mode = CipherMode.CBC;
                            aes.Padding = PaddingMode.PKCS7;
                            using (ICryptoTransform dec = aes.CreateDecryptor())
                            {
                                byte[] plain = dec.TransformFinalBlock(ct, 0, ct.Length);
                                if (plain == null || plain.Length == 0) continue;
                                // MemoryPack object layout: [header byte = member count][int32 SlotId LE]...
                                int slot = -1;
                                if (plain.Length >= 5) slot = BitConverter.ToInt32(plain, 1);
                                if (slot < -1 || slot > 10000)
                                {
                                    slot = plain.Length >= 4 ? BitConverter.ToInt32(plain, 0) : -1;
                                }
                                if (slot >= -1 && slot <= 10000) return slot;
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return -1;
        }

        /// <summary>Resolve the current avatar thumbnail file and a change key (path+slot+mtime+len).</summary>
        public static string GetLocalThumb(out string key)
        {
            key = "";
            try
            {
                string save = SaveDataDir();
                if (string.IsNullOrEmpty(save)) return null;
                string acct = Path.GetDirectoryName(save.TrimEnd('\\', '/'));
                if (string.IsNullOrEmpty(acct)) return null;
                string thumbs = Path.Combine(acct, ThumbFolder);
                if (!Directory.Exists(thumbs)) return null;

                if (DateTime.UtcNow >= _nextResolveAt || string.IsNullOrEmpty(_resolvedPath) || !File.Exists(_resolvedPath))
                {
                    _nextResolveAt = DateTime.UtcNow.AddSeconds(2);
                    string picked = null;
                    int slot = ReadCurrentSlot(Path.Combine(save, SlotFileName));
                    if (slot >= -1)
                    {
                        string p = Path.Combine(thumbs, slot + "_at.png");
                        if (File.Exists(p)) picked = p;
                    }
                    if (picked == null)
                    {
                        DateTime best = DateTime.MinValue;
                        try
                        {
                            foreach (string f in Directory.GetFiles(thumbs, "*_at.png"))
                            {
                                try
                                {
                                    DateTime t = File.GetLastWriteTimeUtc(f);
                                    if (t > best) { best = t; picked = f; }
                                }
                                catch { }
                            }
                        }
                        catch { }
                    }
                    _resolvedPath = picked ?? "";
                    _resolvedSlot = picked != null ? slot : -1;
                }

                if (string.IsNullOrEmpty(_resolvedPath)) return null;
                FileInfo fi = new FileInfo(_resolvedPath);
                if (!fi.Exists) return null;
                key = _resolvedPath + "|" + _resolvedSlot + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
                return _resolvedPath;
            }
            catch { return null; }
        }

        /// <summary>Network-safe (128x128 JPEG q85) avatar bytes for RV2 ICON, cached by thumbnail key.</summary>
        public static byte[] TryGetLocalJpeg(out string hash, out string key)
        {
            hash = "";
            key = "";
            try
            {
                string path = GetLocalThumb(out key);
                if (string.IsNullOrEmpty(path)) return null;
                if (_jpegBytes != null && _jpegKey == key)
                {
                    hash = _jpegHash;
                    return _jpegBytes;
                }
                byte[] png = File.ReadAllBytes(path);
                byte[] jpg = ShrinkToJpeg(png, NetSize, NetQuality);
                if (jpg == null || jpg.Length == 0) return null;
                _jpegKey = key;
                _jpegBytes = jpg;
                _jpegHash = Hash12(jpg);
                hash = _jpegHash;
                return _jpegBytes;
            }
            catch { return null; }
        }

        public static Texture2D LoadTexture(byte[] data, string name)
        {
            if (data == null || data.Length == 0) return null;
            try
            {
                Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(tex, data))
                {
                    try { UnityEngine.Object.Destroy(tex); } catch { }
                    return null;
                }
                try { tex.wrapMode = TextureWrapMode.Clamp; } catch { }
                try { tex.filterMode = FilterMode.Bilinear; } catch { }
                try { if (!string.IsNullOrEmpty(name)) tex.name = name; } catch { }
                return tex;
            }
            catch { return null; }
        }

        private static byte[] ShrinkToJpeg(byte[] png, int size, int quality)
        {
            Texture2D src = null;
            Texture2D dst = null;
            try
            {
                src = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!ImageConversion.LoadImage(src, png)) return null;
                int sw = src.width, sh = src.height;
                if (sw <= 0 || sh <= 0) return null;
                Color32[] sp = src.GetPixels32();
                if (sp == null || sp.Length < sw * sh) return null;
                Color32[] dp = new Color32[size * size];
                for (int y = 0; y < size; y++)
                {
                    int y0 = (int)((long)y * sh / size);
                    int y1 = (int)((long)(y + 1) * sh / size);
                    if (y1 <= y0) y1 = y0 + 1;
                    if (y1 > sh) y1 = sh;
                    for (int x = 0; x < size; x++)
                    {
                        int x0 = (int)((long)x * sw / size);
                        int x1 = (int)((long)(x + 1) * sw / size);
                        if (x1 <= x0) x1 = x0 + 1;
                        if (x1 > sw) x1 = sw;
                        int r = 0, g = 0, b = 0, a = 0, n = 0;
                        for (int yy = y0; yy < y1; yy++)
                        {
                            int row = yy * sw;
                            for (int xx = x0; xx < x1; xx++)
                            {
                                Color32 c = sp[row + xx];
                                r += c.r; g += c.g; b += c.b; a += c.a; n++;
                            }
                        }
                        if (n < 1) n = 1;
                        dp[y * size + x] = new Color32((byte)(r / n), (byte)(g / n), (byte)(b / n), (byte)(a / n));
                    }
                }
                dst = new Texture2D(size, size, TextureFormat.RGBA32, false);
                dst.SetPixels32(dp);
                dst.Apply(false, false);
                return ImageConversion.EncodeToJPG(dst, quality);
            }
            catch { return null; }
            finally
            {
                if (src != null) { try { UnityEngine.Object.Destroy(src); } catch { } }
                if (dst != null) { try { UnityEngine.Object.Destroy(dst); } catch { } }
            }
        }

        private static string Hash12(byte[] data)
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; data != null && i < data.Length; i++)
            {
                h ^= data[i];
                h *= 1099511628211UL;
            }
            return h.ToString("x16");
        }
    }
}
