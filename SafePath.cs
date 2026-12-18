using System;
using System.IO;

namespace Ember
{
    /// Guards against "Zip Slip" (CWE-22): a path taken from an archive entry or a download must stay inside the
    /// folder it is unpacked into.
    public static class SafePath
    {
        /// The full path of `relative` under `root`, or null when it would land outside `root` (a "..", an
        /// absolute or drive-relative path, a device name, or anything else that resolves elsewhere) or names
        /// `root` itself.
        public static string Inside(string root, string relative)
        {
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrEmpty(relative)) return null;
            if (relative.IndexOf('\0') >= 0 || relative.IndexOf(':') >= 0) return null;   // drive-relative paths, alternate data streams
            if (IsDeviceName(relative)) return null;
            var rel = relative.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(rel)) return null;
            string baseDir, full;
            try
            {
                baseDir = Path.GetFullPath(root);
                full = Path.GetFullPath(Path.Combine(baseDir, rel));
            }
            catch (Exception) { return null; }
            var sep = Path.DirectorySeparatorChar.ToString();
            var prefix = baseDir.EndsWith(sep) ? baseDir : baseDir + sep;
            return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && full.Length > prefix.Length ? full : null;
        }

        private static bool IsDeviceName(string relative)
        {
            foreach (var part in relative.Split('/', '\\'))
            {
                var name = part;
                var dot = name.IndexOf('.');
                if (dot >= 0) name = name.Substring(0, dot);
                name = name.TrimEnd(' ', '.').ToUpperInvariant();
                if (name == "CON" || name == "PRN" || name == "AUX" || name == "NUL" ||
                    name == "CONIN$" || name == "CONOUT$") return true;
                if (name.Length == 4 && (name.StartsWith("COM") || name.StartsWith("LPT")) &&
                    name[3] >= '1' && name[3] <= '9') return true;
            }
            return false;
        }
    }
}
