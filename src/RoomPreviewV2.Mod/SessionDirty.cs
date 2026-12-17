using System;
using System.IO;

namespace RoomPreview
{
    /// <summary>SP9-d67: dirty flag = a previous session did not restore.</summary>
    internal static class SessionDirty
    {
        private static string FilePath =>
            Path.Combine(SaveStore.BackupRoot(), "session_dirty.flag");

        public static bool Exists()
        {
            try { return File.Exists(FilePath); } catch { return false; }
        }

        public static void Mark()
        {
            bool ok = false;
            try
            {
                string dir = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(FilePath, DateTime.UtcNow.ToString("o"));
                ok = true;
            }
            catch (Exception e) { GameBridge.Log("session_dirty=write ok=0 err=" + e.GetType().Name); return; }
            GameBridge.Log("session_dirty=write ok=" + (ok ? 1 : 0));
        }

        public static void Clear()
        {
            bool ok = false;
            try
            {
                if (File.Exists(FilePath)) { File.Delete(FilePath); ok = true; }
                else ok = true;
            }
            catch (Exception e) { GameBridge.Log("session_dirty=del ok=0 err=" + e.GetType().Name); return; }
            GameBridge.Log("session_dirty=del ok=" + (ok ? 1 : 0));
        }
    }
}
