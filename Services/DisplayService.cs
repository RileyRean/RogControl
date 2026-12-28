using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using RogControl.Models;

namespace RogControl.Services
{
    // Switches the refresh rate of the primary display with the standard Windows display API.
    public class DisplayService
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
            public uint dmFields;
            public int dmPositionX, dmPositionY;
            public uint dmDisplayOrientation, dmDisplayFixedOutput;
            public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public ushort dmLogPixels;
            public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency, dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplaySettingsW(string dev, int mode, ref DEVMODE dm);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int ChangeDisplaySettingsExW(string dev, ref DEVMODE dm, IntPtr hwnd, uint flags, IntPtr lp);

        // Shell's view of the user (shell32 SHQueryUserNotificationState): busy full screen, Direct3D full screen or presenting.
        [DllImport("shell32.dll")]
        static extern int SHQueryUserNotificationState(out int state);
        const int QUNS_BUSY = 2, QUNS_RUNNING_D3D_FULL_SCREEN = 3, QUNS_PRESENTATION_MODE = 4;

        // Why a mode change would disturb the user now (a full-screen program or a presentation), or null.
        internal static string FullScreenBusy()
        {
            int st;
            try { if (SHQueryUserNotificationState(out st) != 0) return null; }
            catch (Exception) { return null; }
            switch (st)
            {
                case QUNS_RUNNING_D3D_FULL_SCREEN: return "a Direct3D full-screen program is running";
                case QUNS_BUSY: return "a full-screen program is running";
                case QUNS_PRESENTATION_MODE: return "presentation mode is on";
                default: return null;
            }
        }

        const int ENUM_CURRENT = -1;
        const uint CDS_UPDATEREGISTRY = 1;
        const uint DM_FIELDS = 0x400000 | 0x80000 | 0x100000 | 0x40000;

        public int CurrentHz = -1;
        public List<int> Rates = new List<int>();
        public string Status = "not checked";
        DateTime _lastTry = DateTime.MinValue;
        int _dryLogged = -1;
        DateTime _modesAt = DateTime.MinValue;
        uint _w, _h, _bpp;

        // The rate from before RogControl's first change (or the one chosen by the user since) and the one it set last,
        // 0 = nothing to put back. On disk, so a crash does not turn a lowered rate into 'the rate from before'.
        readonly object _backGate = new object();
        int _before, _set, _backTries;
        bool _backRead;
        static string BackPath { get { return System.IO.Path.Combine(Log.Dir, "display-original.txt"); } }

        void ReadBack()
        {
            if (_backRead) return;
            _backRead = true;
            try
            {
                if (!System.IO.File.Exists(BackPath)) return;
                var p = System.IO.File.ReadAllText(BackPath).Split(' ');
                int b, n;
                if (p.Length == 2 && int.TryParse(p[0], out b) && int.TryParse(p[1], out n)) { _before = b; _set = n; }
            }
            catch (Exception ex) { Log.Warn("The refresh rate from before RogControl's change is not readable: " + ex.Message); }
        }

        void Remember(int before, int set)
        {
            // Back at the first rate: nothing is owed any more.
            if (before == set) before = set = 0;
            if (before == _before && set == _set) return;
            _before = before; _set = set;
            try
            {
                if (before > 0) ConfigService.WriteAtomic(BackPath, before + " " + set);
                else System.IO.File.Delete(BackPath);
            }
            catch (Exception ex) { Log.Warn("The refresh rate from before RogControl's change was not saved: " + ex.Message); }
        }

        // Puts back the rate from before RogControl's first change, once; also in dry run, because it undoes its own change. A rate
        // chosen by somebody else since then stays. now: at exit and for 'Hand control back', otherwise it waits for a full-screen
        // program to end. False while the rate is still owed.
        public bool PutBack(bool now, string because)
        {
            lock (_backGate)
            {
                ReadBack();
                if (_before <= 0) return true;
                if (!now && (_backTries >= MaxTries || (DateTime.Now - _lastTry).TotalSeconds < 20 || FullScreenBusy() != null)) return false;
                if (!ReadModes(true)) return false;
                int hz = PowerRules.RateBack(_before, _set, CurrentHz, Rates), was = CurrentHz;
                string why;
                if (hz > 0)
                {
                    _lastTry = DateTime.Now;
                    _backTries++;
                    if (!Set(hz, out why)) { Log.Warn("Refresh rate not put back to " + hz + " Hz (" + because + "): " + why); return false; }
                    Log.Info("Refresh rate " + was + " -> " + hz + " Hz by RogControl (back to the rate from before its first change; " + because + "): OK");
                }
                Remember(0, 0);
                return true;
            }
        }

