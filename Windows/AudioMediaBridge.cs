using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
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

        public string ToWebMessageJson()
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder(340);
            sb.Append("{\"type\":\"luminous:audio\",\"level\":");
            sb.Append(Level.ToString("0.000", ci)).Append(",\"bass\":");
            sb.Append(Bass.ToString("0.000", ci)).Append(",\"mid\":");
            sb.Append(Mid.ToString("0.000", ci)).Append(",\"high\":");
            sb.Append(High.ToString("0.000", ci)).Append(",\"beat\":");
            sb.Append(Beat.ToString("0.000", ci)).Append(",\"active\":");
            sb.Append(Active ? "true" : "false").Append(",\"bands\":[");
            for (int i = 0; i < Bands.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Bands[i].ToString("0.000", ci));
            }
            sb.Append("]}");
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
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            [PreserveSig]
            int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
            [PreserveSig]
            int GetBufferSize(out uint numBufferFrames);
            [PreserveSig]
            int GetStreamLatency(out long hnsLatency);
            [PreserveSig]
            int GetCurrentPadding(out uint numPaddingFrames);
            [PreserveSig]
            int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr closestMatch);
            [PreserveSig]
            int GetMixFormat(out IntPtr ppDeviceFormat);
            [PreserveSig]
            int GetDevicePeriod(out long defaultPeriod, out long minPeriod);
            [PreserveSig]
            int Start();
            [PreserveSig]
            int Stop();
            [PreserveSig]
            int Reset();
            [PreserveSig]
            int SetEventHandle(IntPtr eventHandle);
            [PreserveSig]
            int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            [PreserveSig]
            int GetBuffer(out IntPtr ppData, out uint numFramesToRead, out uint flags, out ulong devicePos, out ulong qpcPos);
            [PreserveSig]
            int ReleaseBuffer(uint numFramesRead);
            [PreserveSig]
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

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct WAVEFORMATEXTENSIBLE
        {
            public WAVEFORMATEX Format;
            public ushort wValidBitsPerSample;
            public uint dwChannelMask;
            public Guid SubFormat;
        }

        enum SampleEncoding
        {
            Float32,
            Pcm16,
            Pcm24,
            Pcm32
        }

        static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
        static readonly Guid SubtypeIeeeFloat = new Guid("00000003-0000-0010-8000-00aa00389b71");
        static readonly Guid SubtypePcm = new Guid("00000001-0000-0010-8000-00aa00389b71");
        const ushort WaveFormatPcm = 1;
        const ushort WaveFormatIeeeFloat = 3;
        const ushort WaveFormatExtensible = 0xFFFE;
        const int eRender = 0;
        const int eConsole = 0;
        const int CLSCTX_ALL = 23;
        const int AUDCLNT_SHAREMODE_SHARED = 0;
        const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;
        const int RetryBaseMilliseconds = 250;
        const int RetryMaxMilliseconds = 8000;
        const double ReferenceSampleRate = 48000.0;
        const double NormalizedHannScale = 0.8165;

        const int FftSize = 512;
        const int MaxBandBinExclusive = FftSize / 2 - 1; // 255, matching the Mac clamp (bins 1..254)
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
        readonly ManualResetEvent stopSignal = new ManualResetEvent(false);
        volatile bool activeFlag;
        volatile bool disposed;
        volatile int generation;
        Thread worker;

        public AudioEngine(Dispatcher dispatcher, Action<AudioTelemetry> onFrame)
        {
            this.dispatcher = dispatcher;
            this.onFrame = onFrame;
            for (int i = 0; i < FftSize; i++)
                hann[i] = (float)(NormalizedHannScale * (1.0 - Math.Cos(2.0 * Math.PI * i / FftSize)));
            RebuildBandEdges(ReferenceSampleRate);
        }

        public void SetActive(bool shouldRun)
        {
            lock (gate)
            {
                if (disposed || shouldRun == activeFlag) return;
                int runId = unchecked(generation + 1);
                generation = runId;
                if (shouldRun)
                {
                    stopSignal.Reset();
                    ResetAnalyzer();
                    activeFlag = true;
                    var next = new Thread(delegate() { CaptureLoop(runId); });
                    next.IsBackground = true;
                    next.Name = "LuminousAudio";
                    next.SetApartmentState(ApartmentState.MTA);
                    worker = next;
                    try { next.Start(); }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("[Luminous] Unable to start audio worker: " + ex.Message);
                        worker = null;
                        activeFlag = false;
                        ResetAnalyzer();
                        EmitFrame(AudioTelemetry.Silent, runId, false);
                    }
                }
                else
                {
                    // Invalidate every callback queued by the old generation before asking
                    // the worker to stop. Stop must be synchronous so a following enable
                    // can never overlap two capture loops sharing the FFT buffers.
                    activeFlag = false;
                    stopSignal.Set();
                    Thread old = worker;
                    worker = null;
                    JoinWorker(old);
                    ResetAnalyzer();
                    EmitFrame(AudioTelemetry.Silent, runId, false);
                }
            }
        }

        static void JoinWorker(Thread thread)
        {
            if (thread == null || thread == Thread.CurrentThread) return;
            try { thread.Join(); }
            catch (Exception ex) { Debug.WriteLine("[Luminous] Audio worker join failed: " + ex.Message); }
        }

        bool IsRunning(int runId)
        {
            return !disposed && activeFlag && generation == runId;
        }

        void EmitFrame(AudioTelemetry frame, int runId, bool requireActive)
        {
            if (disposed || onFrame == null) return;
            if (runId != generation) return;
            if (requireActive && !activeFlag) return;
            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => {
                    if (disposed || runId != generation) return;
                    if (requireActive && !activeFlag) return;
                    onFrame(frame);
                }));
            }
            catch (Exception) { }
        }

        void CaptureLoop(int runId)
        {
            int failures = 0;
            while (IsRunning(runId))
            {
                try
                {
                    CaptureSession(runId, ref failures);
                }
                catch (Exception ex)
                {
                    if (!IsRunning(runId)) break;
                    if (failures < 1000) failures++;
                    Debug.WriteLine("[Luminous] Audio capture failure " + failures + ": " + ex.Message);
                    bool wasAudible = wasActive;
                    ResetAnalyzer();
                    if (wasAudible) EmitFrame(AudioTelemetry.Silent, runId, true);
                    int delay = RetryDelay(failures);
                    if (stopSignal.WaitOne(delay)) break;
                    continue;
                }
                // CaptureSession returns normally only when this run is being stopped.
                break;
            }
        }

        static int RetryDelay(int failures)
        {
            int steps = Math.Max(0, Math.Min(5, failures - 1));
            int delay = RetryBaseMilliseconds * (1 << steps);
            return Math.Min(RetryMaxMilliseconds, delay);
        }

        static COMException HrFailure(string operation, int hr)
        {
            return new COMException("WASAPI " + operation + " failed (HRESULT 0x" + hr.ToString("X8") + ")", hr);
        }

        static void ReleaseCom(object value)
        {
            if (value == null) return;
            try
            {
                if (Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
            }
            catch (Exception) { }
        }

        void CaptureSession(int runId, ref int failures)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioClient client = null;
            IAudioCaptureClient capture = null;
            IntPtr formatPtr = IntPtr.Zero;
            bool started = false;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                IMMDevice endpoint;
                int hr = enumerator.GetDefaultAudioEndpoint(eRender, eConsole, out endpoint);
                device = endpoint;
                if (hr < 0 || device == null) throw HrFailure("GetDefaultAudioEndpoint", hr);

                Guid iidClient = IID_IAudioClient;
                object objClient;
                hr = device.Activate(ref iidClient, CLSCTX_ALL, IntPtr.Zero, out objClient);
                client = objClient as IAudioClient;
                if (hr < 0 || client == null) throw HrFailure("IMMDevice.Activate", hr);

                hr = client.GetMixFormat(out formatPtr);
                if (hr < 0 || formatPtr == IntPtr.Zero) throw HrFailure("GetMixFormat", hr);
                var fmt = (WAVEFORMATEX)Marshal.PtrToStructure(formatPtr, typeof(WAVEFORMATEX));
                int channels = (int)fmt.nChannels;
                if (channels < 1) throw new NotSupportedException("WASAPI mix format has zero channels.");
                SampleEncoding encoding = ResolveEncoding(fmt, formatPtr);
                int bytesPerSample = BytesPerSample(encoding);
                if (fmt.nBlockAlign < channels * bytesPerSample)
                    throw new NotSupportedException("WASAPI mix format has an invalid block alignment.");
                if (fmt.nSamplesPerSec == 0)
                    throw new NotSupportedException("WASAPI mix format has an invalid sample rate.");
                RebuildBandEdges(fmt.nSamplesPerSec);

                // 100 ms buffer in 100-ns units.
                hr = client.Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK,
                    1000000, 0, formatPtr, IntPtr.Zero);
                if (hr < 0) throw HrFailure("IAudioClient.Initialize", hr);

                Guid iidCap = IID_IAudioCaptureClient;
                object objCap;
                hr = client.GetService(ref iidCap, out objCap);
                capture = objCap as IAudioCaptureClient;
                if (hr < 0 || capture == null) throw HrFailure("IAudioClient.GetService", hr);

                hr = client.Start();
                if (hr < 0) throw HrFailure("IAudioClient.Start", hr);
                started = true;
                failures = 0;

                byte[] rawBuf = new byte[16384];
                while (IsRunning(runId))
                {
                    if (stopSignal.WaitOne(30)) break;
                    bool gotPacket = false;
                    uint packetFrames;
                    hr = capture.GetNextPacketSize(out packetFrames);
                    if (hr < 0) throw HrFailure("GetNextPacketSize", hr);

                    while (packetFrames > 0 && IsRunning(runId))
                    {
                        IntPtr dataPtr;
                        uint framesRead, flags;
                        ulong devPos, qpcPos;
                        hr = capture.GetBuffer(out dataPtr, out framesRead, out flags, out devPos, out qpcPos);
                        if (hr < 0) throw HrFailure("IAudioCaptureClient.GetBuffer", hr);
                        int releaseHr = 0;
                        try
                        {
                            gotPacket = true;
                            int frames = (int)framesRead;
                            if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero)
                            {
                                int fill = Math.Min(frames, FftSize);
                                for (int i = 0; i < fill; i++)
                                {
                                    ring[ringPos] = 0f;
                                    ringPos = (ringPos + 1) & (FftSize - 1);
                                }
                            }
                            else if (frames > 0)
                            {
                                int byteCount = frames * (int)fmt.nBlockAlign;
                                if (rawBuf.Length < byteCount) rawBuf = new byte[byteCount];
                                Marshal.Copy(dataPtr, rawBuf, 0, byteCount);
                                int step = Math.Max(1, frames / FftSize);
                                for (int f = 0; f < frames; f += step)
                                {
                                    float sum = 0f;
                                    int frameOff = f * (int)fmt.nBlockAlign;
                                    for (int c = 0; c < channels; c++)
                                    {
                                        int off = frameOff + c * bytesPerSample;
                                        if (encoding == SampleEncoding.Float32)
                                            sum += BitConverter.ToSingle(rawBuf, off);
                                        else if (encoding == SampleEncoding.Pcm16)
                                            sum += BitConverter.ToInt16(rawBuf, off) / 32768f;
                                        else if (encoding == SampleEncoding.Pcm24)
                                        {
                                            int v = rawBuf[off] | (rawBuf[off + 1] << 8) | (rawBuf[off + 2] << 16);
                                            if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
                                            sum += v / 8388608f;
                                        }
                                        else // Pcm32, including 24 valid bits left-aligned in a 32-bit container
                                            sum += BitConverter.ToInt32(rawBuf, off) / 2147483648f;
                                    }
                                    ring[ringPos] = sum / channels;
                                    ringPos = (ringPos + 1) & (FftSize - 1);
                                }
                            }
                        }
                        finally
                        {
                            releaseHr = capture.ReleaseBuffer(framesRead);
                        }
                        if (releaseHr < 0) throw HrFailure("ReleaseBuffer", releaseHr);
                        hr = capture.GetNextPacketSize(out packetFrames);
                        if (hr < 0) throw HrFailure("GetNextPacketSize", hr);
                    }
                    if (!IsRunning(runId)) break;

                    if (!gotPacket)
                    {
                        for (int i = 0; i < 64; i++)
                        {
                            ring[ringPos] = 0f;
                            ringPos = (ringPos + 1) & (FftSize - 1);
                        }
                    }

                    var frame = ComputeFrame();
                    if (frame != null) EmitFrame(frame, runId, true);
                }
            }
            finally
            {
                if (started && client != null)
                {
                    try { client.Stop(); } catch (Exception) { }
                }
                if (formatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(formatPtr);
                ReleaseCom(capture);
                ReleaseCom(client);
                ReleaseCom(device);
                ReleaseCom(enumerator);
            }
        }

        static SampleEncoding ResolveEncoding(WAVEFORMATEX fmt, IntPtr formatPtr)
        {
            int bits = fmt.wBitsPerSample;
            if (fmt.wFormatTag == WaveFormatExtensible)
            {
                if (fmt.cbSize < 22)
                    throw new NotSupportedException("WAVEFORMATEXTENSIBLE is missing its extension.");
                var ext = (WAVEFORMATEXTENSIBLE)Marshal.PtrToStructure(formatPtr, typeof(WAVEFORMATEXTENSIBLE));
                if (ext.SubFormat == SubtypeIeeeFloat && bits == 32) return SampleEncoding.Float32;
                if (ext.SubFormat == SubtypePcm) return ResolvePcmEncoding(bits);
                throw new NotSupportedException("Unsupported WAVEFORMATEXTENSIBLE SubFormat (bits=" + bits + ").");
            }
            if (fmt.wFormatTag == WaveFormatIeeeFloat && bits == 32) return SampleEncoding.Float32;
            if (fmt.wFormatTag == WaveFormatPcm) return ResolvePcmEncoding(bits);
            throw new NotSupportedException("Unsupported WASAPI mix format tag=" + fmt.wFormatTag + " bits=" + bits);
        }

        static SampleEncoding ResolvePcmEncoding(int bits)
        {
            if (bits == 16) return SampleEncoding.Pcm16;
            if (bits == 24) return SampleEncoding.Pcm24;
            if (bits == 32) return SampleEncoding.Pcm32;
            throw new NotSupportedException("Unsupported PCM sample width: " + bits + " bits.");
        }

        static int BytesPerSample(SampleEncoding encoding)
        {
            if (encoding == SampleEncoding.Pcm16) return 2;
            if (encoding == SampleEncoding.Pcm24) return 3;
            return 4;
        }

        // The Mac reference spans 240^(t) bins at 48 kHz. A physical band edge is
        // 240^t * 48000 / 512 Hz, so for another device rate fs the equivalent bin is
        // 240^t * (48000 / fs). At 48 kHz this is identical to the Mac bin clamping.
        void RebuildBandEdges(double sampleRate)
        {
            if (!(sampleRate > 0.0)) sampleRate = ReferenceSampleRate;
            double binScale = ReferenceSampleRate / sampleRate;
            for (int i = 0; i < 32; i++)
            {
                double t0 = i / 32.0;
                double t1 = (i + 1) / 32.0;
                int b0 = (int)Math.Floor(Math.Pow(240.0, t0) * binScale);
                int b1 = (int)Math.Ceiling(Math.Pow(240.0, t1) * binScale);
                if (b0 < 1) b0 = 1;
                if (b0 > MaxBandBinExclusive - 1) b0 = MaxBandBinExclusive - 1;
                if (b1 < b0 + 1) b1 = b0 + 1;
                if (b1 > MaxBandBinExclusive) b1 = MaxBandBinExclusive;
                bandStart[i] = b0;
                bandEnd[i] = b1;
            }
        }

        void ResetAnalyzer()
        {
            Array.Clear(ring, 0, ring.Length);
            Array.Clear(fftRe, 0, fftRe.Length);
            Array.Clear(fftIm, 0, fftIm.Length);
            Array.Clear(smoothBands, 0, smoothBands.Length);
            ringPos = 0;
            bassAvg = 0.04f;
            beatDecay = 0f;
            quietFrames = 0;
            wasActive = false;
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
            // Mac calibration reference (vDSP on 512-point real input):
            //   vDSP_HANN_NORM: w[n] = 0.8165 * (1 - cos(2*pi*n/N))
            //   vDSP_fft_zrip forward output is 2*DFT, so vDSP_zvmags yields 4*|X|^2.
            //   Mac multiplies that power by 1/N and uses sqrt(peak)*18
            //   = sqrt(4*|X|^2/N)*18 = 36*|X|/sqrt(N).
            // This hand-written full complex FFT returns X directly (not 2*X), so
            // form the same scaled power peak = 4*(re^2+im^2)/N before the sqrt.
            // The normalized window above is part of that calibration; use N not N-1.
            for (int b = 0; b < 32; b++)
            {
                double peak = 0;
                for (int k = bandStart[b]; k < bandEnd[b]; k++)
                {
                    double power = 4.0 * (fftRe[k] * fftRe[k] + fftIm[k] * fftIm[k]) / FftSize;
                    if (power > peak) peak = power;
                }
                float db = (float)(Math.Log10(1.0 + Math.Sqrt(peak) * 18.0) / 1.35);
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
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                generation = unchecked(generation + 1);
                activeFlag = false;
                stopSignal.Set();
                Thread old = worker;
                worker = null;
                JoinWorker(old);
                ResetAnalyzer();
                try { stopSignal.Close(); } catch (Exception) { }
            }
        }
    }

    // Best-effort access to the Windows 10+ System Media Transport Controls session
    // manager. No WinRT reference is added to the csc build: everything is resolved
    // lazily through reflection and any unavailable/failed projection falls back to
    // the conservative window-title reader below.
    sealed class SmtcMediaReader
    {
        const BindingFlags InstanceFlags = BindingFlags.Public | BindingFlags.Instance;
        static Type managerType;
        static Type asyncInfoType;
        static Type sessionType;
        static PropertyInfo asyncStatusProperty;
        static MethodInfo currentSessionMethod;
        static MethodInfo sessionsMethod;
        static object manager;
        static bool initialized;
        static bool unavailable;
        static DateTime nextAttemptUtc = DateTime.MinValue;

        public static bool TryPoll(out MediaTelemetry found)
        {
            found = null;
            if (unavailable) return false;
            DateTime now = DateTime.UtcNow;
            if (manager == null && now < nextAttemptUtc) return false;
            try
            {
                if (manager == null)
                {
                    if (!Initialize()) return false;
                    MethodInfo request = managerType.GetMethod("RequestAsync", BindingFlags.Public | BindingFlags.Static);
                    if (request == null)
                    {
                        unavailable = true;
                        return false;
                    }
                    object operation = request.Invoke(null, null);
                    Type managerResultType;
                    manager = AwaitOperation(operation, request.ReturnType, 800, out managerResultType);
                    if (manager == null)
                    {
                        nextAttemptUtc = DateTime.UtcNow.AddSeconds(5);
                        return false;
                    }
                }
                found = ReadCurrentSession();
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Luminous] SMTC unavailable, using title fallback: " + ex.Message);
                manager = null;
                nextAttemptUtc = DateTime.UtcNow.AddSeconds(10);
                return false;
            }
        }

        static bool Initialize()
        {
            if (initialized) return managerType != null && asyncInfoType != null && asyncStatusProperty != null;
            initialized = true;
            try
            {
                managerType = Type.GetType("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager, Windows.Media.Control, ContentType=WindowsRuntime");
                asyncInfoType = Type.GetType("Windows.Foundation.IAsyncInfo, Windows.Foundation, ContentType=WindowsRuntime");
                if (managerType == null || asyncInfoType == null)
                {
                    unavailable = true;
                    return false;
                }
                asyncStatusProperty = asyncInfoType.GetProperty("Status");
                if (asyncStatusProperty == null)
                {
                    unavailable = true;
                    return false;
                }
                currentSessionMethod = managerType.GetMethod("GetCurrentSession", InstanceFlags);
                sessionsMethod = managerType.GetMethod("GetSessions", InstanceFlags);
                if (currentSessionMethod == null || sessionsMethod == null)
                {
                    unavailable = true;
                    return false;
                }
                sessionType = currentSessionMethod.ReturnType;
                if (sessionType == null)
                {
                    unavailable = true;
                    return false;
                }
                return true;
            }
            catch (Exception)
            {
                // Windows 7/8 or a .NET 4.0 host without WinRT projections: normal fallback.
                unavailable = true;
                return false;
            }
        }

        static MediaTelemetry ReadCurrentSession()
        {
            // Reflection Invoke returns WinRT objects as __ComObject RCWs. Invoke
            // methods/properties through the statically known projected member types
            // instead of looking members up on __ComObject.GetType().
            object current = currentSessionMethod.Invoke(manager, null);
            object rawSessions = sessionsMethod.Invoke(manager, null);
            var sessions = ToSessionList(rawSessions, sessionsMethod.ReturnType);
            object chosen = null;

            // Prefer an actually Playing session. CurrentSession may be a paused
            // background app while another app is the audible source.
            if (current != null && IsPlaying(GetPlaybackStatus(current))) chosen = current;
            if (chosen == null)
            {
                for (int i = 0; i < sessions.Count; i++)
                {
                    if (IsPlaying(GetPlaybackStatus(sessions[i])))
                    {
                        chosen = sessions[i];
                        break;
                    }
                }
            }
            // If nothing is playing, report a paused/stopped session's metadata with
            // playing=false so the UI can hide it, rather than scraping its dialogs.
            if (chosen == null && current != null) chosen = current;
            if (chosen == null)
            {
                for (int i = 0; i < sessions.Count; i++)
                {
                    string candidateStatus = GetPlaybackStatus(sessions[i]);
                    if (!string.Equals(candidateStatus, "Closed", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(candidateStatus, "Stopped", StringComparison.OrdinalIgnoreCase))
                    {
                        chosen = sessions[i];
                        break;
                    }
                }
            }
            if (chosen == null)
            {
                // An idle SMTC session list is authoritative. With no session at all,
                // a null result lets legacy players use the title fallback.
                return sessions.Count > 0 ? MediaTelemetry.Empty : null;
            }

            bool playing = IsPlaying(GetPlaybackStatus(chosen));
            MediaTelemetry info = ReadMediaProperties(chosen, playing);
            return info ?? MediaTelemetry.Empty;
        }

        static MediaTelemetry ReadMediaProperties(object session, bool playing)
        {
            MethodInfo method = sessionType.GetMethod("TryGetMediaPropertiesAsync", InstanceFlags);
            if (method == null) return null;
            object operation = method.Invoke(session, null);
            Type propertiesType;
            object props = AwaitOperation(operation, method.ReturnType, 650, out propertiesType);
            if (props == null || propertiesType == null) return null;
            string title = AsString(GetProperty(propertiesType, props, "Title")).Trim();
            if (title.Length == 0) return null;
            string artist = AsString(GetProperty(propertiesType, props, "Artist")).Trim();
            string album = AsString(GetProperty(propertiesType, props, "AlbumTitle")).Trim();
            return new MediaTelemetry
            {
                Title = title,
                Artist = artist,
                Album = album,
                Playing = playing,
                Accent = "#75e8cc"
            };
        }

        static string GetPlaybackStatus(object session)
        {
            MethodInfo method = sessionType.GetMethod("GetPlaybackInfo", InstanceFlags);
            if (method == null) return "";
            object info = method.Invoke(session, null);
            if (info == null) return "";
            object status = GetProperty(method.ReturnType, info, "PlaybackStatus");
            return status == null ? "" : status.ToString();
        }

        static bool IsPlaying(string status)
        {
            if (string.Equals(status, "Playing", StringComparison.OrdinalIgnoreCase)) return true;
            int numeric;
            return int.TryParse(status, NumberStyles.Integer, CultureInfo.InvariantCulture, out numeric) && numeric == 3;
        }

        static List<object> ToSessionList(object raw, Type listType)
        {
            var result = new List<object>();
            if (raw == null || listType == null) return result;
            try
            {
                PropertyInfo countProperty = listType.GetProperty("Count", InstanceFlags);
                PropertyInfo itemProperty = listType.GetProperty("Item", InstanceFlags);
                if (countProperty != null && itemProperty != null)
                {
                    int count = Convert.ToInt32(countProperty.GetValue(raw, null), CultureInfo.InvariantCulture);
                    for (int i = 0; i < count; i++)
                    {
                        object item = itemProperty.GetValue(raw, new object[] { i });
                        if (item != null) result.Add(item);
                    }
                    return result;
                }
            }
            catch (Exception ex) { Debug.WriteLine("[Luminous] SMTC session list reflection: " + ex.Message); }
            IEnumerable sequence = raw as IEnumerable;
            if (sequence != null)
            {
                foreach (object item in sequence) if (item != null) result.Add(item);
            }
            return result;
        }

        static object AwaitOperation(object operation, Type operationType, int timeoutMilliseconds, out Type resultType)
        {
            resultType = null;
            if (operation == null || operationType == null) return null;
            MethodInfo getResults = operationType.GetMethod("GetResults");
            if (getResults == null || asyncStatusProperty == null) return null;
            resultType = getResults.ReturnType;
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
            while (true)
            {
                object status = asyncStatusProperty.GetValue(operation, null);
                int code = AsyncStatusCode(status);
                if (code == 1) return getResults.Invoke(operation, null);
                if (code == 2 || code == 3) return null;
                if (DateTime.UtcNow >= deadline) return null;
                Thread.Sleep(8);
            }
        }

        static int AsyncStatusCode(object status)
        {
            if (status == null) return -1;
            string text = status as string;
            if (text != null)
            {
                if (string.Equals(text, "Started", StringComparison.OrdinalIgnoreCase)) return 0;
                if (string.Equals(text, "Completed", StringComparison.OrdinalIgnoreCase)) return 1;
                if (string.Equals(text, "Canceled", StringComparison.OrdinalIgnoreCase)) return 2;
                if (string.Equals(text, "Error", StringComparison.OrdinalIgnoreCase)) return 3;
            }
            try { return Convert.ToInt32(status, CultureInfo.InvariantCulture); }
            catch (Exception) { return -1; }
        }

        static object GetProperty(Type declaredType, object target, string name)
        {
            if (target == null || declaredType == null) return null;
            PropertyInfo property = declaredType.GetProperty(name, InstanceFlags);
            if (property == null) throw new MissingMemberException(declaredType.FullName, name);
            return property.GetValue(target, null);
        }

        static string AsString(object value)
        {
            return value == null ? "" : value.ToString();
        }
    }

    // Small WASAPI session probe used only to arbitrate the legacy window-title
    // fallback. A title is not accepted as "playing" unless its process owns an
    // Active render session. Paused/stopped legacy players keep their session but
    // change AudioSessionState to Inactive, which avoids stale-title false positives.
    sealed class AudioActivityProbe
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class SessionDeviceEnumeratorCom { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISessionDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out ISessionDevice endpoint);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISessionDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionManager2
        {
            [PreserveSig]
            int GetAudioSessionControl(IntPtr audioSessionGuid, int streamFlags, out IntPtr sessionControl);
            [PreserveSig]
            int GetSimpleAudioVolume(IntPtr audioSessionGuid, int streamFlags, out IntPtr audioVolume);
            [PreserveSig]
            int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnumerator);
            [PreserveSig]
            int RegisterSessionNotification(IntPtr sessionNotification);
            [PreserveSig]
            int UnregisterSessionNotification(IntPtr sessionNotification);
            [PreserveSig]
            int RegisterDuckNotification(IntPtr sessionId, IntPtr duckNotification);
            [PreserveSig]
            int UnregisterDuckNotification(IntPtr requestHandle);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionEnumerator
        {
            [PreserveSig]
            int GetCount(out int sessionCount);
            [PreserveSig]
            int GetSession(int sessionIndex, [MarshalAs(UnmanagedType.IUnknown)] out object sessionControl);
        }

        // IAudioSessionControl2's full vtable, including the IAudioSessionControl
        // base methods, in native order.
        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl2
        {
            [PreserveSig]
            int GetState(out int state);
            [PreserveSig]
            int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string displayName);
            [PreserveSig]
            int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string displayName, ref Guid eventContext);
            [PreserveSig]
            int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string iconPath);
            [PreserveSig]
            int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string iconPath, ref Guid eventContext);
            [PreserveSig]
            int GetGroupingParam(out Guid groupingParam);
            [PreserveSig]
            int SetGroupingParam(ref Guid groupingParam, ref Guid eventContext);
            [PreserveSig]
            int RegisterAudioSessionNotification(IntPtr notification);
            [PreserveSig]
            int UnregisterAudioSessionNotification(IntPtr notification);
            [PreserveSig]
            int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string sessionIdentifier);
            [PreserveSig]
            int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string sessionInstanceIdentifier);
            [PreserveSig]
            int GetProcessId(out uint processId);
            [PreserveSig]
            int IsSystemSoundsSession();
            [PreserveSig]
            int SetDuckingPreference(bool optOut);
        }

        static readonly Guid IID_IAudioSessionManager2 = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

        public static bool TryGetActiveRenderProcessIds(out HashSet<uint> processIds)
        {
            processIds = new HashSet<uint>();
            ISessionDeviceEnumerator enumerator = null;
            ISessionDevice device = null;
            IAudioSessionManager2 manager = null;
            IAudioSessionEnumerator sessions = null;
            try
            {
                enumerator = (ISessionDeviceEnumerator)new SessionDeviceEnumeratorCom();
                int hr = enumerator.GetDefaultAudioEndpoint(0, 0, out device);
                if (hr < 0 || device == null) return false;
                Guid iid = IID_IAudioSessionManager2;
                object objManager;
                hr = device.Activate(ref iid, 23, IntPtr.Zero, out objManager);
                manager = objManager as IAudioSessionManager2;
                if (hr < 0 || manager == null) return false;
                hr = manager.GetSessionEnumerator(out sessions);
                if (hr < 0 || sessions == null) return false;
                int count;
                hr = sessions.GetCount(out count);
                if (hr < 0 || count < 0) return false;
                for (int i = 0; i < count; i++)
                {
                    object raw = null;
                    try
                    {
                        hr = sessions.GetSession(i, out raw);
                        if (hr < 0 || raw == null) continue;
                        var control = (IAudioSessionControl2)raw;
                        int state;
                        if (control.GetState(out state) < 0 || state != 1) continue; // Active == 1
                        uint pid;
                        if (control.GetProcessId(out pid) >= 0 && pid != 0) processIds.Add(pid);
                    }
                    catch (Exception) { }
                    finally
                    {
                        if (raw != null)
                        {
                            try { if (Marshal.IsComObject(raw)) Marshal.ReleaseComObject(raw); }
                            catch (Exception) { }
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Luminous] Audio session activity probe failed: " + ex.Message);
                processIds.Clear();
                return false;
            }
            finally
            {
                ReleaseSessionCom(sessions);
                ReleaseSessionCom(manager);
                ReleaseSessionCom(device);
                ReleaseSessionCom(enumerator);
            }
        }

        static void ReleaseSessionCom(object value)
        {
            if (value == null) return;
            try
            {
                if (Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
            }
            catch (Exception) { }
        }
    }

    // Conservative Now Playing fallback for legacy players that do not publish SMTC.
    sealed class MediaEngine : IDisposable
    {
        delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        static extern IntPtr GetWindow(IntPtr hWnd, uint command);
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
        const uint GW_OWNER = 4;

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

        // Full normalized titles that are application chrome/status titles, not tracks.
        // These strings are also used to reject parser results used as title or artist.
        static readonly HashSet<string> NonTrackTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "spotify", "spotify free", "spotify premium", "spotify - free", "spotify - premium",
            "网易云音乐", "cloudmusic", "qq音乐", "qqmusic", "apple music", "applemusic",
            "yesplaymusic", "lx music", "lx-music-desktop", "foobar2000", "musicbee", "aimp",
            "preferences", "preference", "settings", "setting", "options", "about", "login", "log in",
            "sign in", "sign up", "register", "upgrade", "upgrade to premium", "premium",
            "search", "advertisement", "advertising", "ad", "ads", "消息", "通知", "搜索",
            "设置", "选项", "关于", "登录", "注册", "广告"
        };

        sealed class TitleCandidate
        {
            public MediaTelemetry Media;
            public string ProcessName;
            public int Score;
        }

        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        readonly Action<MediaTelemetry> onMedia;
        MediaTelemetry lastSent = MediaTelemetry.Empty;
        string lastFallbackProcess;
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
                lastFallbackProcess = null;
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
            MediaTelemetry smtc = null;
            bool smtcAuthoritative = false;
            try
            {
                smtcAuthoritative = SmtcMediaReader.TryPoll(out smtc);
            }
            catch (Exception ex) { Debug.WriteLine("[Luminous] SMTC poll exception: " + ex.Message); }
            if (smtcAuthoritative && smtc != null)
            {
                lastFallbackProcess = null;
                Emit(smtc);
                return;
            }

            MediaTelemetry found = null;
            try { found = PollWindowTitles(); }
            catch (Exception ex) { Debug.WriteLine("[Luminous] Title fallback exception: " + ex.Message); }
            Emit(found ?? MediaTelemetry.Empty);
        }

        MediaTelemetry PollWindowTitles()
        {
            HashSet<uint> activeRenderPids;
            if (!AudioActivityProbe.TryGetActiveRenderProcessIds(out activeRenderPids))
            {
                // Without playback evidence a structured stale title could be a
                // paused song. Prefer no capsule over claiming false playback.
                lastFallbackProcess = null;
                return null;
            }
            // Electron/Chromium players often render audio in a helper process with
            // the same executable name as the window-owning process. Keep the exact
            // PID set for native players and also allow that same-name case.
            var activeRenderNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (uint activePid in activeRenderPids)
            {
                string activeName = GetProcessBaseName(activePid);
                if (!string.IsNullOrEmpty(activeName)) activeRenderNames.Add(activeName);
            }
            var candidates = new List<TitleCandidate>();
            EnumWindows((hWnd, lParam) =>
            {
                if (!IsWindowVisible(hWnd)) return true;
                // WPF's hidden parking owner can own a real main window when
                // ShowInTaskbar is false, so ignore an owner only when that owner
                // is itself a visible top-level window (the dialog case).
                IntPtr owner = GetWindow(hWnd, GW_OWNER);
                if (owner != IntPtr.Zero && IsWindowVisible(owner)) return true;
                int len = GetWindowTextLength(hWnd);
                if (len < 3 || len > 240) return true;
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                string procName = GetProcessBaseName(pid);
                string appLabel;
                if (procName == null || !PlayerNames.TryGetValue(procName, out appLabel)) return true;
                if (!activeRenderPids.Contains(pid) && !activeRenderNames.Contains(procName)) return true;

                var sb = new StringBuilder(len + 1);
                GetWindowText(hWnd, sb, sb.Capacity);
                string raw = sb.ToString().Trim();
                if (raw.Length == 0 || IsNonTrackTitle(raw, procName)) return true;
                string title, artist;
                if (!TryParseTrackTitle(raw, procName, appLabel, out title, out artist)) return true;
                // Never use the application name as artist or album, and reject a
                // structured-looking title whose fields are still UI chrome labels.
                if (IsGenericField(title) || IsGenericField(artist)) return true;

                int score = 100;
                if (raw.IndexOf(" - ", StringComparison.Ordinal) >= 0) score += 5;
                if (title.Length > 1 && artist.Length > 0) score += 1;
                candidates.Add(new TitleCandidate
                {
                    Media = new MediaTelemetry
                    {
                        Title = title,
                        Artist = artist,
                        Album = "",
                        Playing = true,
                        Accent = "#75e8cc"
                    },
                    ProcessName = procName,
                    Score = score
                });
                return true;
            }, IntPtr.Zero);

            if (candidates.Count == 0)
            {
                lastFallbackProcess = null;
                return null;
            }

            // Collect every structured candidate instead of accepting the first one.
            // Prefer the best score, and keep the previous process on a tie so two
            // similarly named windows do not flap between titles every two seconds.
            TitleCandidate best = candidates[0];
            for (int i = 1; i < candidates.Count; i++)
            {
                TitleCandidate item = candidates[i];
                if (item.Score > best.Score)
                {
                    best = item;
                }
                else if (item.Score == best.Score && lastFallbackProcess != null
                    && string.Equals(item.ProcessName, lastFallbackProcess, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(best.ProcessName, lastFallbackProcess, StringComparison.OrdinalIgnoreCase))
                {
                    best = item;
                }
            }
            lastFallbackProcess = best.ProcessName;
            return best.Media;
        }

        static bool IsNonTrackTitle(string raw, string procName)
        {
            string title = raw.Trim();
            if (title.Length == 0) return true;
            if (NonTrackTitles.Contains(title)) return true;
            if (string.Equals(procName, "spotify", StringComparison.OrdinalIgnoreCase))
            {
                string compact = title.ToLowerInvariant()
                    .Replace(" - ", " ").Replace(" \u2013 ", " ").Replace(" \u2014 ", " ");
                if (compact == "spotify"
                    || compact == "spotify free" || compact == "spotify premium"
                    || compact.StartsWith("spotify free ", StringComparison.Ordinal)
                    || compact.StartsWith("spotify premium ", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        static bool IsGenericField(string value)
        {
            if (value == null) return true;
            string trimmed = value.Trim();
            return trimmed.Length == 0 || NonTrackTitles.Contains(trimmed);
        }

        static string StripAppSuffix(string raw, string procName, string appLabel)
        {
            string trimmed = raw.Trim();
            string[] suffixes = { appLabel, procName };
            string[] separators = { " - ", " \u2013 ", " \u2014 ", " | " };
            for (int s = 0; s < suffixes.Length; s++)
            {
                string suffix = suffixes[s];
                if (string.IsNullOrEmpty(suffix)) continue;
                for (int d = 0; d < separators.Length; d++)
                {
                    string tail = separators[d] + suffix;
                    if (trimmed.Length > tail.Length && trimmed.EndsWith(tail, StringComparison.OrdinalIgnoreCase))
                        return trimmed.Substring(0, trimmed.Length - tail.Length).Trim();
                }
            }
            return trimmed;
        }

        static bool TryParseTrackTitle(string raw, string procName, string appLabel,
            out string title, out string artist)
        {
            title = null;
            artist = null;
            string cleaned = StripAppSuffix(raw, procName, appLabel);
            string[] separators = { " - ", " \u2013 ", " \u2014 " };
            bool spotify = string.Equals(procName, "spotify", StringComparison.OrdinalIgnoreCase);
            int split = -1;
            string delimiter = null;
            for (int d = 0; d < separators.Length; d++)
            {
                string candidateDelimiter = separators[d];
                int pos = spotify
                    ? cleaned.IndexOf(candidateDelimiter, StringComparison.Ordinal)
                    : cleaned.LastIndexOf(candidateDelimiter, StringComparison.Ordinal);
                if (pos <= 0 || pos + candidateDelimiter.Length >= cleaned.Length) continue;
                if (split < 0 || (spotify ? pos < split : pos > split))
                {
                    split = pos;
                    delimiter = candidateDelimiter;
                }
            }
            if (split < 0 || delimiter == null) return false;
            string left = cleaned.Substring(0, split).Trim();
            string right = cleaned.Substring(split + delimiter.Length).Trim();
            if (left.Length == 0 || right.Length == 0) return false;
            if (spotify)
            {
                artist = left;
                title = right;
            }
            else
            {
                title = left;
                artist = right;
            }
            return title.Length > 0 && artist.Length > 0;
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
