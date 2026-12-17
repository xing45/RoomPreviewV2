using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RoomPreview
{
    /// <summary>
    /// T-145 B-plan: guest snapshot -> brand-new empty slot (max+1, never overwrite) ->
    /// SelectCurrentUserRoomIdRequest -> native entry (mod pushes MoveRoomEditRequest after reload).
    /// Only the temp slot and CurrentSelectUserRoomId.bin are touched; backup + restore on close.
    /// </summary>
    internal static class SlotInjector
    {
        private const string Prefix = "PASSWORD_NOT_IN_USE_";
        private const string BinName = "CurrentSelectUserRoomId.bin";

        private static string _slotPath;
        private static string _backupPath;
        private static bool _hadBin;
        // d288: only delete CurrentSelectUserRoomId.bin on Cleanup when THIS session actually wrote it
        // (old code deleted any existing bin when _hadBin==false, even if WriteSelectFile was never called;
        // d286 friend log: slotinject_restore bin=deleted backup=- on quit wiped the real selection file).
        private static bool _binWrittenByUs;




        /// <summary>C50: drop the mod guest slot this session created (never the origin slot, never a
        /// slot whose room id does not match ours). Source slots stay untouched.</summary>
        public static void DiscardSlot(int slot, int expectRoomId)
        {
            try
            {
                if (slot < 0) return;
                string dir = SaveStore.DefaultDir();
                string path = Path.Combine(dir, "RoomSaveDataV2_" + slot + ".bin");
                if (!File.Exists(path)) return;
                int rid = RoomIdOfSlot(slot);
                if (expectRoomId >= 0 && rid != expectRoomId)
                {
                    GameBridge.Log("guest_slot_discard=skip slot=" + slot + " rid=" + rid +
                                   " expect=" + expectRoomId);
                    return;
                }
                long size = new FileInfo(path).Length;
                File.Delete(path);
                if (_slotPath != null &&
                    string.Equals(_slotPath, path, StringComparison.OrdinalIgnoreCase)) _slotPath = null;
                GameBridge.Log("guest_slot_discard=1 slot=" + slot + " roomid=" + rid +
                               " size=" + size);
            }
            catch (Exception e) { GameBridge.Log("guest_slot_discard=err " + e.GetType().Name); }
        }

        public static void Cleanup()
        {
            try
            {
                if (_slotPath != null && File.Exists(_slotPath))
                {
                    File.Delete(_slotPath);
                    GameBridge.Log("slotinject_cleanup slot=" + Path.GetFileNameWithoutExtension(_slotPath) +
                                   " deleted=1 backup=" + (_backupPath ?? "-"));
                }
                RestoreBin();
            }
            catch (Exception e)
            {
                GameBridge.Log("slotinject_cleanup err=" + e.GetType().Name);
            }
            finally
            {
                _slotPath = null;
                _backupPath = null;
                _hadBin = false;
                _binWrittenByUs = false;
            }
        }

        /// <summary>
        /// T-173: write CurrentSelectUserRoomId.bin directly (no DI push).
        /// 48 B = salt16 + IV16 + AES-128-CBC/PKCS7(6 B plain: 01 01 &lt;i32 roomId LE&gt;).
        /// Backs up first; readback must decrypt to the same roomId.
        /// </summary>
        public static bool WriteSelectFile(int roomId, out string err)
        {
            err = null;
            try
            {
                string dir = SaveStore.DefaultDir();
                if (!Directory.Exists(dir)) { err = "save_dir_missing"; return false; }
                string bin = Path.Combine(dir, "CurrentSelectUserRoomId.bin");

                BackupBin(dir);

                byte[] plain = new byte[6];
                plain[0] = 1;
                plain[1] = 1;
                byte[] id = BitConverter.GetBytes(roomId);
                Buffer.BlockCopy(id, 0, plain, 2, 4);

                byte[] salt = RandomBytes(16);
                byte[] iv = RandomBytes(16);
                byte[] key;
                using (var kdf = new Rfc2898DeriveBytes(RoomProbe.SelectPassword, salt, 1000, HashAlgorithmName.SHA1))
                    key = kdf.GetBytes(16);

                using Aes aes = Aes.Create();
                aes.Key = key;
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using ICryptoTransform enc = aes.CreateEncryptor();
                byte[] ct = enc.TransformFinalBlock(plain, 0, plain.Length);
                if (ct.Length != 16) { err = "ct_len_" + ct.Length; GameBridge.Log("select_file fail err=" + err); return false; }

                byte[] raw = new byte[48];
                Buffer.BlockCopy(salt, 0, raw, 0, 16);
                Buffer.BlockCopy(iv, 0, raw, 16, 16);
                Buffer.BlockCopy(ct, 0, raw, 32, 16);
                if (!SaveFileGuard.BlockFile(bin)) { File.WriteAllBytes(bin, raw); _binWrittenByUs = true; }

                bool ok = RoomProbe.TryReadSelectRoomId(out int back) && back == roomId;
                GameBridge.Log("select_file write roomId=" + roomId +
                               " readback=" + (ok ? roomId : -1) + " ok=" + (ok ? 1 : 0));
                if (!ok)
                {
                    err = "readback";
                    GameBridge.Log("select_file fail err=readback");
                    return false;
                }
                return true;
            }
            catch (Exception e)
            {
                err = e.GetType().Name + ": " + e.Message;
                GameBridge.Log("select_file fail err=" + err);
                return false;
            }
        }

        /// <summary>T-175: room name of a written slot (plain JSON only; no account info).</summary>

        /// <summary>T-157: the slot T-157 will use, peeked before any write (for enter_begin logging).</summary>

        /// <summary>
        /// T-157: snapshot file (RoomSaveDataV2 format) -> brand-new slot at max+1, new unique room id,
        /// re-encrypted with the new slot password. Source file is read-only; any existing slot aborts.
        /// Decrypts the snapshot by trying slot passwords 0..999 (it came from another save slot).
        /// </summary>

        /// <summary>C50: guest snapshot bytes (P2P/import) -> mod free slot. Same RoomClone semantics as
        /// PrepareFromFile: rewrite Index/SlotId, encrypt with the target slot password, readback.
        /// Source bytes/slot stay read-only; never touches the origin slot.</summary>

        /// <summary>C50: roomId (UserRoomId.Index) of an existing slot, read-only.</summary>
        public static int RoomIdOfSlot(int slot)
        {
            try
            {
                string dir = SaveStore.DefaultDir();
                string path = Path.Combine(dir, "RoomSaveDataV2_" + slot + ".bin");
                if (!File.Exists(path)) return -1;
                byte[] raw = File.ReadAllBytes(path);
                if (!SaveStore.TryDecrypt(raw, slot, out byte[] plain, out _)) return -1;
                using JsonDocument doc = JsonDocument.Parse(plain);
                if (doc.RootElement.TryGetProperty("UserRoomId", out JsonElement u) &&
                    u.TryGetProperty("Index", out JsonElement ix) && ix.ValueKind == JsonValueKind.Number)
                    return ix.GetInt32();
            }
            catch { }
            return -1;
        }

        /// <summary>T-157 failure rollback: delete the temp slot and restore CurrentSelectUserRoomId.bin.</summary>



        /// <summary>P1.1: item count of a written slot, read back through the slot password.</summary>




        private static void BackupBin(string dir)
        {
            string bin = Path.Combine(dir, BinName);
            _hadBin = File.Exists(bin);
            if (!_hadBin) return;

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string backupDir = Path.Combine(SaveStore.BackupRoot(), "slotinject_" + stamp);
            Directory.CreateDirectory(backupDir);
            _backupPath = Path.Combine(backupDir, BinName);
            File.Copy(bin, _backupPath, true);
        }

        private static void RestoreBin()
        {
            string dir = SaveStore.DefaultDir();
            string bin = Path.Combine(dir, BinName);
            if (_backupPath != null && File.Exists(_backupPath))
            {
                File.Copy(_backupPath, bin, true);
                GameBridge.Log("slotinject_restore bin=1 backup=" + _backupPath);
            }
            else if (_binWrittenByUs && !_hadBin && File.Exists(bin))
            {
                File.Delete(bin);
                GameBridge.Log("slotinject_restore bin=deleted backup=-");
            }
        }

        private static byte[] RandomBytes(int n)
        {
            byte[] b = new byte[n];
            using var rng = RandomNumberGenerator.Create();
            rng.GetBytes(b);
            return b;
        }

    }
}
