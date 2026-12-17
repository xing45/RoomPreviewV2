using System;
using System.Collections.Generic;
using System.Text;

namespace RoomPreviewV2.Core
{
    /// <summary>Shared room document: id -> placement record. Single source of truth for V2 sync.</summary>
    public sealed class RoomDocument
    {
        private readonly Dictionary<string, PlacementRecord> _map = new Dictionary<string, PlacementRecord>(StringComparer.Ordinal);
        public int Rev { get; private set; }

        public int Count { get { return _map.Count; } }
        public IEnumerable<PlacementRecord> Records { get { return _map.Values; } }

        public PlacementRecord Get(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            PlacementRecord r;
            return _map.TryGetValue(id, out r) ? r : null;
        }

        public bool Contains(string id)
        {
            return !string.IsNullOrEmpty(id) && _map.ContainsKey(id);
        }

        public void Clear()
        {
            _map.Clear();
            Rev = 0;
        }

        public void SetRev(int rev) { Rev = rev < 0 ? 0 : rev; }
        public void BumpRev() { Rev++; }

        public void LoadSnapshot(Snapshot s)
        {
            _map.Clear();
            if (s != null && s.Records != null)
            {
                for (int i = 0; i < s.Records.Count; i++)
                {
                    PlacementRecord r = s.Records[i];
                    if (r == null) continue;
                    string id = PlacementRecord.SanitizeId(r.Id);
                    if (id.Length == 0) continue;
                    PlacementRecord cp = r.Clone();
                    cp.Id = id;
                    _map[id] = cp;
                }
            }
            Rev = s != null && s.Rev > 0 ? s.Rev : 0;
        }

        /// <summary>Insert or replace a record. Returns true when the document changed.</summary>
        public bool Upsert(PlacementRecord rec)
        {
            if (rec == null) return false;
            string id = PlacementRecord.SanitizeId(rec.Id);
            if (id.Length == 0) return false;
            PlacementRecord old;
            if (_map.TryGetValue(id, out old) && SameFields(old, rec)) return false;
            PlacementRecord cp = rec.Clone();
            cp.Id = id;
            _map[id] = cp;
            return true;
        }

        public bool Remove(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            return _map.Remove(id);
        }

        public static bool SameFields(PlacementRecord a, PlacementRecord b)
        {
            if (a == null || b == null) return false;
            return string.Equals(a.FieldsKey(), b.FieldsKey(), StringComparison.Ordinal);
        }

        public List<PlacementRecord> SortedRecords()
        {
            var list = new List<PlacementRecord>(_map.Values);
            list.Sort((x, y) => string.CompareOrdinal(x.Id, y.Id));
            return list;
        }

        public string ContentHash()
        {
            return ComputeHash(SortedRecords());
        }

        public static string ComputeHash(IEnumerable<PlacementRecord> records)
        {
            var list = new List<PlacementRecord>(records ?? new PlacementRecord[0]);
            list.Sort((x, y) => string.CompareOrdinal(x.Id, y.Id));
            var sb = new StringBuilder();
            for (int i = 0; i < list.Count; i++)
            {
                sb.Append(list[i].Id).Append('=').Append(Fnv1a64Hex(list[i].FieldsKey())).Append('\n');
            }
            return Fnv1a64Hex(sb.ToString());
        }

        public static string Fnv1a64Hex(string s)
        {
            ulong h = 14695981039346656037UL;
            byte[] b = Encoding.UTF8.GetBytes(s ?? "");
            for (int i = 0; i < b.Length; i++) { h ^= b[i]; h *= 1099511628211UL; }
            return h.ToString("x16");
        }
    }
}
