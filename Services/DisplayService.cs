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
            bool ok = ChangeDisplaySettingsExW(null, ref cur, IntPtr.Zero, CDS_UPDATEREGISTRY, IntPtr.Zero) == 0;
            if (!ok) why = "rejected by Windows";
            return ok;
        }

        // The situation (reason and target) whose rate was set or tried, and how often. A situation is acted on once: a rate
        // changed later by a game, the NVIDIA or AMD software or the user is left alone until the situation changes (game
        // start or end, battery, charger) or Reset (wake, settings, dry run). So RogControl never changes the display mode again
        // and again while a game runs, which would flicker the screen and could make the game re-create its swap chain.
        string _doneKey, _tryKey;
        int _tries;
        const int MaxTries = 3;

        public void Reset() { _lastTry = DateTime.MinValue; _dryLogged = -1; _modesAt = DateTime.MinValue; _doneKey = null; _tryKey = null; _tries = 0; }

        public void Tick(AppSettings s, bool onBattery, bool lowCharger, bool gaming, bool dry)
        {
            if (!ReadModes() || CurrentHz <= 0) { Status = "refresh rate not readable"; return; }
            int want;
            string why;
            if (lowCharger) { want = s.HzLowCharger; why = "low-wattage charger"; }
            else if (gaming) { want = s.HzGaming; why = "gaming"; }
            else if (onBattery) { want = s.HzOnBattery; why = "on battery"; }
            else { want = s.HzNormal; why = "normal use"; }
            int target = Resolve(want);
            string key = why + "|" + target;
            Status = CurrentHz + " Hz (target " + target + " Hz: " + why + "; available " + string.Join("/", Rates) + ")";
            if (key != _tryKey) { _tryKey = key; _tries = 0; }
            if (CurrentHz == target) { _dryLogged = -1; _doneKey = key; _tries = 0; return; }
            if (key == _doneKey)
            {
                Status += " - set or tried once for this situation, then left as it is (a game, the graphics software or you changed it)";
                return;
            }
            if (dry)
            {
                if (_dryLogged != target) { Log.Info("[DRYRUN] Would set refresh rate " + CurrentHz + " -> " + target + " Hz (" + why + ")"); _dryLogged = target; }
                return;
            }
            if ((DateTime.Now - _lastTry).TotalSeconds < 20) return;
            // A mode change now would flicker a full-screen game or a presentation: wait, without counting it as a try.
            string busy = FullScreenBusy();
            if (busy != null) { Status += " - waiting: " + busy; return; }
            _lastTry = DateTime.Now;
            string fail;
            bool ok = Set(target, out fail);
            _tries++;
            Log.Info("Refresh rate " + CurrentHz + " -> " + target + " Hz (" + why + "): " + (ok ? "OK" : fail));
            // While a game runs only one try: a refused change is not repeated during the game.
            if (ok || gaming || _tries >= MaxTries)
            {
                _doneKey = key;
                _tries = 0;
                if (!ok) Log.Info("Refresh rate left at " + CurrentHz + " Hz until the situation changes (" + why + ")");
            }
        }

        public void RestoreMax(bool dry)
        {
            if (dry || !ReadModes() || Rates.Count == 0) return;
            int max = Rates.Max();
            string why;
            if (CurrentHz < max && !Set(max, out why)) Log.Info("Refresh rate not set to the maximum: " + why);
        }
    }
}
