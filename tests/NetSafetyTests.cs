using System;
using System.Collections.Generic;
using Runeskald.Pure;

namespace Runeskald.Tests
{
    internal static partial class Program
    {
        private static void InflateBombRefusedBeforeBuffer()
        {
            var l = new WireLimits();
            // 27-byte header plus 1 compressed byte announcing 16 MiB: used to allocate 16 MiB before reading (defect).
            var f = Frame((byte)FrameFlags.Compressed, 7, 1, 0, 1, 16 * 1024 * 1024, 0, 1, new byte[1]);
            var r = new Reassembler(l).Accept(f, 0);
            Check(r.Status == AcceptStatus.Rejected && r.Reason.Contains("cannot inflate"), "16 MiB from 1 byte refused by the 1032:1 bound");
            int limit = 1 * Reassembler.MaxInflateRatio + Reassembler.InflateSlackBytes;
            var g = Frame((byte)FrameFlags.Compressed, 7, 2, 0, 1, limit + 1, 0, 1, new byte[1]);
            Check(new Reassembler(l).Accept(g, 0).Reason.Contains("cannot inflate"), "one byte over the bound refused");
        }

        private static void HonestCompressionStillAccepted()
        {
            var l = new WireLimits();
            var zeros = new byte[4 * 1024 * 1024]; // compresses close to deflate's best ratio
            var frames = Wire.Encode(7, 3, 0, FrameFlags.None, zeros, l);
            var re = new Reassembler(l);
            AcceptResult last = default(AcceptResult);
            foreach (var fr in frames) last = re.Accept(fr, 0);
            Check(last.Status == AcceptStatus.Complete && last.Message.Payload.Length == zeros.Length, "4 MiB of zeros from our own encoder passes the bound (" + frames.Count + " frames)");
        }

        private static void AdmissionAskedOncePerMessage()
        {
            var l = Small();
            var re = new Reassembler(l);
            int asked = 0; int lastOriginal = -1;
            re.Admit = (ch, flags, sent, original) => { asked++; lastOriginal = original; return ch == 99 ? "channel refused" : null; };
            var frames = Wire.Encode(7, 4, 0, FrameFlags.None, Random(l.FragmentPayloadBytes * 3, 5), l);
            AcceptResult r = default(AcceptResult);
            foreach (var fr in frames) r = re.Accept(fr, 0);
            Check(r.Status == AcceptStatus.Complete && asked == 1 && lastOriginal == l.FragmentPayloadBytes * 3, "asked once, with the announced size, for a " + frames.Count + "-frame message");
            var bad = Wire.Encode(99, 5, 0, FrameFlags.None, Random(l.FragmentPayloadBytes * 2, 6), l);
            var first = re.Accept(bad[0], 0);
            Check(first.Status == AcceptStatus.Rejected && first.Reason == "channel refused" && re.PendingMessages == 0 && re.PendingBytes == 0, "refused at the first frame, nothing buffered");
            re.Admit = (ch, flags, sent, original) => { throw new InvalidOperationException("boom"); };
            Check(re.Accept(Wire.Encode(7, 6, 0, FrameFlags.None, Random(10, 7), l)[0], 0).Status == AcceptStatus.Rejected, "a failing check refuses instead of throwing");
        }

        private static void PeerGateRules()
        {
            Check(!PeerGate.Allowed(true, false, false, false), "server: unaccepted client, mod channel refused");
            Check(PeerGate.Allowed(true, false, false, true), "server: unaccepted client, handshake channel allowed");
            Check(PeerGate.Allowed(true, false, true, false), "server: accepted client allowed");
            Check(PeerGate.Allowed(false, true, false, false), "client: its server link is guarded by the game");
            Check(PeerGate.Allowed(true, true, false, false), "server side of a server peer");
        }
    }
}
