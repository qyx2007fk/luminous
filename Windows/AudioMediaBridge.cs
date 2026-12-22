using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Threading;

namespace Luminous
{
    sealed class AudioTelemetry
    {
        public float Level;
        public float Bass;
        public float Mid;
        public float High;
        public float Beat;
        public bool Active;
        public float[] Bands = new float[32];

        public static readonly AudioTelemetry Silent = new AudioTelemetry();

        public string ToJsCall()
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(320);
            sb.Append("luminousAudio(");
            sb.Append(Level.ToString("0.000", ci)).Append(',');
            sb.Append(Bass.ToString("0.000", ci)).Append(',');
            sb.Append(Mid.ToString("0.000", ci)).Append(',');
            sb.Append(High.ToString("0.000", ci)).Append(',');
            sb.Append(Beat.ToString("0.000", ci)).Append(',');
            sb.Append(Active ? "true" : "false").Append(",[");
            for (int i = 0; i < Bands.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Bands[i].ToString("0.000", ci));
            }
            sb.Append("])");
            return sb.ToString();
        }
    }

    sealed class MediaTelemetry
    {
        public string Title = "";
        public string Artist = "";
        public string Album = "";
        public bool Playing;
        public string Accent = "#75e8cc";

        public static readonly MediaTelemetry Empty = new MediaTelemetry();

        public bool Matches(MediaTelemetry other)
        {
            if (other == null) return false;
            return Playing == other.Playing
                && string.Equals(Title, other.Title, StringComparison.Ordinal)
                && string.Equals(Artist, other.Artist, StringComparison.Ordinal)
                && string.Equals(Album, other.Album, StringComparison.Ordinal);
        }

        public string ToJson()
        {
            var sb = new StringBuilder(160);
            sb.Append('{');
            sb.Append("\"title\":"); AppendJson(sb, Title ?? "");
            sb.Append(",\"artist\":"); AppendJson(sb, Artist ?? "");
            sb.Append(",\"album\":"); AppendJson(sb, Album ?? "");
            sb.Append(",\"playing\":"); sb.Append(Playing ? "true" : "false");
            sb.Append(",\"accent\":"); AppendJson(sb, Accent ?? "#75e8cc");
            sb.Append('}');
            return sb.ToString();
        }

        static void AppendJson(StringBuilder sb, string s)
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
    }

    // Zero-dependency WASAPI Loopback system audio FFT engine (strictly C# 5.0 / .NET 4.x)
    sealed class AudioEngine : IDisposable
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumeratorCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
            int GetBufferSize(out uint numBufferFrames);
            int GetStreamLatency(out long hnsLatency);
            int GetCurrentPadding(out uint numPaddingFrames);
            int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr closestMatch);
            int GetMixFormat(out IntPtr ppDeviceFormat);
            int GetDevicePeriod(out long defaultPeriod, out long minPeriod);
            int Start();
            int Stop();
            int Reset();
            int SetEventHandle(IntPtr eventHandle);
            int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            int GetBuffer(out IntPtr ppData, out uint numFramesToRead, out uint flags, out ulong devicePos, out ulong qpcPos);
            int ReleaseBuffer(uint numFramesRead);
            int GetNextPacketSize(out uint numFramesInNextPacket);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
        const int eRender = 0;
        const int eConsole = 0;
        const int CLSCTX_ALL = 23;
        const int AUDCLNT_SHAREMODE_SHARED = 0;
        const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

        const int FftSize = 512;
        readonly Dispatcher dispatcher;
        readonly Action<AudioTelemetry> onFrame;
        readonly float[] hann = new float[FftSize];
        readonly float[] ring = new float[FftSize];
        readonly double[] fftRe = new double[FftSize];
        readonly double[] fftIm = new double[FftSize];
        readonly float[] smoothBands = new float[32];
        readonly int[] bandStart = new int[32];
        readonly int[] bandEnd = new int[32];
        int ringPos;
        float bassAvg = 0.04f;
        float beatDecay;
        int quietFrames;
        bool wasActive;

        readonly object gate = new object();
        volatile bool activeFlag;
        volatile bool disposed;
        Thread worker;

        public AudioEngine(Dispatcher dispatcher, Action<AudioTelemetry> onFrame)
        {
            this.dispatcher = dispatcher;
            this.onFrame = onFrame;
            for (int i = 0; i < FftSize; i++)
                hann[i] = (float)(0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1))));
            for (int i = 0; i < 32; i++)
            {
                double t0 = i / 32.0;
                double t1 = (i + 1) / 32.0;
                int b0 = Math.Max(1, (int)Math.Floor(Math.Pow(240.0, t0)));
                int b1 = Math.Max(b0 + 1, Math.Min(255, (int)Math.Ceiling(Math.Pow(240.0, t1))));
                bandStart[i] = b0;
                bandEnd[i] = b1;
            }
        }

        public void SetActive(bool shouldRun)
        {
            lock (gate)
            {
                if (disposed || shouldRun == activeFlag) return;
                activeFlag = shouldRun;
                if (shouldRun)
                {
                    worker = new Thread(CaptureLoop) { IsBackground = true, Name = "LuminousAudio" };
                    worker.SetApartmentState(ApartmentState.MTA);
                    worker.Start();
                }
                else
                {
                    EmitFrame(AudioTelemetry.Silent);
                }
            }
        }

        void EmitFrame(AudioTelemetry frame)
        {
            if (disposed || onFrame == null) return;
            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => {
                    if (!disposed) onFrame(frame);
                }));
            }
            catch (Exception) { }
        }

        void CaptureLoop()
        {
            while (activeFlag && !disposed)
            {
                IMMDeviceEnumerator enumerator = null;
                IMMDevice device = null;
                IAudioClient client = null;
                IAudioCaptureClient capture = null;
                IntPtr formatPtr = IntPtr.Zero;
                try
                {
                    enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                    if (enumerator.GetDefaultAudioEndpoint(eRender, eConsole, out device) != 0 || device == null)
                    {
                        Thread.Sleep(2000);
                        continue;
                    }
                    Guid iidClient = IID_IAudioClient;
                    object objClient;
                    if (device.Activate(ref iidClient, CLSCTX_ALL, IntPtr.Zero, out objClient) != 0 || objClient == null)
                    {
                        Thread.Sleep(2000);
                        continue;
                    }
                    client = (IAudioClient)objClient;
                    if (client.GetMixFormat(out formatPtr) != 0 || formatPtr == IntPtr.Zero)
                    {
                        Thread.Sleep(2000);
                        continue;
                    }
                    var fmt = (WAVEFORMATEX)Marshal.PtrToStructure(formatPtr, typeof(WAVEFORMATEX));
                    int channels = Math.Max(1, (int)fmt.nChannels);
                    int bits = fmt.wBitsPerSample;
                    bool isFloat = (fmt.wFormatTag == 3) || (fmt.wFormatTag == 0xFFFE && bits == 32);

                    // 100ms buffer in 100-ns units
                    if (client.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK, 1000000, 0, formatPtr, IntPtr.Zero) != 0)
                    {
                        Thread.Sleep(2000);
                        continue;
                    }
                    Guid iidCap = IID_IAudioCaptureClient;
                    object objCap;
                    if (client.GetService(ref iidCap, out objCap) != 0 || objCap == null)
                    {
                        Thread.Sleep(2000);
                        continue;
                    }
                    capture = (IAudioCaptureClient)objCap;
                    if (client.Start() != 0)
                    {
                        Thread.Sleep(2000);
                        continue;
                    }

                    byte[] rawBuf = new byte[16384];
                    while (activeFlag && !disposed)
                    {
                        Thread.Sleep(30);
                        bool gotPacket = false;
                        uint packetFrames = 0;
                        int hrNext = capture.GetNextPacketSize(out packetFrames);
                        if (hrNext != 0) break;

                        while (packetFrames > 0 && activeFlag && !disposed)
                        {
                            IntPtr dataPtr;
                            uint framesRead, flags;
                            ulong devPos, qpcPos;
                            int hr = capture.GetBuffer(out dataPtr, out framesRead, out flags, out devPos, out qpcPos);
                            if (hr != 0) { packetFrames = 0; break; }
                            try
                            {
                                gotPacket = true;
                                if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero)
                                {
                                    int fill = Math.Min((int)framesRead, FftSize);
                                    for (int i = 0; i < fill; i++)
                                    {
                                        ring[ringPos] = 0f;
                                        ringPos = (ringPos + 1) & (FftSize - 1);
                                    }
                                }
                                else
                                {
                                    int byteCount = (int)framesRead * fmt.nBlockAlign;
                                    if (byteCount > 0)
                                    {
                                        if (rawBuf.Length < byteCount) rawBuf = new byte[byteCount];
                                        Marshal.Copy(dataPtr, rawBuf, 0, byteCount);
                                        int step = Math.Max(1, (int)framesRead / FftSize);
                                        for (int f = 0; f < (int)framesRead; f += step)
                                        {
                                            float sum = 0f;
                                            int frameOff = f * fmt.nBlockAlign;
                                            if (isFloat && bits == 32)
                                            {
                                                for (int c = 0; c < channels; c++)
                                                    sum += BitConverter.ToSingle(rawBuf, frameOff + c * 4);
                                            }
                                            else if (bits == 16)
                                            {
                                                for (int c = 0; c < channels; c++)
                                                    sum += BitConverter.ToInt16(rawBuf, frameOff + c * 2) / 32768f;
                                            }
                                            ring[ringPos] = sum / channels;
                                            ringPos = (ringPos + 1) & (FftSize - 1);
                                        }
                                    }
                                }
                            }
                            finally
                            {
                                capture.ReleaseBuffer(framesRead);
                            }
                            if (capture.GetNextPacketSize(out packetFrames) != 0) break;
                        }

                        if (!gotPacket)
                        {
                            for (int i = 0; i < 64; i++)
                            {
                                ring[ringPos] = 0f;
                                ringPos = (ringPos + 1) & (FftSize - 1);
                            }
                        }

                        var frame = ComputeFrame();
                        if (frame != null) EmitFrame(frame);
                    }
                }
                catch (Exception)
                {
                    Thread.Sleep(2000);
                }
                finally
                {
                    try { if (client != null) client.Stop(); } catch (Exception) { }
                    if (formatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(formatPtr);
                    if (capture != null) Marshal.ReleaseComObject(capture);
                    if (client != null) Marshal.ReleaseComObject(client);
                    if (device != null) Marshal.ReleaseComObject(device);
                    if (enumerator != null) Marshal.ReleaseComObject(enumerator);
                }
            }
        }

        AudioTelemetry ComputeFrame()
        {
            double sumSq = 0;
            for (int i = 0; i < FftSize; i++)
            {
                float s = ring[(ringPos + i) & (FftSize - 1)];
                sumSq += s * s;
                fftRe[i] = s * hann[i];
                fftIm[i] = 0.0;
            }
            float rms = (float)Math.Sqrt(sumSq / FftSize);
            if (rms < 0.0008f)
            {
                quietFrames++;
                if (quietFrames > 18)
                {
                    if (wasActive)
                    {
                        wasActive = false;
                        Array.Clear(smoothBands, 0, smoothBands.Length);
                        beatDecay = 0;
                        return AudioTelemetry.Silent;
                    }
                    return null;
                }
            }
            else
            {
                quietFrames = 0;
                wasActive = true;
            }

            // In-place radix-2 Cooley-Tukey FFT
            int j = 0;
            for (int i = 1; i < FftSize; i++)
            {
                int bit = FftSize >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j)
                {
                    double tr = fftRe[i]; fftRe[i] = fftRe[j]; fftRe[j] = tr;
                    double ti = fftIm[i]; fftIm[i] = fftIm[j]; fftIm[j] = ti;
                }
            }
            for (int len = 2; len <= FftSize; len <<= 1)
            {
                double ang = -2.0 * Math.PI / len;
                double wlenR = Math.Cos(ang);
                double wlenI = Math.Sin(ang);
                for (int i = 0; i < FftSize; i += len)
                {
                    double wR = 1.0, wI = 0.0;
                    int half = len >> 1;
                    for (int k = 0; k < half; k++)
                    {
                        double uR = fftRe[i + k];
                        double uI = fftIm[i + k];
                        double vR = fftRe[i + k + half] * wR - fftIm[i + k + half] * wI;
                        double vI = fftRe[i + k + half] * wI + fftIm[i + k + half] * wR;
                        fftRe[i + k] = uR + vR;
                        fftIm[i + k] = uI + vI;
                        fftRe[i + k + half] = uR - vR;
                        fftIm[i + k + half] = uI - vI;
                        double nextR = wR * wlenR - wI * wlenI;
                        wI = wR * wlenI + wI * wlenR;
                        wR = nextR;
                    }
                }
            }

            var outBands = new float[32];
            double invN = 1.0 / FftSize;
            for (int b = 0; b < 32; b++)
            {
                double peak = 0;
                for (int k = bandStart[b]; k < bandEnd[b]; k++)
                {
                    double mag = Math.Sqrt(fftRe[k] * fftRe[k] + fftIm[k] * fftIm[k]) * invN;
                    if (mag > peak) peak = mag;
                }
                float db = (float)(Math.Log10(1.0 + peak * 36.0) / 1.35);
                if (db < 0f) db = 0f;
                if (db > 1f) db = 1f;
                float prev = smoothBands[b];
                float next = db > prev ? (prev * 0.42f + db * 0.58f) : (prev * 0.78f + db * 0.22f);
                smoothBands[b] = next;
                outBands[b] = next;
            }

            float bass = (outBands[0] + outBands[1] + outBands[2] + outBands[3] + outBands[4]) / 5f;
            float mid = (outBands[8] + outBands[10] + outBands[12] + outBands[14] + outBands[16]) / 5f;
            float high = (outBands[20] + outBands[23] + outBands[26] + outBands[29]) / 4f;
            float level = Math.Min(1f, rms * 4.5f);

            bassAvg = bassAvg * 0.94f + bass * 0.06f;
            if (bass > Math.Max(0.16f, bassAvg * 1.32f))
                beatDecay = Math.Min(1f, Math.Max(beatDecay, (bass - bassAvg) * 3.2f));
            else
                beatDecay *= 0.84f;

            return new AudioTelemetry {
                Level = level,
                Bass = bass,
                Mid = mid,
                High = high,
                Beat = beatDecay,
                Active = wasActive,
                Bands = outBands
            };
        }

        public void Dispose()
        {
            disposed = true;
            activeFlag = false;
        }
    }

    // Zero-dependency Now Playing media detector for popular Windows music players
    sealed class MediaEngine : IDisposable
    {
        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageName(IntPtr hProcess, int flags, StringBuilder text, ref int size);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr hObject);

        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        static readonly Dictionary<string, string> PlayerNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "spotify", "Spotify" },
            { "cloudmusic", "网易云音乐" },
            { "qqmusic", "QQ音乐" },
            { "applemusic", "Apple Music" },
            { "yesplaymusic", "YesPlayMusic" },
            { "lx-music-desktop", "LX Music" },
            { "foobar2000", "foobar2000" },
            { "musicbee", "MusicBee" },
            { "aimp", "AIMP" }
        };

        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        readonly Action<MediaTelemetry> onMedia;
        MediaTelemetry lastSent = MediaTelemetry.Empty;
        bool enabled;
        bool disposed;

        public MediaEngine(Action<MediaTelemetry> onMedia)
        {
            this.onMedia = onMedia;
            timer.Tick += (o, e) => Poll();
        }

        public void SetActive(bool shouldRun)
        {
            if (disposed || shouldRun == enabled) return;
            enabled = shouldRun;
            if (!enabled)
            {
                timer.Stop();
                Emit(MediaTelemetry.Empty);
                return;
            }
            timer.Start();
            Poll();
        }

        void Emit(MediaTelemetry next)
        {
            if (disposed || onMedia == null) return;
            if (!next.Matches(lastSent))
            {
                lastSent = next;
                onMedia(next);
            }
        }

        void Poll()
        {
            if (!enabled || disposed) return;
            MediaTelemetry found = null;
            try
            {
                EnumWindows((hWnd, lParam) => {
                    int len = GetWindowTextLength(hWnd);
                    if (len < 3 || len > 240) return true;
                    uint pid;
                    GetWindowThreadProcessId(hWnd, out pid);
                    string procName = GetProcessBaseName(pid);
                    string appLabel;
                    if (procName == null || !PlayerNames.TryGetValue(procName, out appLabel)) return true;

                    var sb = new StringBuilder(len + 1);
                    GetWindowText(hWnd, sb, sb.Capacity);
                    string raw = sb.ToString().Trim();
                    if (string.IsNullOrEmpty(raw)) return true;
                    if (string.Equals(raw, "Spotify", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(raw, "Spotify Free", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(raw, "Spotify Premium", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(raw, "网易云音乐", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(raw, "QQ音乐", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(raw, "Apple Music", StringComparison.OrdinalIgnoreCase))
                        return true;

                    string title = raw;
                    string artist = appLabel;
                    int sep = raw.IndexOf(" - ", StringComparison.Ordinal);
                    if (sep > 0 && sep + 3 < raw.Length)
                    {
                        string left = raw.Substring(0, sep).Trim();
                        string right = raw.Substring(sep + 3).Trim();
                        if (string.Equals(procName, "spotify", StringComparison.OrdinalIgnoreCase))
                        {
                            artist = left;
                            title = right;
                        }
                        else
                        {
                            title = left;
                            artist = right;
                        }
                    }
                    found = new MediaTelemetry {
                        Title = title,
                        Artist = artist,
                        Album = appLabel,
                        Playing = true,
                        Accent = "#75e8cc"
                    };
                    return false;
                }, IntPtr.Zero);
            }
            catch (Exception) { }
            Emit(found ?? MediaTelemetry.Empty);
        }

        static string GetProcessBaseName(uint pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(260);
                int cap = sb.Capacity;
                if (!QueryFullProcessImageName(h, 0, sb, ref cap)) return null;
                return Path.GetFileNameWithoutExtension(sb.ToString());
            }
            catch (Exception) { return null; }
            finally { CloseHandle(h); }
        }

        public void Dispose()
        {
            disposed = true;
            timer.Stop();
        }
    }
}
