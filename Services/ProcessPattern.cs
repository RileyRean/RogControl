using System;

namespace RogControl.Services
{
    // Process-name patterns of the heavy-work and installation lists (GameDetector): x* starts with, *x ends with,
    // *x* contains, else the whole name; case-insensitive. A pattern of only '*' matches nothing. Pure, so the automated
    // tests (Tests/) cover it.
    public static class ProcessPattern
    {
        // A list entry as typed: trimmed, without '.exe' (process names have none); null becomes "".
        public static string Clean(string x)
        {
            x = (x ?? "").Trim();
            if (x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) x = x.Substring(0, x.Length - 4);
            return x;
        }

        public static bool Matches(string pattern, string name)
        {
            bool head = pattern.StartsWith("*"), tail = pattern.EndsWith("*");
            string core = pattern.Trim('*');
            if (core.Length == 0) return false;
            if (head && tail) return name.IndexOf(core, StringComparison.OrdinalIgnoreCase) >= 0;
            if (tail) return name.StartsWith(core, StringComparison.OrdinalIgnoreCase);
            if (head) return name.EndsWith(core, StringComparison.OrdinalIgnoreCase);
            return string.Equals(pattern, name, StringComparison.OrdinalIgnoreCase);
        }
    }
}
