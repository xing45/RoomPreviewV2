using System;

namespace RoomPreviewV2.Core
{
    public enum OpKind { Add = 0, Update = 1, Delete = 2 }

    public static class OpKinds
    {
        public static string ToWire(OpKind k)
        {
            switch (k)
            {
                case OpKind.Add: return "add";
                case OpKind.Update: return "upd";
                default: return "del";
            }
        }

        public static bool TryParse(string s, out OpKind k)
        {
            k = OpKind.Update;
            if (s == "add") { k = OpKind.Add; return true; }
            if (s == "upd") { k = OpKind.Update; return true; }
            if (s == "del") { k = OpKind.Delete; return true; }
            return false;
        }
    }

    /// <summary>Client -> host operation. One client is a single writer of its own seq stream.</summary>
    public sealed class PlacementOp
    {
        public long Seq;
        public string ClientId = "";
        public OpKind Kind;
        public string Id = "";
        /// <summary>Desired record fields for Add/Update (Id filled too). Null for Delete.</summary>
        public PlacementRecord Rec;

        public string DedupeKey() { return (ClientId ?? "") + ":" + Seq.ToString(); }
    }

    /// <summary>Host -> all clients authoritative result of one op, carrying the global document revision.</summary>
    public sealed class AppliedOp
    {
        public int Rev;
        public long Seq;
        public string ClientId = "";
        public OpKind Kind;
        public string Id = "";
        public PlacementRecord Result; // null for Delete
        public bool ParentFixed;
        /// <summary>Additional ids removed by a host-side cascade (children of a deleted parent).</summary>
        public System.Collections.Generic.List<string> CascadeIds;

    }
}
