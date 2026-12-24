using System;
using System.Collections.Generic;

namespace RogControl.Services
{
    // What the FPS counter shows. Ok is false while the game draws nothing.
    public struct FpsReading
    {
        public bool Ok;
        public double Fps, FrameMs, Low1;
    }

    // Decisions and arithmetic of the FPS counter (Services/FpsMonitor.cs), without Windows calls, so the tests can run them.
    // The method follows Universal x86 Tuning Utility (Services/Performance/FrameTimestampBuffer.cs, GPL-3.0): the time between two
    // presents of the same swap chain is a frame time, and the 1% low is the average of the slowest 1% of them.
    public static class FpsRules
    {
        // The game to measure: the one in front, else the one measured before, else the first one found. 0 = none.
        public static int Target(IList<int> games, int foreground, int current)
        {
            if (games == null || games.Count == 0) return 0;
            return games.Contains(foreground) ? foreground : games.Contains(current) ? current : games[0];
        }

        // DXGI's Present event: swap chain address, then the flags. A test present (flag 1) draws no frame.
        public static bool DxgiFrame(byte[] data, int pointerSize, out ulong chain)
        {
            chain = 0;
            if (data == null || (pointerSize != 4 && pointerSize != 8) || data.Length < pointerSize + 4) return false;
            chain = pointerSize == 8 ? BitConverter.ToUInt64(data, 0) : BitConverter.ToUInt32(data, 0);
            return (BitConverter.ToUInt32(data, pointerSize) & 1) == 0;
        }
    }

    // The presents of one game. Add comes from the trace thread, Read from others.
    public sealed class FrameTimes
    {
        public const double NowMs = 1000, LowMs = 30000;
        const double PauseMs = 1000;
        const int Capacity = 32768;
        readonly double[] _at = new double[Capacity];
        readonly ulong[] _chain = new ulong[Capacity];
        int _next, _count;
        bool _dxgi;

        // The graphics kernel reports the presents of DirectX games a second time, so its events count only for a game
        // without DXGI events (Vulkan, OpenGL).
        public void Add(double atMs, ulong chain, bool dxgi)
        {
            lock (_at)
            {
                if (dxgi && !_dxgi) { _dxgi = true; _count = _next = 0; }
                if (!dxgi && _dxgi) return;
                _at[_next] = atMs;
                _chain[_next] = chain;
                _next = (_next + 1) % Capacity;
                if (_count < Capacity) _count++;
            }
        }

        int Index(int back) { return (_next - 1 - back + 2 * Capacity) % Capacity; }

        public FpsReading Read(double nowMs)
        {
            var r = new FpsReading();
            lock (_at)
            {
                // The swap chain with the most frames in the last second is the game's picture; others are overlays or video.
                var seen = new Dictionary<ulong, int>();
                ulong main = 0;
                int most = 0;
                for (int b = 0; b < _count && _at[Index(b)] >= nowMs - NowMs; b++)
                {
                    int n;
                    ulong c = _chain[Index(b)];
                    seen.TryGetValue(c, out n);
                    seen[c] = ++n;
                    if (n > most) { most = n; main = c; }
                }
                if (most == 0) return r;
                var times = new List<double>();
                double later = double.NaN, sum = 0;
                int recent = 0;
                for (int b = 0; b < _count; b++)
                {
                    int i = Index(b);
                    if (_at[i] < nowMs - LowMs) break;
                    if (_chain[i] != main) continue;
                    double t = later - _at[i];
                    // A longer gap is a loading screen or a pause, not a frame.
                    if (t > 0 && t < PauseMs)
                    {
                        times.Add(t);
                        if (later >= nowMs - NowMs) { sum += t; recent++; }
                    }
                    later = _at[i];
                }
                if (recent == 0) return r;
                times.Sort();
                int worst = Math.Max(1, (int)Math.Ceiling(times.Count * 0.01));
                double slow = 0;
                for (int i = times.Count - worst; i < times.Count; i++) slow += times[i];
                r.Ok = true;
                r.FrameMs = sum / recent;
                r.Fps = 1000 / r.FrameMs;
                r.Low1 = 1000 / (slow / worst);
                return r;
            }
        }
    }
}
