using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Luminous
{
    public sealed class SceneProp
    {
        public string Key;
        public string Value;

        public SceneProp Copy()
        {
            return new SceneProp { Key = Key, Value = Value };
        }
    }

    sealed class SchemaControl
    {
        public string Id;
        public string Label;
        public string Type; // "toggle", "slider", "select"
        public string DefaultValue = "0";
        public int Min = 0;
        public int Max = 100;
        public List<string> Options = new List<string>();
    }

    sealed class SceneSchema
    {
        public bool Interactive;
        public List<SchemaControl> Controls = new List<SchemaControl>();

        public static SceneSchema UniversalDefault()
        {
            var s = new SceneSchema();
            s.Controls.Add(new SchemaControl {
                Id = "_clock", Label = "桌面时钟", Type = "select", DefaultValue = "0",
                Options = new List<string>(new[] { "关闭", "极简", "纤细", "大字" })
            });
            s.Controls.Add(new SchemaControl { Id = "_music", Label = "音乐胶囊", Type = "toggle", DefaultValue = "1" });
            s.Controls.Add(new SchemaControl {
                Id = "_mood", Label = "电影调色", Type = "select", DefaultValue = "0",
                Options = new List<string>(new[] { "原色", "暖金", "青橙", "冷雾", "暗夜" })
            });
            s.Controls.Add(new SchemaControl { Id = "_vignette", Label = "暗角聚焦", Type = "slider", DefaultValue = "0", Min = 0, Max = 100 });
            return s;
        }

        public static string SerializePropsJson(List<SceneProp> props)
        {
            var sb = new StringBuilder();
            sb.Append('{');
            if (props != null)
            {
                bool first = true;
                for (int i = 0; i < props.Count; i++)
                {
                    var p = props[i];
                    if (p == null || string.IsNullOrEmpty(p.Key)) continue;
                    if (!first) sb.Append(',');
                    first = false;
                    AppendJsonString(sb, p.Key);
                    sb.Append(':');
                    AppendJsonString(sb, p.Value ?? "");
                }
            }
            sb.Append('}');
            return sb.ToString();
        }

        static void AppendJsonString(StringBuilder sb, string s)
        {
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 32) sb.Append("\\u" + ((int)c).ToString("x4"));
                else sb.Append(c);
            }
            sb.Append('"');
        }

        public static SceneSchema ParseJson(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                int pos = 0;
                var root = ParseValue(json, ref pos) as Dictionary<string, object>;
                if (root == null) return null;
                object typeObj;
                if (!root.TryGetValue("type", out typeObj) || (typeObj as string) != "schema") return null;
                var schema = new SceneSchema();
                object interObj;
                if (root.TryGetValue("interactive", out interObj) && interObj is bool)
                    schema.Interactive = (bool)interObj;
                object ctrlsObj;
                if (root.TryGetValue("controls", out ctrlsObj) && ctrlsObj is List<object>)
                {
                    var arr = (List<object>)ctrlsObj;
                    for (int i = 0; i < arr.Count && schema.Controls.Count < 8; i++)
                    {
                        var item = arr[i] as Dictionary<string, object>;
                        if (item == null) continue;
                        string id = GetStr(item, "id");
                        string label = GetStr(item, "label");
                        string type = GetStr(item, "type");
                        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(label) || string.IsNullOrEmpty(type)) continue;
                        var c = new SchemaControl {
                            Id = id,
                            Label = label,
                            Type = type,
                            DefaultValue = GetStr(item, "default") ?? "0",
                            Min = GetInt(item, "min", 0),
                            Max = GetInt(item, "max", 100)
                        };
                        object optsObj;
                        if (item.TryGetValue("options", out optsObj) && optsObj is List<object>)
                        {
                            var opts = (List<object>)optsObj;
                            for (int j = 0; j < opts.Count; j++)
                                if (opts[j] != null) c.Options.Add(opts[j].ToString());
                        }
                        schema.Controls.Add(c);
                    }
                }
                return schema;
            }
            catch (Exception) { return null; }
        }

        static string GetStr(Dictionary<string, object> d, string k)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return null;
            return v.ToString();
        }

        static int GetInt(Dictionary<string, object> d, string k, int fallback)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return fallback;
            int n;
            return int.TryParse(v.ToString(), out n) ? n : fallback;
        }

        static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        static object ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return ParseString(s, ref i);
            if (c == 't' && i + 4 <= s.Length && s.Substring(i, 4) == "true") { i += 4; return true; }
            if (c == 'f' && i + 5 <= s.Length && s.Substring(i, 5) == "false") { i += 5; return false; }
            if (c == 'n' && i + 4 <= s.Length && s.Substring(i, 4) == "null") { i += 4; return null; }
            int start = i;
            while (i < s.Length && "0123456789+-.eE".IndexOf(s[i]) >= 0) i++;
            return s.Substring(start, i - start);
        }

        static Dictionary<string, object> ParseObject(string s, ref int i)
        {
            var dict = new Dictionary<string, object>();
            i++; // skip '{'
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; break; }
                string key = ParseString(s, ref i);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                dict[key] = ParseValue(s, ref i);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') i++;
            }
            return dict;
        }

        static List<object> ParseArray(string s, ref int i)
        {
            var list = new List<object>();
            i++; // skip '['
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; break; }
                list.Add(ParseValue(s, ref i));
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') i++;
            }
            return list;
        }

        static string ParseString(string s, ref int i)
        {
            var sb = new StringBuilder();
            if (i < s.Length && s[i] == '"') i++;
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    if (e == '"' || e == '\\' || e == '/') sb.Append(e);
                    else if (e == 'n') sb.Append('\n');
                    else if (e == 'r') sb.Append('\r');
                    else if (e == 't') sb.Append('\t');
                    else if (e == 'b') sb.Append('\b');
                    else if (e == 'f') sb.Append('\f');
                    else if (e == 'u' && i + 4 <= s.Length)
                    {
                        int code;
                        if (int.TryParse(s.Substring(i, 4), System.Globalization.NumberStyles.HexNumber, null, out code))
                            sb.Append((char)code);
                        i += 4;
                    }
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }

    sealed class FullscreenMonitor : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("shell32.dll")]
        static extern int SHQueryUserNotificationState(out int state);
        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
        [DllImport("user32.dll")]
        static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr hWnd, StringBuilder text, int maxCount);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        const uint MONITOR_DEFAULTTONEAREST = 2;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        readonly Action<bool> onChange;
        readonly uint selfPid;
        public bool IsFullscreenActive { get; private set; }

        public FullscreenMonitor(Action<bool> onChange)
        {
            this.onChange = onChange;
            selfPid = (uint)Process.GetCurrentProcess().Id;
            timer.Tick += (o, e) => Check();
            timer.Start();
            Check();
        }

        public void Check()
        {
            bool detected = Detect();
            if (detected != IsFullscreenActive)
            {
                IsFullscreenActive = detected;
                if (onChange != null) onChange(detected);
            }
        }

        bool Detect()
        {
            try
            {
                int state;
                if (SHQueryUserNotificationState(out state) == 0)
                {
                    // Only QUNS_RUNNING_D3D_FULL_SCREEN is definite fullscreen
                    // evidence. QUNS_BUSY / QUNS_PRESENTATION_MODE can also mean
                    // the user merely enabled presentation or notification
                    // suppression with no fullscreen window at all, so those
                    // states fall through to the foreground rectangle test.
                    if (state == 3) return true;
                }

                IntPtr fg = GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;

                uint pid;
                GetWindowThreadProcessId(fg, out pid);
                if (pid == selfPid) return false;

                var cls = new StringBuilder(64);
                GetClassName(fg, cls, cls.Capacity);
                string className = cls.ToString();
                if (className == "Progman" || className == "WorkerW" || className == "Shell_TrayWnd" || className == "Shell_SecondaryTrayWnd")
                    return false;

                RECT wr;
                if (!GetWindowRect(fg, out wr)) return false;
                IntPtr mon = MonitorFromWindow(fg, MONITOR_DEFAULTTONEAREST);
                if (mon == IntPtr.Zero) return false;
                var mi = new MONITORINFO { cbSize = Marshal.SizeOf(typeof(MONITORINFO)) };
                if (!GetMonitorInfo(mon, ref mi)) return false;

                int mw = mi.rcMonitor.Right - mi.rcMonitor.Left;
                int mh = mi.rcMonitor.Bottom - mi.rcMonitor.Top;
                int ww = wr.Right - wr.Left;
                int wh = wr.Bottom - wr.Top;
                return mw > 0 && mh > 0 && ww >= mw - 2 && wh >= mh - 2
                    && wr.Left <= mi.rcMonitor.Left + 2 && wr.Top <= mi.rcMonitor.Top + 2;
            }
            catch (Exception) { return false; }
        }

        public void Dispose()
        {
            timer.Stop();
        }
    }

    static class LaunchAtLogin
    {
        const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ValueName = "Luminous";

        public static bool IsEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    return key.GetValue(ValueName) != null;
                }
            }
            catch (Exception) { return false; }
        }

        public static void SetEnabled(bool enabled)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null) return;
                    if (enabled)
                        key.SetValue(ValueName, "\"" + Forms.Application.ExecutablePath + "\" --background");
                    else
                        key.DeleteValue(ValueName, false);
                }
            }
            catch (Exception) { }
        }
    }
}
