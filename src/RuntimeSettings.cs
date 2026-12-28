using System;

namespace Ugevr
{
    // Raw process values stay live between sessions. A supplied reader owns
    // the entire lookup, including missing keys, for deterministic overrides.
    internal static class RuntimeSettings
    {
        internal static string Read(string key, Func<string, string> read = null)
            => read == null ? Environment.GetEnvironmentVariable(key) : read(key);

        // Native hooks require explicit consent. Only SRP preferences support
        // friendly boolean spellings and fallback to a configured value.
        internal static bool OptIn(string key, Func<string, string> read = null) => Read(key, read) == "1";

        internal static bool Flag(string key, bool fallback, Func<string, string> read, string alias = null)
        {
            string raw = Read(key, read);
            if (string.IsNullOrEmpty(raw) && alias != null) raw = Read(alias, read);
            return ParseFlag(raw) ?? fallback;
        }

        internal static bool? ParseFlag(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            string value = raw.Trim();
            const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
            if (value == "1" || value.Equals("true", ignoreCase) || value.Equals("yes", ignoreCase)) return true;
            if (value == "0" || value.Equals("false", ignoreCase) || value.Equals("no", ignoreCase)) return false;
            return null;
        }
    }
}
