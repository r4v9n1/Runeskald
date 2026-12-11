using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Runeskald.Pure
{
    /// <summary>The handshake one side sends the other: its Runeskald protocol and version and its checked mods.</summary>
    public sealed class Hello
    {
        public int HandshakeProtocol;
        public SemVer LibraryVersion;
        public List<ModInfo> Mods = new List<ModInfo>();
    }

    /// <summary>Bounded reader and writer for <see cref="Hello"/>. A broken or oversized hello is refused, never half-read.</summary>
    public static class HelloCodec
    {
        public const int CurrentProtocol = 1;
        public const int MaxMods = 1024;
        public const int MaxStringBytes = 512;

        public static byte[] Write(Hello hello)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(hello.HandshakeProtocol);
                WriteVersion(w, hello.LibraryVersion);
                int n = Math.Min(hello.Mods.Count, MaxMods);
                w.Write(n);
                for (int i = 0; i < n; i++)
                {
                    var m = hello.Mods[i];
                    WriteString(w, m.Guid);
                    WriteString(w, m.Name);
                    WriteVersion(w, m.Version);
                    w.Write((byte)m.Requirement);
                    w.Write((byte)m.Match);
                    w.Write(m.MinimumOtherVersion.HasValue);
                    if (m.MinimumOtherVersion.HasValue) WriteVersion(w, m.MinimumOtherVersion.Value);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        public static bool TryRead(byte[] data, out Hello hello, out string error)
        {
            hello = null; error = null;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8))
                {
                    var h = new Hello { HandshakeProtocol = r.ReadInt32(), LibraryVersion = ReadVersion(r) };
                    int n = r.ReadInt32();
                    if (n < 0 || n > MaxMods) { error = "mod count " + n + " out of range"; return false; }
                    for (int i = 0; i < n; i++)
                    {
                        string guid = ReadString(r);
                        string name = ReadString(r);
                        SemVer v = ReadVersion(r);
                        byte req = r.ReadByte();
                        byte match = r.ReadByte();
                        if (req > (byte)ModRequirement.NotChecked || match > (byte)VersionMatch.Any) { error = "unknown rule for " + guid; return false; }
                        SemVer? min = null;
                        if (r.ReadBoolean()) min = ReadVersion(r);
                        if (string.IsNullOrEmpty(guid)) { error = "empty mod guid"; return false; }
                        h.Mods.Add(new ModInfo(guid, name, v, (ModRequirement)req, (VersionMatch)match, min));
                    }
                    if (r.BaseStream.Position != r.BaseStream.Length) { error = "trailing bytes"; return false; }
                    hello = h;
                    return true;
                }
            }
            catch (EndOfStreamException) { error = "hello is truncated"; return false; }
            catch (IOException e) { error = e.Message; return false; }
            catch (ArgumentException e) { error = e.Message; return false; }
        }

        private static void WriteVersion(BinaryWriter w, SemVer v) { w.Write(v.Major); w.Write(v.Minor); w.Write(v.Patch); }
        private static SemVer ReadVersion(BinaryReader r) { return new SemVer(r.ReadInt32(), r.ReadInt32(), r.ReadInt32()); }

        public static void WriteString(BinaryWriter w, string s)
        {
            byte[] b = Encoding.UTF8.GetBytes(s ?? "");
            if (b.Length > MaxStringBytes) throw new ArgumentException("string longer than " + MaxStringBytes + " bytes");
            w.Write((ushort)b.Length);
            w.Write(b);
        }

        public static string ReadString(BinaryReader r)
        {
            int len = r.ReadUInt16();
            if (len > MaxStringBytes) throw new ArgumentException("string longer than " + MaxStringBytes + " bytes");
            byte[] b = r.ReadBytes(len);
            if (b.Length != len) throw new EndOfStreamException();
            return Encoding.UTF8.GetString(b);
        }
    }
}