        // What the log says about each change, by RogControl and by others (RateLog).
        readonly RateLog _log = new RateLog();
        volatile string _context;
        string _situation, _situationBefore, _because;

        // Logs a change of the main screen that RogControl did not make. reported: Windows said that the screens changed; then a
        // change that leaves the rate alone is logged too, because it can blink the screen as well. Also in dry run and with the
        // refresh rate row off. context: what runs now; null keeps the last one.
        public void Watch(bool reported, string context = null)
        {
            if (context != null) _context = context;
            var cur = New();
            if (!EnumDisplaySettingsW(null, ENUM_CURRENT, ref cur)) return;
            string line = _log.Seen((int)cur.dmDisplayFrequency, (int)cur.dmPelsWidth, (int)cur.dmPelsHeight, reported, _context, DateTime.UtcNow);
            if (line != null) Log.Info(line);
        }

        static DEVMODE New()
        {
            var d = new DEVMODE();
            d.dmSize = (ushort)Marshal.SizeOf(typeof(DEVMODE));
            return d;
        }

        // Reads the current rate on every call. The list of supported rates (about 2000 API calls) is only
        // rebuilt when the resolution changes, after two minutes, or when the caller asks for it (fresh: another screen may have
        // the same resolution but other rates). The tick, the Automation page and the hardware check call it on different threads.
        readonly object _modesGate = new object();
        public bool ReadModes(bool fresh = false)
        {
            lock (_modesGate) return ReadModesLocked(fresh);
        }

        bool ReadModesLocked(bool fresh)
        {
            var cur = New();
            if (!EnumDisplaySettingsW(null, ENUM_CURRENT, ref cur)) { CurrentHz = -1; return false; }
            CurrentHz = (int)cur.dmDisplayFrequency;
            bool same = !fresh && Rates.Count > 0 && cur.dmPelsWidth == _w && cur.dmPelsHeight == _h && cur.dmBitsPerPel == _bpp && (DateTime.Now - _modesAt).TotalSeconds < 120;
            if (same) return true;
            var set = new SortedSet<int>();
            for (int i = 0; i < 2000; i++)
            {
                var m = New();
                if (!EnumDisplaySettingsW(null, i, ref m)) break;
                if (m.dmPelsWidth == cur.dmPelsWidth && m.dmPelsHeight == cur.dmPelsHeight && m.dmBitsPerPel == cur.dmBitsPerPel && m.dmDisplayFrequency > 1)
                    set.Add((int)m.dmDisplayFrequency);
            }
            if (set.Count == 0 && CurrentHz > 1) set.Add(CurrentHz);
            Rates = set.ToList();
            _w = cur.dmPelsWidth; _h = cur.dmPelsHeight; _bpp = cur.dmBitsPerPel;
            _modesAt = DateTime.Now;
            return true;
        }

        // 0 (or less) = the screen's maximum; otherwise the highest supported rate that is not above the request.
        public int Resolve(int wantHz)
        {
            return SupportRules.Resolve(Rates, CurrentHz, wantHz);
        }

        const int ENUM_REGISTRY = -2;

        // Changes only the refresh rate of the desktop mode. Refused (false, why set) while the current resolution differs from
        // the saved desktop mode: then a game runs in exclusive full screen with its own mode, and CDS_UPDATEREGISTRY would save
        // the game's resolution as the desktop mode and pull the game out of full screen.
        bool Set(int hz, out string why)
        {
            why = null;
            var cur = New();
            if (!EnumDisplaySettingsW(null, ENUM_CURRENT, ref cur)) { why = "current mode not readable"; return false; }
            var reg = New();
            if (EnumDisplaySettingsW(null, ENUM_REGISTRY, ref reg) && reg.dmPelsWidth > 0
                && (reg.dmPelsWidth != cur.dmPelsWidth || reg.dmPelsHeight != cur.dmPelsHeight))
            {
                why = "a full-screen program uses " + cur.dmPelsWidth + "x" + cur.dmPelsHeight + " instead of the desktop's " + reg.dmPelsWidth + "x" + reg.dmPelsHeight;
                return false;
            }
            cur.dmDisplayFrequency = (uint)hz;
            cur.dmFields = DM_FIELDS;
            _log.Expect(hz, DateTime.UtcNow);
            bool ok = ChangeDisplaySettingsExW(null, ref cur, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero) == 0;
            if (!ok) { _log.Refused(); why = "rejected by Windows"; }
            return ok;
        }

