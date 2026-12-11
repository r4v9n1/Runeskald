using System;

namespace Runeskald.Pure
{
    /// <summary>Major.Minor.Patch version, parsed leniently from BepInEx plugin versions ("1.2", "1.2.3", "1.2.3.4").</summary>
    public struct SemVer : IComparable<SemVer>, IEquatable<SemVer>
    {
        public readonly int Major;
        public readonly int Minor;
        public readonly int Patch;

        public SemVer(int major, int minor, int patch)
        {
            Major = major < 0 ? 0 : major;
            Minor = minor < 0 ? 0 : minor;
            Patch = patch < 0 ? 0 : patch;
        }

        public static bool TryParse(string text, out SemVer version)
        {
            version = default(SemVer);
            if (string.IsNullOrEmpty(text)) return false;
            string core = text.Trim();
            int cut = core.IndexOfAny(new[] { '-', '+', ' ' });
            if (cut >= 0) core = core.Substring(0, cut);
            string[] parts = core.Split('.');
            if (parts.Length == 0 || parts.Length > 4) return false;
            int[] n = new int[3];
            for (int i = 0; i < parts.Length && i < 3; i++)
            {
                if (!int.TryParse(parts[i], out n[i]) || n[i] < 0) return false;
            }
            version = new SemVer(n[0], n[1], n[2]);
            return true;
        }

        public static SemVer Parse(string text)
        {
            SemVer v;
            if (!TryParse(text, out v)) throw new FormatException("Not a version: '" + text + "'");
            return v;
        }

        public int CompareTo(SemVer other)
        {
            if (Major != other.Major) return Major.CompareTo(other.Major);
            if (Minor != other.Minor) return Minor.CompareTo(other.Minor);
            return Patch.CompareTo(other.Patch);
        }

        public bool Equals(SemVer other) { return CompareTo(other) == 0; }
        public override bool Equals(object obj) { return obj is SemVer && Equals((SemVer)obj); }
        public override int GetHashCode() { return (Major * 397 ^ Minor) * 397 ^ Patch; }
        public override string ToString() { return Major + "." + Minor + "." + Patch; }
        public static bool operator ==(SemVer a, SemVer b) { return a.CompareTo(b) == 0; }
        public static bool operator !=(SemVer a, SemVer b) { return a.CompareTo(b) != 0; }
        public static bool operator <(SemVer a, SemVer b) { return a.CompareTo(b) < 0; }
        public static bool operator >(SemVer a, SemVer b) { return a.CompareTo(b) > 0; }
        public static bool operator <=(SemVer a, SemVer b) { return a.CompareTo(b) <= 0; }
        public static bool operator >=(SemVer a, SemVer b) { return a.CompareTo(b) >= 0; }
    }
}
