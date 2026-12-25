using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace RogControl.Services
{
    // Counts the frames of the running game with Windows' own event tracing (ETW), as Universal x86 Tuning Utility does
    // (Services/Performance/FpsTraceProcessor.cs, GPL-3.0) and PresentMon. Nothing is loaded into the game and nothing is
    // written to it. The trace runs only while a detected game runs and the setting FpsCounter is on, also in dry run.
    public static class FpsMonitor
    {
        // Event numbers and the keyword as in PresentMon (PresentData/ETW, MIT).
        static readonly Guid Dxgi = new Guid("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
        const int DxgiPresent = 42, DxgiPresentOverlay = 55;
        static readonly Guid DxgKrnl = new Guid("802EC45A-1E99-4B83-9920-87C98277BA9D");
        const int KernelPresent = 184;
        const ulong KernelPresentKeyword = 0x8000000;
        // A fixed name: a trace left behind by a crash is replaced by the next one instead of running until Windows restarts.
        const string SessionName = "RogControl-FPS";

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

        static readonly object Gate = new object();
        static TraceEventSession _session;
        static IList<int> _games = new List<int>();
        static volatile FrameTimes _frames = new FrameTimes();
        static volatile int _target;
        static DateTime _retryAt = DateTime.MinValue;
        static long _flushed;

        public static string Error { get; private set; } = "";
        public static bool Running { get { lock (Gate) return _session != null; } }

        public static int ForegroundPid()
        {
            uint pid;
            GetWindowThreadProcessId(GetForegroundWindow(), out pid);
            return (int)pid;
        }

        // Engine tick (pool thread). games: process ids of the games found by the last scan.
        public static void Tick(bool on, IList<int> games)
        {
            lock (Gate)
            {
                _games = games ?? new List<int>();
                if (!on) _retryAt = DateTime.MinValue;
                if (!on || _games.Count == 0) { StopLocked(); if (!on) Error = ""; return; }
                if (_session != null || DateTime.UtcNow < _retryAt) return;
                try { StartLocked(); Error = ""; }
                catch (Exception ex)
                {
                    Error = ex.Message;
                    _retryAt = DateTime.UtcNow.AddMinutes(10);
                    Log.Warn("FPS counter could not start: " + ex.Message);
                    StopLocked();
                }
            }
        }

        static void StartLocked()
        {
            var s = _session = new TraceEventSession(SessionName) { StopOnDispose = true };
            var source = s.Source;
            source.AllEvents += OnEvent;
            // Only the events that are counted, so the trace costs next to nothing.
            s.EnableProvider(Dxgi, TraceEventLevel.Informational, ulong.MaxValue, new TraceEventProviderOptions { EventIDsToEnable = new List<int> { DxgiPresent, DxgiPresentOverlay } });
            s.EnableProvider(DxgKrnl, TraceEventLevel.Informational, KernelPresentKeyword, new TraceEventProviderOptions { EventIDsToEnable = new List<int> { KernelPresent } });
            new Thread(() =>
            {
                try { source.Process(); }
                catch (Exception ex) { Log.Debug("FPS trace ended: " + ex.Message); }
                // Ended by another program (logman, a trace tool): the next tick starts it again.
                lock (Gate) if (_session == s) { _retryAt = DateTime.UtcNow.AddMinutes(1); StopLocked(); }
            }) { IsBackground = true, Name = "FPS trace" }.Start();
            Log.Info("FPS counter started");
        }

        static void StopLocked()
        {
            var s = _session;
            _session = null;
            _target = 0;
            if (s == null) return;
            try { s.Dispose(); } catch (Exception ex) { Log.Debug("FPS trace not closed: " + ex.Message); }
            Log.Info("FPS counter stopped");
        }

        // The trace thread: a fault here must not end the app.
        static void OnEvent(TraceEvent e)
        {
            try
            {
                if (_target == 0 || e.ProcessID != _target) return;
                int id = (int)e.ID;
                ulong chain = 0;
                bool dxgi = e.ProviderGuid == Dxgi && (id == DxgiPresent || id == DxgiPresentOverlay);
                if (dxgi) { if (!FpsRules.DxgiFrame(e.EventData(), e.PointerSize, out chain)) return; }
                else if (e.ProviderGuid != DxgKrnl || id != KernelPresent) return;
                // The same clock as Stopwatch, so Now can compare; the suggested relative time starts at the trace's own start.
#pragma warning disable CS0618
                _frames.Add(e.TimeStampQPC * 1000.0 / Stopwatch.Frequency, chain, dxgi);
#pragma warning restore CS0618
            }
            catch { }
        }

        // The game's frame rate over the last second and its 1% low over the last 30 s.
        public static FpsReading Now()
        {
            // The trace may be starting or closing on another thread; the caller is the UI thread and must not wait for that.
            if (!Monitor.TryEnter(Gate)) return new FpsReading();
            try
            {
                if (_session == null) return new FpsReading();
                int t = FpsRules.Target(_games, ForegroundPid(), _target);
                if (t != _target) { _frames = new FrameTimes(); _target = t; }
                long now = Stopwatch.GetTimestamp();
                // Windows hands events over in blocks, about once a second without this.
                if ((now - _flushed) * 1000.0 / Stopwatch.Frequency >= 250) { _flushed = now; try { _session.Flush(); } catch { } }
                return _frames.Read(now * 1000.0 / Stopwatch.Frequency);
            }
            finally { Monitor.Exit(Gate); }
        }

        // Whether the measured game is the window in front.
        public static bool GameInFront { get { int t = _target; return t != 0 && ForegroundPid() == t; } }

        public static void Stop() { lock (Gate) StopLocked(); }
    }
}
