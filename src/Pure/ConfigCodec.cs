using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Runeskald.Pure
{
    public sealed class ConfigValue
    {
        public string Section;
        public string Key;
        public string Value;
        public ConfigValue(string section, string key, string value) { Section = section; Key = key; Value = value; }
    }

    /// <summary>All synced values of one mod, plus whether the server currently locks them.</summary>
    public sealed class ConfigSnapshot
    {
        public string ModGuid;
        public bool Locked;
        public List<ConfigValue> Values = new List<ConfigValue>();
    }

    /// <summary>Bounded codec for config snapshots (server to clients) and single edits (admin client to server).</summary>
    public static class ConfigCodec
    {
        public const int MaxValues = 4096;
        public const int MaxValueBytes = 64 * 1024;

        public static byte[] WriteSnapshots(IList<ConfigSnapshot> snapshots)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                w.Write(snapshots.Count);
                foreach (var s in snapshots)
                {
                    HelloCodec.WriteString(w, s.ModGuid);
                    w.Write(s.Locked);
                    if (s.Values.Count > MaxValues) throw new ArgumentException(s.ModGuid + " has more than " + MaxValues + " synced values");
                    w.Write(s.Values.Count);
                    foreach (var v in s.Values) WriteValue(w, v);
                }
                w.Flush();
                return ms.ToArray();
            }
        }

        public static bool TryReadSnapshots(byte[] data, out List<ConfigSnapshot> snapshots, out string error)
        {
            snapshots = null; error = null;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8))
                {
                    int mods = r.ReadInt32();
                    if (mods < 0 || mods > HelloCodec.MaxMods) { error = "mod count out of range"; return false; }
                    var list = new List<ConfigSnapshot>(mods);
                    for (int i = 0; i < mods; i++)
                    {
                        var s = new ConfigSnapshot { ModGuid = HelloCodec.ReadString(r), Locked = r.ReadBoolean() };
                        int n = r.ReadInt32();
                        if (n < 0 || n > MaxValues) { error = "value count out of range"; return false; }
                        for (int k = 0; k < n; k++) s.Values.Add(ReadValue(r));
                        list.Add(s);
                    }
                    if (r.BaseStream.Position != r.BaseStream.Length) { error = "trailing bytes"; return false; }
                    snapshots = list;
                    return true;
                }
            }
            catch (EndOfStreamException) { error = "snapshot is truncated"; return false; }
            catch (ArgumentException e) { error = e.Message; return false; }
            catch (IOException e) { error = e.Message; return false; }
        }

        public static byte[] WriteEdit(string modGuid, ConfigValue value)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                HelloCodec.WriteString(w, modGuid);
                WriteValue(w, value);
                w.Flush();
                return ms.ToArray();
            }
        }

        public static bool TryReadEdit(byte[] data, out string modGuid, out ConfigValue value, out string error)
        {
            modGuid = null; value = null; error = null;
            try
            {
                using (var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8))
                {
                    modGuid = HelloCodec.ReadString(r);
                    value = ReadValue(r);
                    if (r.BaseStream.Position != r.BaseStream.Length) { error = "trailing bytes"; return false; }
                    return true;
                }
            }
            catch (EndOfStreamException) { error = "edit is truncated"; return false; }
            catch (ArgumentException e) { error = e.Message; return false; }
        }

        private static void WriteValue(BinaryWriter w, ConfigValue v)
        {
            HelloCodec.WriteString(w, v.Section);
            HelloCodec.WriteString(w, v.Key);
            byte[] b = Encoding.UTF8.GetBytes(v.Value ?? "");
            if (b.Length > MaxValueBytes) throw new ArgumentException(v.Section + "/" + v.Key + " value is longer than " + MaxValueBytes + " bytes");
            w.Write(b.Length);
            w.Write(b);
        }

        private static ConfigValue ReadValue(BinaryReader r)
        {
            string section = HelloCodec.ReadString(r);
            string key = HelloCodec.ReadString(r);
            int len = r.ReadInt32();
            if (len < 0 || len > MaxValueBytes) throw new ArgumentException("value length out of range");
            byte[] b = r.ReadBytes(len);
            if (b.Length != len) throw new EndOfStreamException();
            return new ConfigValue(section, key, Encoding.UTF8.GetString(b));
        }
    }
}
