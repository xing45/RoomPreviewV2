using System;
using System.Globalization;

namespace RoomPreviewV2.Core
{
    /// <summary>One furniture placement in the shared room document. This is the single source of truth;
    /// Unity scene objects are only projections of these records.</summary>
    public sealed class PlacementRecord
    {
        public string Id = "";
        public int ItemId;
        public string ParentId = "";
        public string ZoneId = "";
        public float X, Y, Z;
        public float Rot;
        public float? VOff, Scale, RotSpeed;
        public string CustomHash = "-";
        /// <summary>Opaque custom-material payload produced by the game adapter (server just stores/forwards it).</summary>
        public string CustomPayload = "";
        public int Rev;

        public PlacementRecord Clone()
        {
            return new PlacementRecord
            {
                Id = Id,
                ItemId = ItemId,
                ParentId = ParentId ?? "",
                ZoneId = ZoneId ?? "",
                X = X, Y = Y, Z = Z,
                Rot = Rot,
                VOff = VOff, Scale = Scale, RotSpeed = RotSpeed,
                CustomHash = CustomHash ?? "-",
                CustomPayload = CustomPayload ?? "",
                Rev = Rev
            };
        }

        /// <summary>Canonical fields without id/rev. Used for change detection, hashing and wire records.</summary>
        public string FieldsKey()
        {
            return ItemId.ToString(CultureInfo.InvariantCulture) + "|" +
                   (ParentId ?? "") + "|" + (ZoneId ?? "") + "|" +
                   Fmt(X) + "," + Fmt(Y) + "," + Fmt(Z) + "|" +
                   Fmt(Rot) + "|" + FmtOpt(VOff) + "|" + FmtOpt(Scale) + "|" + FmtOpt(RotSpeed) + "|" +
                   CustomKey();
        }

        public string CustomKey()
        {
            return string.IsNullOrEmpty(CustomHash) ? "-" : CustomHash;
        }

        public string ToCanonicalLine()
        {
            return "REC|" + Rev.ToString(CultureInfo.InvariantCulture) + "|" + Id + "|" + FieldsKey();
        }

        public static bool TryParseLine(string line, out PlacementRecord rec)
        {
            rec = null;
            if (string.IsNullOrEmpty(line)) return false;
            string[] p = line.Split('|');
            if (p.Length != 12 || p[0] != "REC") return false;
            int rev;
            if (!int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out rev)) return false;
            string id = SanitizeId(p[2]);
            if (id.Length == 0) return false;
            int item;
            if (!int.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out item)) return false;
            string[] xyz = p[6].Split(',');
            if (xyz.Length != 3) return false;
            float x, y, z, rot;
            if (!TryF(xyz[0], out x) || !TryF(xyz[1], out y) || !TryF(xyz[2], out z) || !TryF(p[7], out rot)) return false;
            float? voff, scale, rotspd;
            if (!TryFOpt(p[8], out voff) || !TryFOpt(p[9], out scale) || !TryFOpt(p[10], out rotspd)) return false;
            rec = new PlacementRecord
            {
                Rev = rev,
                Id = id,
                ItemId = item,
                ParentId = SanitizeRef(p[4]),
                ZoneId = SanitizeRef(p[5]),
                X = NormF(x), Y = NormF(y), Z = NormF(z), Rot = NormF(rot),
                VOff = voff.HasValue ? NormF(voff.Value) : (float?)null,
                Scale = scale.HasValue ? NormF(scale.Value) : (float?)null,
                RotSpeed = rotspd.HasValue ? NormF(rotspd.Value) : (float?)null,
                CustomHash = string.IsNullOrEmpty(p[11]) ? "-" : p[11]
            };
            return true;
        }

        public static string SanitizeId(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new System.Text.StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-')
                    sb.Append(c);
            }
            return sb.ToString();
        }

        public static string SanitizeRef(string s)
        {
            if (string.IsNullOrEmpty(s) || s == "-") return "";
            var sb = new System.Text.StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '|' || c == '\r' || c == '\n' || c == ',') continue;
                if (char.IsWhiteSpace(c)) continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        public static float NormF(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return 0f;
            if (v == 0f) return 0f; // normalize -0
            return v;
        }

        public static float NormDeg(float r)
        {
            if (float.IsNaN(r) || float.IsInfinity(r)) return 0f;
            r %= 360f;
            if (r < 0f) r += 360f;
            if (r >= 359.9995f) r = 0f;
            return r == 0f ? 0f : r;
        }

        public static string Fmt(float v)
        {
            v = NormF(v);
            return v.ToString("G9", CultureInfo.InvariantCulture);
        }

        public static string FmtOpt(float? v)
        {
            if (!v.HasValue) return "n";
            float f = v.Value;
            if (float.IsNaN(f) || float.IsInfinity(f)) return "n";
            return Fmt(f);
        }

        public static bool TryF(string s, out float v)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) &&
                   !float.IsNaN(v) && !float.IsInfinity(v);
        }

        public static bool TryFOpt(string s, out float? v)
        {
            v = null;
            if (string.IsNullOrEmpty(s) || s == "n") return true;
            float f;
            if (!TryF(s, out f)) return false;
            v = f;
            return true;
        }
    }
}
