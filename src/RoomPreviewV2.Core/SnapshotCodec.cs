using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RoomPreviewV2.Core
{
    public sealed class Snapshot
    {
        public int Rev;
        public string Hash = "";
        public List<PlacementRecord> Records = new List<PlacementRecord>();
    }

    public static class SnapshotCodec
    {
        public static Snapshot FromDocument(RoomDocument doc)
        {
            if (doc == null) return new Snapshot();
            var s = new Snapshot { Rev = doc.Rev, Records = doc.SortedRecords() };
            s.Hash = RoomDocument.ComputeHash(s.Records);
            return s;
        }

        /// <summary>Text form: header line + canonical REC lines (sorted by id).</summary>
        public static string Encode(Snapshot s)
        {
            if (s == null) return "";
            var sb = new StringBuilder();
            int count = s.Records != null ? s.Records.Count : 0;
            string hash = s.Hash ?? RoomDocument.ComputeHash(s.Records ?? new List<PlacementRecord>());
            sb.Append("SNAPSHOT|v1|rev=").Append(s.Rev.ToString(CultureInfo.InvariantCulture))
              .Append("|count=").Append(count.ToString(CultureInfo.InvariantCulture))
              .Append("|hash=").Append(hash).Append('\n');
            if (s.Records != null)
            {
                for (int i = 0; i < s.Records.Count; i++) sb.Append(s.Records[i].ToCanonicalLine()).Append('\n');
                for (int i = 0; i < s.Records.Count; i++)
                {
                    PlacementRecord r = s.Records[i];
                    if (!string.IsNullOrEmpty(r.CustomPayload))
                        sb.Append("CUST|").Append(r.Id).Append('|').Append(Uri.EscapeDataString(r.CustomPayload)).Append('\n');
                }
            }
            return sb.ToString();
        }

        public static bool TryDecode(string text, out Snapshot snap, out string error)
        {
            snap = null; error = "";
            if (string.IsNullOrEmpty(text)) { error = "empty"; return false; }
            string[] lines = text.Replace("\r", "").Split('\n');
            if (lines.Length == 0) { error = "no_header"; return false; }
            string[] hp = lines[0].Split('|');
            if (hp.Length < 4 || hp[0] != "SNAPSHOT") { error = "bad_header"; return false; }
            int rev, count; string hash = "";
            if (!int.TryParse(hp[2].StartsWith("rev=") ? hp[2].Substring(4) : hp[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out rev)) { error = "bad_rev"; return false; }
            if (!int.TryParse(hp[3].StartsWith("count=") ? hp[3].Substring(6) : hp[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out count)) { error = "bad_count"; return false; }
            for (int i = 4; i < hp.Length; i++)
                if (hp[i].StartsWith("hash=", StringComparison.Ordinal)) hash = hp[i].Substring(5);
            var recs = new List<PlacementRecord>();
            var byId = new Dictionary<string, PlacementRecord>(StringComparer.Ordinal);
            for (int i = 1; i < lines.Length; i++)
            {
                string ln = lines[i];
                if (ln.Length == 0) continue;
                if (ln[0] == '\uFEFF') ln = ln.Substring(1);
                if (ln.StartsWith("CUST|", StringComparison.Ordinal))
                {
                    string[] cf = ln.Split('|');
                    if (cf.Length >= 3)
                    {
                        PlacementRecord cr;
                        if (byId.TryGetValue(cf[1], out cr))
                        {
                            try { cr.CustomPayload = Uri.UnescapeDataString(cf[2]); } catch { }
                        }
                    }
                    continue;
                }
                PlacementRecord r;
                if (!PlacementRecord.TryParseLine(ln, out r)) { error = "bad_rec_line_" + i; return false; }
                recs.Add(r);
                byId[r.Id] = r;
            }
            if (recs.Count != count) { error = "count_mismatch"; return false; }
            string real = RoomDocument.ComputeHash(recs);
            if (!string.IsNullOrEmpty(hash) && hash != "-" && !string.Equals(hash, real, StringComparison.Ordinal))
            { error = "hash_mismatch"; return false; }
            snap = new Snapshot { Rev = rev, Hash = real, Records = recs };
            return true;
        }

        public static bool Verify(Snapshot s, out string error)
        {
            error = "";
            if (s == null) { error = "null"; return false; }
            string real = RoomDocument.ComputeHash(s.Records ?? new List<PlacementRecord>());
            if (!string.IsNullOrEmpty(s.Hash) && s.Hash != "-" && !string.Equals(s.Hash, real, StringComparison.Ordinal))
            { error = "hash_mismatch"; return false; }
            if (s.Hash != real) s.Hash = real;
            return true;
        }
    }
}
