using System;

namespace RoomPreview
{
    /// <summary>
    /// T-142: uint64 lobby id -> Crockford base32 (13 payload + 1 checksum = 14), shown 4-4-4-2.
    /// Sample: 109775241234567890 -> "0630-000J-XD9D-4Z".
    /// </summary>
    internal static class LobbyCode
    {
        private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        private const int PayloadChars = 13;
        private const int CodeChars = 14;

        public static string Encode(ulong id)
        {
            if (!TryEncode(id, out string code, out string err))
                throw new ArgumentOutOfRangeException(nameof(id), err);
            return code;
        }

        public static bool TryEncode(ulong lobbyId, out string code, out string error)        {
            code = null;
            error = null;
            if (lobbyId == 0) { error = "lobby_id_zero"; return false; }

            char[] buf = new char[CodeChars];
            ulong v = lobbyId;
            for (int i = PayloadChars - 1; i >= 0; i--)
            {
                buf[i] = Alphabet[(int)(v & 31)];
                v >>= 5;
            }
            buf[PayloadChars] = Alphabet[Checksum(buf, PayloadChars)];
            code = new string(buf);
            return true;
        }

        public static string Normalize(string input)
        {
            if (input == null) return "";
            var sb = new System.Text.StringBuilder(input.Length);
            foreach (char raw in input)
            {
                char c = char.ToUpperInvariant(raw);
                if (c == '-' || c == ' ' || c == '_') continue;
                sb.Append(c);
            }
            return sb.ToString();
        }

        public static bool TryDecode(string input, out ulong lobbyId, out string error)
        {
            lobbyId = 0;
            error = null;
            string s = Normalize(input);
            if (s.Length != CodeChars) { error = "length_" + s.Length; return false; }
            for (int i = 0; i < CodeChars; i++)
                if (Alphabet.IndexOf(s[i]) < 0) { error = "bad_char_" + i; return false; }

            char[] chars = s.ToCharArray();
            if (Alphabet.IndexOf(chars[PayloadChars]) != Checksum(chars, PayloadChars))
            {
                error = "checksum";
                return false;
            }

            ulong v = 0;
            for (int i = 0; i < PayloadChars; i++)
                v = (v << 5) | (uint)Alphabet.IndexOf(chars[i]);
            if (v == 0) { error = "lobby_id_zero"; return false; }
            lobbyId = v;
            return true;
        }

        public static string Format(string code)        {
            if (code == null) return null;
            if (code.Length != CodeChars) return code;
            return code.Substring(0, 4) + "-" + code.Substring(4, 4) + "-" +
                   code.Substring(8, 4) + "-" + code.Substring(12, 2);
        }


        private static int Checksum(char[] chars, int count)
        {
            int sum = 0;
            for (int i = 0; i < count; i++)
            {
                int v = Alphabet.IndexOf(chars[i]);
                if (v < 0) v = 0;
                sum += (i + 1) * v;
            }
            return sum % 32;
        }
    }
}
