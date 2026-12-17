using System;
using System.Collections.Generic;

namespace RoomPreviewV2.Core
{
    /// <summary>Host-side single writer. Applies ops in arrival order, assigns global revision, keeps an op log
    /// for resync, dedupes retries by (client, seq) and removes descendants on delete (cascade).</summary>
    public sealed class HostAuthority
    {
        private readonly RoomDocument _doc;
        private readonly Dictionary<string, AppliedOp> _dedupe = new Dictionary<string, AppliedOp>(StringComparer.Ordinal);
        private readonly Queue<string> _dedupeQ = new Queue<string>();
        private readonly List<AppliedOp> _log = new List<AppliedOp>();
        private readonly int _maxDedupe;
        private readonly int _maxLog;
        private int _logBaseRev;
        private long _localSeq;

        public string HostClientId { get; private set; }
        public RoomDocument Document { get { return _doc; } }
        public int Rev { get { return _doc.Rev; } }

        public HostAuthority(RoomDocument initial, string hostClientId = "host", int maxDedupe = 8192, int maxLog = 8192)
        {
            _doc = initial ?? new RoomDocument();
            HostClientId = string.IsNullOrEmpty(hostClientId) ? "host" : hostClientId;
            _maxDedupe = maxDedupe < 16 ? 16 : maxDedupe;
            _maxLog = maxLog < 16 ? 16 : maxLog;
            _logBaseRev = _doc.Rev;
        }

        public AppliedOp ApplyLocalAdd(PlacementRecord rec) { return ApplyLocal(OpKind.Add, rec, null); }
        public AppliedOp ApplyLocalUpdate(PlacementRecord rec) { return ApplyLocal(OpKind.Update, rec, null); }
        public AppliedOp ApplyLocalDelete(string id) { return ApplyLocal(OpKind.Delete, null, id); }

        private AppliedOp ApplyLocal(OpKind kind, PlacementRecord rec, string id)
        {
            _localSeq++;
            var op = new PlacementOp
            {
                Seq = _localSeq,
                ClientId = HostClientId,
                Kind = kind,
                Id = kind == OpKind.Delete ? PlacementRecord.SanitizeId(id) : PlacementRecord.SanitizeId(rec != null ? rec.Id : id),
                Rec = kind == OpKind.Delete ? null : (rec == null ? null : rec.Clone())
            };
            if (op.Id.Length == 0) op.Id = "INVALID";
            return Apply(op);
        }

        public AppliedOp Apply(PlacementOp op)
        {
            if (op == null) return null;
            string key = op.DedupeKey();
            AppliedOp done;
            if (_dedupe.TryGetValue(key, out done)) return done;

            var a = new AppliedOp
            {
                Seq = op.Seq,
                ClientId = op.ClientId ?? "",
                Kind = op.Kind,
                Id = PlacementRecord.SanitizeId(op.Id)
            };
            if (a.Id.Length == 0) a.Id = "INVALID";
            switch (op.Kind)
            {
                case OpKind.Delete:
                    ApplyDelete(a);
                    break;
                default:
                    // Update for an id the host no longer has (deleted concurrently / stale writer) must never
                    // resurrect a deleted item: convert it into a Delete patch so the writer drops its copy too.
                    if (op.Kind == OpKind.Update && !_doc.Contains(a.Id))
                    {
                        a.Kind = OpKind.Delete;
                        a.Result = null;
                        a.CascadeIds = null;
                    }
                    else
                    {
                        ApplyUpsert(a, op.Rec);
                    }
                    break;
            }
            _doc.BumpRev();
            a.Rev = _doc.Rev;
            if (a.Result != null)
            {
                a.Result.Rev = a.Rev;
                PlacementRecord stored = _doc.Get(a.Id);
                if (stored != null) stored.Rev = a.Rev;
                var r2 = _logRecordFixup(a.Result, a.Rev);
            }

            _dedupe[key] = a;
            _dedupeQ.Enqueue(key);
            while (_dedupeQ.Count > _maxDedupe)
            {
                string old = _dedupeQ.Dequeue();
                _dedupe.Remove(old);
            }
            _log.Add(a);
            while (_log.Count > _maxLog)
            {
                _logBaseRev = _log[0].Rev;
                _log.RemoveAt(0);
            }
            return a;
        }

