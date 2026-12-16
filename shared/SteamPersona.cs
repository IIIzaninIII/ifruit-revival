// SteamPersona.cs — reads the local Steam persona name for the linked-account UserName.
using System;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace IFruitRevival
{
    /// <summary>
    /// Looks up the most recently used Steam persona name from loginusers.vdf.
    /// Used as the linked PC account's UserName (invoice "Profile Name") so the
    /// receipt is not empty when the app logs in without an e-mail.
    /// </summary>
    public static class SteamPersona
    {
        static string _cached;
        static bool _tried;

        /// <summary>Steam persona (e.g. "Zanin"), or null if Steam is not installed / not logged in.</summary>
        public static string Get()
        {
            if (_tried) return _cached;
            _tried = true;
            try { _cached = Read(); }
            catch { _cached = null; }
            return _cached;
        }

        static string Read()
        {
            string steam = SteamPath();
            if (steam == null) return null;
            string vdf = Path.Combine(steam, "config", "loginusers.vdf");
            if (!File.Exists(vdf)) return null;
            string text = File.ReadAllText(vdf);
            // Prefer the user with the highest timestamp (most recent login).
            string best = null;
            long bestTs = -1;
            foreach (Match m in Regex.Matches(text,
                @"\{[^{}]*?""PersonaName""\s+""([^""]*)""[^{}]*?""timestamp""\s+""(\d+)""[^{}]*?\}",
                RegexOptions.Singleline))
            {
                if (!long.TryParse(m.Groups[2].Value, out long ts)) continue;
                if (ts >= bestTs) { bestTs = ts; best = m.Groups[1].Value; }
            }
            if (best != null) return best.Length > 0 ? best : null;
            // Fallback: first PersonaName only (older VDF layout / no timestamp).
            var one = Regex.Match(text, @"""PersonaName""\s+""([^""]*)""");
            return one.Success && one.Groups[1].Value.Length > 0 ? one.Groups[1].Value : null;
        }

        static string SteamPath()
        {
            try
            {
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                    {
                        var p = k?.GetValue("SteamPath") as string;
                        if (!string.IsNullOrEmpty(p)) return p.Replace('/', Path.DirectorySeparatorChar);
                    }
                }
            }
            catch { }
            foreach (var c in new[] {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Steam") })
                if (Directory.Exists(c)) return c;
            return null;
        }
    }
}
