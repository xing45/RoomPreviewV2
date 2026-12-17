using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RoomPreview
{
    internal sealed class RoomMeta
    {
        public int Slot;
        public string Name;
        public int Items;
        public long Bytes;
        public string UpdatedAt;
        public string Path;

        public override string ToString()
        {
            return Slot + " | " + Name + " | " + Items + " | " + Bytes;
        }
    }

    internal static class SaveStore
    {
        private const string Prefix = "PASSWORD_NOT_IN_USE_";

        // d317: robust LocalLow path. The old LocalApplicationData.Replace("Local", "LocalLow") corrupted
        // paths when the Windows user name contained "Local" (e.g. C:\Users\LocalBoy\AppData\Local).
        public static string LocalLowDir()
        {
            try
            {
                string lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string appData = string.IsNullOrEmpty(lad) ? null : Path.GetDirectoryName(lad.TrimEnd('\\', '/'));
                if (string.IsNullOrEmpty(appData))
                {
                    string up = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrEmpty(up)) appData = Path.Combine(up, "AppData");
                }
                if (string.IsNullOrEmpty(appData)) return "";
                return Path.Combine(appData, "LocalLow");
            }
            catch { return ""; }
        }

        // d317: the SteamCloudSynced subfolder is named after the SteamID64; prefer the account we are logged in as
        // (multiple Steam accounts can share one Windows profile). Falls back to the old scan when Steam is not ready.
        private static string SelfAccountDir(string root)
        {
            try
            {
                ulong self = 0;
                try { self = ManagedSteam.SelfId(); } catch { self = 0; }
                if (self == 0) return null;
                string save = Path.Combine(root, self.ToString(), "SaveData");
                return Directory.Exists(save) ? save : null;
            }
            catch { return null; }
        }

        // d317: portable backup root (replaces hardcoded D:\gogh_backup). LocalLow beside the game's own data,
        // temp-dir fallback if that is not writable.
        public static string BackupRoot()
        {
            try
            {
                string ll = LocalLowDir();
                if (!string.IsNullOrEmpty(ll))
                {
                    string dir = Path.Combine(ll, "RoomPreviewV2", "backup");
                    try { Directory.CreateDirectory(dir); return dir; } catch { }
                }
            }
            catch { }
            try
            {
                string alt = Path.Combine(Path.GetTempPath(), "RoomPreviewV2_backup");
                Directory.CreateDirectory(alt);
                return alt;
            }
            catch { }
            return "RoomPreviewV2_backup";
        }

        public static string DefaultDir()
        {
            string localLow = LocalLowDir();
            string root = Path.Combine(localLow, "gogh Japan", "gogh", "SteamCloudSynced");
            try
            {
                string own = SelfAccountDir(root);
                if (own != null) return own;
            }
            catch { }
            if (!string.IsNullOrEmpty(localLow) && Directory.Exists(root))
            {
                try
                {
                    foreach (string acct in Directory.GetDirectories(root))
                    {
                        string save = Path.Combine(acct, "SaveData");
                        if (Directory.Exists(save)) return save;
                    }
                }
                catch { }
            }
            return Path.Combine(root, "unknown", "SaveData");
        }

        /// <summary>
        /// T-186/T-181: resolve the writable SaveData for the current account (read-only).
        /// One account → use it. Multiple → pick the most recently used CurrentSelectUserRoomId.bin;
        /// still ambiguous → err=dir_ambiguous (caller must abort, no write).
        /// </summary>
        public static bool TrySelectWriteDir(out string dir, out int accounts, out string via, out string err)
        {
            dir = null;
            accounts = 0;
            via = null;
            err = null;
            try
            {
                string localLow = LocalLowDir();
                string root = Path.Combine(localLow, "gogh Japan", "gogh", "SteamCloudSynced");
                if (string.IsNullOrEmpty(localLow) || !Directory.Exists(root)) { err = "dir_missing"; return false; }

                List<string> saves = new List<string>();
                foreach (string acct in Directory.GetDirectories(root))
                {
                    string save = Path.Combine(acct, "SaveData");
                    if (Directory.Exists(save)) saves.Add(save);
                }
                accounts = saves.Count;
                if (accounts == 0) { err = "dir_missing"; return false; }
                string ownDir = SelfAccountDir(root);
                if (ownDir != null) { dir = ownDir; via = "self"; return true; }
                if (accounts == 1) { dir = saves[0]; via = "single"; return true; }

                string best = null;
                DateTime bestAt = DateTime.MinValue;
                bool tie = false;
                foreach (string save in saves)
                {
                    string sel = Path.Combine(save, "CurrentSelectUserRoomId.bin");
                    if (!File.Exists(sel)) { tie = true; continue; }
                    DateTime at = File.GetLastWriteTimeUtc(sel);
                    if (at > bestAt) { bestAt = at; best = save; tie = false; }
                    else if (at == bestAt) tie = true;
                }
                if (best != null && !tie) { dir = best; via = "scan"; return true; }

                err = "dir_ambiguous";
                return false;
            }
            catch (Exception e) { err = e.GetType().Name; return false; }
        }

        public static List<RoomMeta> Scan(string dir, out int fail)
        {
            fail = 0;
            List<RoomMeta> list = new List<RoomMeta>();
            if (!Directory.Exists(dir)) return list;

            foreach (string p in Directory.GetFiles(dir, "RoomSaveDataV2_*.bin"))
            {
                Match m = Regex.Match(Path.GetFileNameWithoutExtension(p), @"^RoomSaveDataV2_(\d+)$");
                if (!m.Success) continue;
                int slot = int.Parse(m.Groups[1].Value);
                try
                {
                    byte[] raw = File.ReadAllBytes(p);
                    if (!TryDecrypt(raw, slot, out byte[] plain, out _)) { fail++; continue; }
                    using JsonDocument doc = JsonDocument.Parse(plain);
                    JsonElement root = doc.RootElement;
                    JsonElement wrapper = root.GetProperty("UserRoomDataWrapper");
                    string name = wrapper.TryGetProperty("RoomName", out JsonElement n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString() : "";
                    string updated = wrapper.TryGetProperty("UpdatedAt", out JsonElement u) && u.ValueKind == JsonValueKind.String
                        ? u.GetString() : File.GetLastWriteTime(p).ToString("yyyy-MM-dd HH:mm:ss");
                    int items = 0;
                    if (wrapper.TryGetProperty("UserRoomData", out JsonElement urd) &&
                        urd.TryGetProperty("UserRoomItemPlacementDataList", out JsonElement arr) &&
                        arr.ValueKind == JsonValueKind.Array)
                        items = arr.GetArrayLength();

                    list.Add(new RoomMeta
                    {
                        Slot = slot,
                        Name = name,
                        Items = items,
                        Bytes = raw.Length,
                        UpdatedAt = updated,
                        Path = p
                    });
                }
                catch
                {
                    fail++;
                }
            }

            list.Sort((a, b) => a.Slot.CompareTo(b.Slot));
            return list;
        }


        public static bool TryDecrypt(byte[] data, int slot, out byte[] plain, out string variant)
        {
            plain = null;
            variant = null;
            if (data == null || data.Length < 33) return false;
            byte[] salt = data[..16], iv = data[16..32];
            string pwd = Prefix + slot;

            foreach (string v in new[] { "aes-128", "aes-256" })
            {
                int keyLen = v == "aes-256" ? 32 : 16;
                try
                {
                    using Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(pwd, salt, 1000, HashAlgorithmName.SHA1);
                    using Aes aes = Aes.Create();
                    aes.Key = kdf.GetBytes(keyLen);
                    aes.IV = iv;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    using ICryptoTransform dec = aes.CreateDecryptor();
                    byte[] p = dec.TransformFinalBlock(data, 32, data.Length - 32);
                    int i = 0;
                    while (i < p.Length && (p[i] == (byte)' ' || p[i] == (byte)'\r' || p[i] == (byte)'\n' || p[i] == (byte)'\t')) i++;
                    if (i < p.Length && p[i] == (byte)'{')
                    {
                        plain = p;
                        variant = v;
                        return true;
                    }
                }
                catch (CryptographicException) { }
            }
            return false;
        }
    }
}