        private static PlacementRecord _logRecordFixup(PlacementRecord r, int rev) { if (r != null) r.Rev = rev; return r; }

        private void ApplyUpsert(AppliedOp a, PlacementRecord src)
        {
            if (src == null) { a.Result = null; return; }
            PlacementRecord rec = src.Clone();
            rec.Id = a.Id;
            rec.ItemId = rec.ItemId < 0 ? 0 : rec.ItemId;
            rec.ParentId = PlacementRecord.SanitizeRef(rec.ParentId);
            rec.ZoneId = PlacementRecord.SanitizeRef(rec.ZoneId);
            rec.X = PlacementRecord.NormF(rec.X);
            rec.Y = PlacementRecord.NormF(rec.Y);
            rec.Z = PlacementRecord.NormF(rec.Z);
            rec.Rot = PlacementRecord.NormDeg(rec.Rot);
            rec.VOff = SanitizeOpt(rec.VOff);
            rec.Scale = SanitizeOpt(rec.Scale);
            rec.RotSpeed = SanitizeOpt(rec.RotSpeed);
            rec.CustomHash = string.IsNullOrEmpty(rec.CustomHash) ? "-" : rec.CustomHash;
            rec.CustomPayload = rec.CustomPayload ?? "";

            // Parent must exist in the document (or be cleared by the host), no self-parent, no cycle.
            if (rec.ParentId.Length > 0)
            {
                string p = PlacementRecord.SanitizeId(rec.ParentId);
                if (p.Length == 0 || p == rec.Id || !_doc.Contains(p) || WouldCycle(rec.Id, p))
                {
                    rec.ParentId = "";
                    a.ParentFixed = true;
                }
                else rec.ParentId = p;
            }
            _doc.Upsert(rec);
            a.Result = rec.Clone();
        }

        private void ApplyDelete(AppliedOp a)
        {
            var extra = new List<string>();
            CollectDescendants(a.Id, extra, 0);
            if (extra.Count > 0)
            {
                extra.Sort(StringComparer.Ordinal);
                a.CascadeIds = extra;
                for (int i = 0; i < extra.Count; i++) _doc.Remove(extra[i]);
            }
            _doc.Remove(a.Id);
            a.Result = null;
        }

        private void CollectDescendants(string parentId, List<string> acc, int depth)
        {
            if (depth > 64 || string.IsNullOrEmpty(parentId)) return;
            // snapshot keys to avoid modifying while iterating
            var kids = new List<string>();
            foreach (PlacementRecord r in _doc.Records)
                if (r != null && string.Equals(r.ParentId, parentId, StringComparison.Ordinal)) kids.Add(r.Id);
            kids.Sort(StringComparer.Ordinal);
            for (int i = 0; i < kids.Count; i++)
            {
                string k = kids[i];
                if (k == parentId || acc.Contains(k)) continue;
                acc.Add(k);
                CollectDescendants(k, acc, depth + 1);
            }
        }

        private bool WouldCycle(string childId, string newParentId)
        {
            string cur = newParentId;
            for (int i = 0; i < 256 && !string.IsNullOrEmpty(cur); i++)
            {
                if (string.Equals(cur, childId, StringComparison.Ordinal)) return true;
                PlacementRecord pr = _doc.Get(cur);
                if (pr == null) return false;
                cur = pr.ParentId;
            }
            return cur != null && cur.Length > 0; // runaway depth treated as cycle
        }

        private static float? SanitizeOpt(float? v)
        {
            if (!v.HasValue) return null;
            float f = v.Value;
            if (float.IsNaN(f) || float.IsInfinity(f)) return null;
            return PlacementRecord.NormF(f);
        }

        public Snapshot BuildSnapshot()
        {
            return SnapshotCodec.FromDocument(_doc);
        }

        /// <summary>Patches with Rev &gt; sinceRev, or null when the log no longer covers it (send a snapshot).</summary>
        public List<AppliedOp> PatchesSince(int sinceRev)
        {
            if (sinceRev < _logBaseRev) return null;
            if (sinceRev >= _doc.Rev) return new List<AppliedOp>();
            var list = new List<AppliedOp>();
            for (int i = 0; i < _log.Count; i++)
                if (_log[i].Rev > sinceRev) list.Add(_log[i]);
            return list;
        }
    }
}
