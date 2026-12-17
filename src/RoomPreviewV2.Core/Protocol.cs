using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RoomPreviewV2.Core
{
    public sealed class ProtocolMessage
    {
        public string Type = "";
        public SortedDictionary<string, string> Args = new SortedDictionary<string, string>(StringComparer.Ordinal);

        public ProtocolMessage Set(string k, string v) { Args[k] = v ?? ""; return this; }
        public string Get(string k, string def = "")
        {
            string v;
            return Args.TryGetValue(k, out v) ? v : def;
        }
        public int GetInt(string k, int def = 0)
        {
            int v;
            return int.TryParse(Get(k), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : def;
        }
        public long GetLong(string k, long def = 0)
        {
            long v;
            return long.TryParse(Get(k), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : def;
        }

        public string Encode()
        {
            var sb = new StringBuilder();
            sb.Append(Type);
            foreach (var kv in Args)
            {
                sb.Append('|').Append(kv.Key).Append('=').Append(Uri.EscapeDataString(kv.Value ?? ""));
            }
            return sb.ToString();
        }

        public static bool TryParse(string line, out ProtocolMessage msg, out string error)
        {
            msg = null; error = "";
            if (string.IsNullOrEmpty(line)) { error = "empty"; return false; }
            string[] p = line.Split('|');
            if (p.Length == 0 || p[0].Length == 0) { error = "no_type"; return false; }
            var m = new ProtocolMessage { Type = p[0] };
            for (int i = 1; i < p.Length; i++)
            {
                string seg = p[i];
                int eq = seg.IndexOf('=');
                if (eq <= 0) { error = "bad_arg"; return false; }
                string k = seg.Substring(0, eq);
                string v;
                try { v = Uri.UnescapeDataString(seg.Substring(eq + 1)); }
                catch { error = "bad_escape"; return false; }
                m.Args[k] = v;
            }
            msg = m;
            return true;
        }
    }

    public static class Protocol
    {
        public const int Version = 2;
        public const string Prefix = "RV2";

        public static ProtocolMessage Hello(string build, string session, string client, string name)
        {
            return new ProtocolMessage { Type = "HELLO" }
                .Set("v", Version.ToString(CultureInfo.InvariantCulture))
                .Set("build", build ?? "-")
                .Set("session", session ?? "-")
                .Set("client", client ?? "-")
                .Set("name", name ?? "");
        }

        public static ProtocolMessage Snapshot(Snapshot s)
        {
            string text = SnapshotCodec.Encode(s);
            string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(text ?? ""));
            return new ProtocolMessage { Type = "SNAP" }.Set("snapb64", b64);
        }

        public static bool TrySnapshot(ProtocolMessage m, out Snapshot s, out string error)
        {
            s = null; error = "";
            if (m == null || m.Type != "SNAP") { error = "type"; return false; }
            string b64 = m.Get("snapb64", "");
            if (string.IsNullOrEmpty(b64)) { error = "no_snapb64"; return false; }
            string text;
            try { text = Encoding.UTF8.GetString(Convert.FromBase64String(b64)); }
            catch { error = "bad_b64"; return false; }
            return SnapshotCodec.TryDecode(text, out s, out error);
        }

        public static ProtocolMessage Op(PlacementOp op)
        {
            var m = new ProtocolMessage { Type = "OP" }
                .Set("seq", op.Seq.ToString(CultureInfo.InvariantCulture))
                .Set("client", op.ClientId ?? "")
                .Set("kind", OpKinds.ToWire(op.Kind))
                .Set("id", op.Id ?? "");
            if (op.Kind != OpKind.Delete && op.Rec != null)
            {
                m.Set("rec", op.Rec.FieldsKey());
                if (!string.IsNullOrEmpty(op.Rec.CustomPayload)) m.Set("cust", op.Rec.CustomPayload);
            }
            return m;
        }

        public static bool TryOp(ProtocolMessage m, out PlacementOp op, out string error)
        {
            op = null; error = "";
            if (m == null || m.Type != "OP") { error = "type"; return false; }
            OpKind kind;
            if (!OpKinds.TryParse(m.Get("kind"), out kind)) { error = "kind"; return false; }
            string id = PlacementRecord.SanitizeId(m.Get("id"));
            if (id.Length == 0) { error = "id"; return false; }
            long seq;
            if (!long.TryParse(m.Get("seq"), NumberStyles.Integer, CultureInfo.InvariantCulture, out seq) || seq <= 0) { error = "seq"; return false; }
            var o = new PlacementOp { Seq = seq, ClientId = m.Get("client"), Kind = kind, Id = id };
            if (kind != OpKind.Delete)
            {
                PlacementRecord r;
                if (!TryParseFields(m.Get("rec"), out r, out error)) return false;
                r.Id = id;
                r.CustomPayload = m.Get("cust", "");
                o.Rec = r;
            }
            op = o;
            return true;
        }

        public static ProtocolMessage Patch(AppliedOp a)
        {
            var m = new ProtocolMessage { Type = "PATCH" }
                .Set("rev", a.Rev.ToString(CultureInfo.InvariantCulture))
                .Set("seq", a.Seq.ToString(CultureInfo.InvariantCulture))
                .Set("client", a.ClientId ?? "")
                .Set("kind", OpKinds.ToWire(a.Kind))
                .Set("id", a.Id ?? "")
                .Set("fixed", a.ParentFixed ? "1" : "0");
            if (a.Kind == OpKind.Delete && a.CascadeIds != null && a.CascadeIds.Count > 0)
                m.Set("extra", string.Join(",", a.CascadeIds.ToArray()));
            if (a.Kind != OpKind.Delete && a.Result != null)
            {
                m.Set("rec", a.Result.FieldsKey());
                if (!string.IsNullOrEmpty(a.Result.CustomPayload)) m.Set("cust", a.Result.CustomPayload);
            }
            return m;
        }

        public static bool TryPatch(ProtocolMessage m, out AppliedOp a, out string error)
        {
            a = null; error = "";
            if (m == null || m.Type != "PATCH") { error = "type"; return false; }
            OpKind kind;
            if (!OpKinds.TryParse(m.Get("kind"), out kind)) { error = "kind"; return false; }
            string id = PlacementRecord.SanitizeId(m.Get("id"));
            if (id.Length == 0) { error = "id"; return false; }
            int rev = m.GetInt("rev", -1);
            long seq; long.TryParse(m.Get("seq"), NumberStyles.Integer, CultureInfo.InvariantCulture, out seq);
            if (rev < 0) { error = "rev"; return false; }
            var r = new AppliedOp
            {
                Rev = rev,
                Seq = seq,
                ClientId = m.Get("client"),
                Kind = kind,
                Id = id,
                ParentFixed = m.Get("fixed") == "1"
            };
            if (kind != OpKind.Delete)
            {
                PlacementRecord rec;
                if (!TryParseFields(m.Get("rec"), out rec, out error)) return false;
                rec.Id = id; rec.Rev = rev;
                rec.CustomPayload = m.Get("cust", "");
                r.Result = rec;
            }
            else
            {
                string extra = m.Get("extra", "");
                if (!string.IsNullOrEmpty(extra))
                {
                    var ids = new List<string>();
                    string[] parts = extra.Split(',');
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string xid = PlacementRecord.SanitizeId(parts[i]);
                        if (xid.Length > 0) ids.Add(xid);
                    }
                    if (ids.Count > 0) r.CascadeIds = ids;
                }
            }
            a = r;
            return true;
        }

        public static ProtocolMessage Resync(int rev)
        {
            return new ProtocolMessage { Type = "RESYNC" }.Set("rev", rev.ToString(CultureInfo.InvariantCulture));
        }
        public static ProtocolMessage Pong(long ticks) { return new ProtocolMessage { Type = "PONG" }.Set("t", ticks.ToString(CultureInfo.InvariantCulture)); }
        public static ProtocolMessage Nack(string why) { return new ProtocolMessage { Type = "NACK" }.Set("why", why ?? "-"); }

        /// <summary>Parse the canonical FieldsKey string (9 fields) into a record (Id/Rev left empty).</summary>
        public static bool TryParseFields(string s, out PlacementRecord rec, out string error)
        {
            rec = null; error = "";
            if (string.IsNullOrEmpty(s)) { error = "empty_fields"; return false; }
            string[] f = s.Split('|');
            if (f.Length != 9) { error = "fields_count"; return false; }
            int item;
            if (!int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out item)) { error = "item"; return false; }
            string[] xyz = f[3].Split(',');
            if (xyz.Length != 3) { error = "pos"; return false; }
            float x, y, z, rot;
            if (!PlacementRecord.TryF(xyz[0], out x) || !PlacementRecord.TryF(xyz[1], out y) || !PlacementRecord.TryF(xyz[2], out z) ||
                !PlacementRecord.TryF(f[4], out rot)) { error = "posnum"; return false; }
            float? voff, scale, rotspd;
            if (!PlacementRecord.TryFOpt(f[5], out voff) || !PlacementRecord.TryFOpt(f[6], out scale) || !PlacementRecord.TryFOpt(f[7], out rotspd))
            { error = "optnum"; return false; }
            rec = new PlacementRecord
            {
                ItemId = item,
                ParentId = PlacementRecord.SanitizeRef(f[1]),
                ZoneId = PlacementRecord.SanitizeRef(f[2]),
                X = PlacementRecord.NormF(x), Y = PlacementRecord.NormF(y), Z = PlacementRecord.NormF(z),
                Rot = PlacementRecord.NormF(rot),
                VOff = voff, Scale = scale, RotSpeed = rotspd,
                CustomHash = string.IsNullOrEmpty(f[8]) ? "-" : f[8]
            };
            return true;
        }
    }
}
