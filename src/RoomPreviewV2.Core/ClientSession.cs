using System;
using System.Collections.Generic;

namespace RoomPreviewV2.Core
{
    public enum PatchOutcome { Applied = 0, Old = 1, Gap = 2 }

    public static class Ids
    {
        public static string NewClientId()
        {
            byte[] b = Guid.NewGuid().ToByteArray();
            var sb = new System.Text.StringBuilder(12);
            for (int i = 0; i < 6; i++) sb.Append(b[i].ToString("x2"));
            return sb.ToString();
        }
    }

    /// <summary>Client replica of the room document. Local edits become pending ops; the document changes only
    /// when the host's PATCH arrives (server-confirmed), which makes every peer converge to the same state.</summary>
    public sealed class ClientSession
    {
        private readonly RoomDocument _doc = new RoomDocument();
        private readonly Dictionary<long, PlacementOp> _pending = new Dictionary<long, PlacementOp>();
        private long _seq;

        public string ClientId { get; private set; }
        public RoomDocument Document { get { return _doc; } }
        public int Rev { get { return _doc.Rev; } }
        public int PendingCount { get { return _pending.Count; } }

        public event Action<AppliedOp> Applied;
        public event Action<Snapshot> SnapshotLoaded;

        public ClientSession(string clientId)
        {
            ClientId = string.IsNullOrEmpty(clientId) ? Ids.NewClientId() : clientId;
        }

        public List<PlacementOp> PendingOps()
        {
            var list = new List<PlacementOp>(_pending.Values);
            list.Sort((a, b) => a.Seq.CompareTo(b.Seq));
            return list;
        }

        // d328: manual refresh drops unconfirmed UPDATE ops (keeps Add/Delete); returns how many were removed.
        public int ClearPendingUpdates()
        {
            List<long> drop = null;
            foreach (var kv in _pending)
                if (kv.Value != null && kv.Value.Kind == OpKind.Update) (drop ?? (drop = new List<long>())).Add(kv.Key);
            if (drop == null) return 0;
            for (int i = 0; i < drop.Count; i++) _pending.Remove(drop[i]);
            return drop.Count;
        }

        public PlacementOp SubmitAdd(PlacementRecord rec) { return Submit(OpKind.Add, rec, null); }
        public PlacementOp SubmitUpdate(PlacementRecord rec) { return Submit(OpKind.Update, rec, null); }
        public PlacementOp SubmitDelete(string id) { return Submit(OpKind.Delete, null, id); }

        private PlacementOp Submit(OpKind kind, PlacementRecord rec, string id)
        {
            string useId = kind == OpKind.Delete ? PlacementRecord.SanitizeId(id) : PlacementRecord.SanitizeId(rec != null ? rec.Id : "");
            if (useId.Length == 0) return null;
            _seq++;
            var op = new PlacementOp
            {
                Seq = _seq,
                ClientId = ClientId,
                Kind = kind,
                Id = useId,
                Rec = kind == OpKind.Delete || rec == null ? null : rec.Clone()
            };
            if (op.Rec != null) op.Rec.Id = useId;
            _pending[op.Seq] = op;
            return op;
        }

        public PatchOutcome OnPatch(AppliedOp a)
        {
            if (a == null || string.IsNullOrEmpty(a.Id)) return PatchOutcome.Old;
            if (string.Equals(a.ClientId, ClientId, StringComparison.Ordinal)) _pending.Remove(a.Seq);
            if (a.Rev <= _doc.Rev) return PatchOutcome.Old;
            if (a.Rev != _doc.Rev + 1) return PatchOutcome.Gap;
            ApplyToDoc(a);
            _doc.SetRev(a.Rev);
            if (Applied != null) Applied(a);
            return PatchOutcome.Applied;
        }

        private void ApplyToDoc(AppliedOp a)
        {
            if (a.Kind == OpKind.Delete)
            {
                _doc.Remove(a.Id);
                if (a.CascadeIds != null)
                    for (int i = 0; i < a.CascadeIds.Count; i++) _doc.Remove(a.CascadeIds[i]);
                return;
            }
            if (a.Result != null)
            {
                PlacementRecord r = a.Result.Clone();
                r.Id = a.Id;
                r.Rev = a.Rev;
                _doc.Upsert(r);
            }
        }

        /// <summary>Apply a contiguous run of patches. needResync is set when a gap is found.</summary>

        public bool ApplySnapshot(Snapshot s)
        {
            string err;
            if (!SnapshotCodec.Verify(s, out err)) return false;
            _doc.LoadSnapshot(s);
            if (SnapshotLoaded != null) SnapshotLoaded(s);
            return true;
        }

        public void Reset()
        {
            _doc.Clear();
            _pending.Clear();
            _seq = 0;
        }
    }
}
