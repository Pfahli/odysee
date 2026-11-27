using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OdySee.Bus
{
    /// <summary>
    /// The text framing used on the txBridge ⇄ mtkDeviceProxy bus:
    /// <c>[BEGIN(id):LEN(len)] payload [END(id)]</c> (see docs/re/01-device-protocol.md §3).
    /// </summary>
    public static class Framing
    {
        /// <summary>Largest payload a single bus slot can carry (slot = 512 bytes incl. framing).</summary>
        public const int MaxSlotBytes = 512;

        private static readonly Regex FrameRx = new Regex(
            @"\[BEGIN\((?<id>-?\d+)\):LEN\((?<len>-?\d+)\)\] (?<payload>.*?) \[END\((?<eid>-?\d+)\)\]",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);

        public static string Encode(int id, string payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            string s = "[BEGIN(" + id.ToString(CultureInfo.InvariantCulture) + "):LEN(" +
                       Encoding.ASCII.GetByteCount(payload).ToString(CultureInfo.InvariantCulture) + ")] " +
                       payload + " [END(" + id.ToString(CultureInfo.InvariantCulture) + ")]";
            if (Encoding.ASCII.GetByteCount(s) >= MaxSlotBytes)
                throw new ArgumentException("Framed message exceeds one bus slot (511 bytes).", nameof(payload));
            return s;
        }

        public readonly struct Frame
        {
            public readonly int Id;
            public readonly int Length;
            public readonly string Payload;
            public Frame(int id, int length, string payload) { Id = id; Length = length; Payload = payload; }
            public override string ToString() => "#" + Id + " " + Payload;
        }

        /// <summary>Extracts every well-formed frame (header id == footer id) from <paramref name="text"/>.</summary>
        public static List<Frame> DecodeAll(string text)
        {
            var list = new List<Frame>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (Match m in FrameRx.Matches(text))
            {
                int id = int.Parse(m.Groups["id"].Value, CultureInfo.InvariantCulture);
                int eid = int.Parse(m.Groups["eid"].Value, CultureInfo.InvariantCulture);
                if (id != eid) continue; // proxy rejects these too ("Footer ID does not match Header ID")
                list.Add(new Frame(id, int.Parse(m.Groups["len"].Value, CultureInfo.InvariantCulture), m.Groups["payload"].Value));
            }
            return list;
        }

        /// <summary>Decodes a slot. Falls back to the raw text when it carries no frame (some debug paths send bare strings).</summary>
        public static string PayloadOrRaw(string text)
        {
            var frames = DecodeAll(text);
            return frames.Count > 0 ? frames[0].Payload : text?.Trim('\0', ' ', '\r', '\n');
        }
    }
}