        // The situation (reason and target) whose rate was set or tried, and how often. A situation is acted on once: a rate
        // changed later by a game, the NVIDIA or AMD software or the user is left alone until the situation changes (game
        // start or end, battery, charger) or Reset (wake, settings, dry run). So RogControl never changes the display mode again
        // and again while a game runs, which would flicker the screen and could make the game re-create its swap chain.
        // Short situations are waited out (RateHold).
        string _doneKey, _tryKey;
        readonly RateHold _hold = new RateHold();
        int _tries;
        const int MaxTries = 3;

        // because: for the log, what made RogControl look again.
        public void Reset(string because) { _because = because; _lastTry = DateTime.MinValue; _dryLogged = -1; _modesAt = DateTime.MinValue; _doneKey = null; _tryKey = null; _tries = 0; _backTries = 0; _hold.Reset(); }

        public void Tick(AppSettings s, bool onBattery, bool lowCharger, string lowReason, bool gaming, string game, bool dry)
        {
            string situation = RateLog.Situation(lowCharger, lowReason, gaming, game, onBattery);
            if (!ReadModes() || CurrentHz <= 0) { Status = "refresh rate not readable"; return; }
            int want;
            string why;
            if (lowCharger) { want = s.HzLowCharger; why = "low-wattage charger"; }
            else if (gaming) { want = s.HzGaming; why = "gaming"; }
            else if (onBattery) { want = s.HzOnBattery; why = "on battery"; }
            else { want = s.HzNormal; why = "normal use"; }
            int target = Resolve(want);
            if (situation != _situation) { _situationBefore = _situation; _situation = situation; }
            string reason = RateLog.Reason(situation, _situationBefore, _because);
            // One key for the whole game: Alt+Tab can change the resolution, and with it the rates on offer and the target.
            string key = gaming && !lowCharger ? why : why + "|" + target;
            bool ready = _hold.Ready(why, gaming && !lowCharger, DateTime.UtcNow);
            Status = CurrentHz + " Hz (target " + target + " Hz: " + why + "; available " + string.Join("/", Rates) + ")";
            if (key != _tryKey) { _tryKey = key; _tries = 0; }
            if (CurrentHz == target) { _dryLogged = -1; _doneKey = key; _tries = 0; _because = null; return; }
            if (key == _doneKey)
            {
                Status += " - set or tried once for this situation, then left as it is (a game, the graphics software or you changed it)";
                return;
            }
            if (!ready) { Status += " - waiting: changes only when this lasts " + RateHold.HoldSeconds + " s"; return; }
            if (dry)
            {
                if (_dryLogged != target) { Log.Info("[DRYRUN] Would set refresh rate " + CurrentHz + " -> " + target + " Hz (" + reason + ")"); _dryLogged = target; }
                return;
            }
            if ((DateTime.Now - _lastTry).TotalSeconds < 20) return;
            // A mode change now would flicker a full-screen game or a presentation: wait, without counting it as a try.
            string busy = FullScreenBusy();
            if (busy != null)
            {
                Status += " - waiting: " + busy;
                if (gaming && !lowCharger && _hold.TooLateForGame(DateTime.UtcNow))
                {
                    _doneKey = key;
                    Log.Info("Refresh rate left at " + CurrentHz + " Hz for this game: it was full screen since its start, and a change after Alt+Tab would blink the screen");
                }
                return;
            }
            _lastTry = DateTime.Now;
            string fail;
            bool ok;
            lock (_backGate)
            {
                ReadBack();
                int before = _before, set = _set;
                Remember(PowerRules.RateBefore(before, set, CurrentHz), target);
                ok = Set(target, out fail);
                if (!ok) Remember(before, set);
            }
            _tries++;
            Log.Info("Refresh rate " + CurrentHz + " -> " + target + " Hz by RogControl (" + reason + "): " + (ok ? "OK" : "not changed, " + fail));
            // While a game runs only one try: a refused change is not repeated during the game.
            if (ok || gaming || _tries >= MaxTries)
            {
                _doneKey = key;
                _tries = 0;
                _because = null;
                if (!ok) Log.Info("Refresh rate left at " + CurrentHz + " Hz until the situation changes (" + situation + ")");
            }
        }
    }
}
