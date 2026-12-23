using System;
using System.IO;

namespace Luminous
{
    // Opt-in diagnostics for field troubleshooting on Windows. Disabled by
    // default; set LUMINOUS_DEBUG_LOG=1 before launching to append events to
    // %TEMP%\luminous-debug.log (never contains media/user file contents).
    static class Diag
    {
        static readonly object gate = new object();
        static readonly bool enabled =
            string.Equals(Environment.GetEnvironmentVariable("LUMINOUS_DEBUG_LOG"), "1", StringComparison.Ordinal);
        public static readonly string LogPath = Path.Combine(Path.GetTempPath(), "luminous-debug.log");

        public static void Log(string area, string message)
        {
            if (!enabled) return;
            try
            {
                lock (gate)
                    File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + area + "] " + message + Environment.NewLine);
            }
            catch (Exception) { }
        }
    }
}
