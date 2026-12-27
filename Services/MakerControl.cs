using System;
using System.Linq;
using RogControl.Models;

namespace RogControl.Services
{
    // Decides what is sent to a laptop of another maker (MakerLaptop.cs) and when. Reading always works. Sending needs the
    // owner's tick (AppSettings.MakerControl, off by default, never from a profile) and dry run off, because no model has been
    // confirmed yet. What was sent is taken back when the tick or the setting goes off, in dry run and when RogControl ends;
    // only the battery limit stays, like the one of ASUS laptops.
    public sealed class MakerControl
    {
        readonly object _gate = new object();
        readonly Func<DateTime> _now;

        // Null: an ASUS laptop, a maker RogControl does not know, or a model without the maker's interface.
        public MakerLaptop Laptop { get { return _laptop; } private set { _laptop = value; } }
        volatile MakerLaptop _laptop;
        // The maker is known, but some call failed the last time RogControl looked; looking again may find more.
        public bool Incomplete { get; private set; }
        // What the card says about the end: the earlier mode comes back, or Balanced is set because the earlier one is not known.
        public bool EarlierComesBack { get; private set; }
        public MakerFans Fans = new MakerFans();
        // What the last command came to, for the card. English; the card translates it.
        public string ModeStatus = "", FanStatus = "", BatteryStatus = "";
        public bool FullFansOn { get; private set; }

        // A refused command is not sent again before this time: the firmware should not be asked every few seconds.
        const int RetryMinutes = 5;
        const int None = -1;
        int _sentMode = None, _firstMode = None, _dryMode = None, _dryLimit = None, _sentLimit = None;
        // What the laptop said right after the last mode was sent, -1 = it does not say.
        int _afterMode = None;
        bool _modeTouched, _fansAgain, _keepStatus;
        DateTime _modeAt, _modeRetry, _undoRetry, _fansAt, _limitRetry;

        public MakerControl() : this(() => DateTime.UtcNow) { }
        public MakerControl(Func<DateTime> now) { _now = now; }

        // Looks for the maker's interface. Only reads. Asked again by 'Check again' and once after a start with failed
        // calls: a new look replaces the old one, but not while something RogControl sent still has to be taken back.
        public void Open(PcIds pc, IMakerFirmware fw)
        {
            lock (_gate)
            {
                if (_modeTouched || FullFansOn) return;
                var l = MakerLaptop.Detect(pc, fw);
                if (l == null) return;
                bool found = l.Open();
                Incomplete = fw.Failed.Length > 0;
                if (Incomplete) Log.Warn(l.Brand + " laptop (" + pc.Model + "): some calls failed, so parts of it may be missing here: " + fw.Failed + ". 'Check again' in Settings, App repeats this.");
                if (!found || Incomplete && Laptop != null && Parts(l) < Parts(Laptop)) return;
                EarlierComesBack = l.HasModes && l.CanRestore(l.ReadMode());
                Laptop = l;
                var msi = l as MakerMsi;
                Log.Info(l.Brand + " laptop (" + pc.Model + (msi != null ? ", embedded controller " + msi.Version : pc.Board.Length > 0 ? ", board " + pc.Board : "") + "): fan speeds " + Yes(l.HasFans)
                    + ", power modes " + Yes(l.HasModes) + ", full fan speed " + Yes(l.HasFullFans) + ", battery limit " + Yes(l.BatteryLimits.Length > 0));
            }
        }

        static int Parts(MakerLaptop l) { return (l.HasFans ? 1 : 0) + (l.HasModes ? 1 : 0) + (l.HasFullFans ? 1 : 0) + (l.BatteryLimits.Length > 0 ? 1 : 0); }

        static string Yes(bool v) { return v ? "yes" : "no"; }

        public void Read()
        {
            lock (_gate) if (Laptop != null && Laptop.HasFans) Fans = Laptop.ReadFans();
        }

        // The laptop's own power mode now, null when it is none of the three or not reported. Only reads.
        public MakerMode? ModeNow()
        {
            lock (_gate)
            {
                if (Laptop == null || !Laptop.HasModes) return null;
                int now = Laptop.ReadMode();
                if (!_modeTouched) EarlierComesBack = Laptop.CanRestore(now);
                if (now < 0) return null;
                foreach (var m in new[] { MakerMode.Quiet, MakerMode.Balanced, MakerMode.Turbo }) if (Laptop.ModeFor(m) == now) return m;
                return null;
            }
        }

        // The battery limit in use in percent, 100 = none, -1 = not reported. Only reads.
        public int BatteryLimitNow() { lock (_gate) return Laptop == null || Laptop.BatteryLimits.Length == 0 ? -1 : Laptop.ReadBatteryLimit(); }

        // After sleep or a changed dry run: send everything once more.
        public void Again() { lock (_gate) { _sentMode = _dryMode = _sentLimit = _dryLimit = None; _modeRetry = _undoRetry = _limitRetry = DateTime.MinValue; _fansAgain = FullFansOn; } }

        // want: the power mode RogControl is in, null while that is being decided. managed: RogControl sets power modes at all.
        public void Tick(MakerMode? want, bool managed, bool onAc, AppSettings s, bool dry)
        {
            lock (_gate)
            {
                if (Laptop == null) return;
                bool follow = s.MakerControl && s.MakerModeFollow && managed && Laptop.HasModes;
                if ((!follow || dry) && _now() >= _undoRetry) UndoMode();
                if (!follow) _dryMode = None;
                if (!s.MakerControl || dry) UndoFans();
                if (follow && want.HasValue) Mode(want.Value, onAc, dry);
                if (FullFansOn && (_fansAgain || Laptop.FullFansAgainSeconds > 0 && (_now() - _fansAt).TotalSeconds >= Laptop.FullFansAgainSeconds))
                {
                    _fansAgain = false;
                    _fansAt = _now();
                    if (!Laptop.WriteFullFans(true)) Log.Warn(Laptop.Brand + ": full fan speed could not be sent again; the laptop goes back to its own fan control");
                }
                if (s.MakerControl && s.MakerBatteryLimit > 0) Limit(s.MakerBatteryLimit, dry);
                else { _sentLimit = _dryLimit = None; BatteryStatus = ""; }
            }
        }

        // Makers do not allow their fastest mode on battery, or the laptop leaves it by itself: Balanced is used there.
        public static MakerMode Allowed(MakerMode want, bool onAc) { return want == MakerMode.Turbo && !onAc ? MakerMode.Balanced : want; }

        void Mode(MakerMode want, bool onAc, bool dry)
        {
            want = Allowed(want, onAc);
            _keepStatus = false;
            int mode = Laptop.ModeFor(want);
            if (mode < 0) return;
            string name = want == MakerMode.Quiet ? "quiet" : want == MakerMode.Turbo ? "performance" : "balanced";
            if (dry)
            {
                if (_dryMode != mode) Log.Info("[DRYRUN] Would set the " + Laptop.Brand + " power mode to " + name);
                _dryMode = mode;
                ModeStatus = "Dry run is on, so nothing was changed.";
                return;
            }
            int again = Laptop.ModeAgainSeconds(mode);
            // Sent only when RogControl changes its mode, so a mode picked with the laptop's own key stays until then.
            bool repeat = again > 0 && (_now() - _modeAt).TotalSeconds >= again;
            if (_sentMode == mode && !repeat) return;
            if (_sentMode != mode && _now() < _modeRetry) return;
            if (!_modeTouched) { _firstMode = Laptop.ReadMode(); _modeTouched = true; EarlierComesBack = Laptop.CanRestore(_firstMode); }
            bool ok = Laptop.WriteMode(mode);
            _afterMode = Laptop.ReadMode();
            _modeAt = _now();
            if (_sentMode != mode) Log.Info(Laptop.Brand + " power mode " + name + (ok ? " set" : " was not accepted by the laptop"));
            _sentMode = ok ? mode : None;
            if (!ok) _modeRetry = _now().AddMinutes(RetryMinutes);
            ModeStatus = !ok ? "The laptop did not accept the power mode." : "";
        }

        // False when the laptop refused its own mode back.
        bool UndoMode()
        {
            _sentMode = None;
            _modeRetry = DateTime.MinValue;
            if (!_modeTouched)
            {
                if (!_keepStatus) ModeStatus = "";
                return true;
            }
            ModeStatus = "";
            _undoRetry = DateTime.MinValue;
            // Changed since with the laptop's key or the maker's own app: that choice stays.
            int now = Laptop.ReadMode();
            if (now >= 0 && _afterMode >= 0 && now != _afterMode)
            {
                _modeTouched = false;
                Log.Info(Laptop.Brand + " power mode was changed outside RogControl since, so it stays as it is");
                return true;
            }
            // Back to exactly the mode found first if the laptop takes it, otherwise Balanced.
            bool known = Laptop.CanRestore(_firstMode);
            int balanced = Laptop.ModeFor(MakerMode.Balanced), mode = known ? _firstMode : balanced;
            bool ok = Laptop.WriteMode(mode) || Laptop.ReadMode() == mode;
            Log.Info(Laptop.Brand + " power mode put back to " + (known ? "the one before (" + _firstMode + ")" : "balanced") + (ok ? "" : ": not accepted by the laptop"));
            _modeTouched = !ok;
            if (ok) return true;
            _keepStatus = true;
            // Some modes are refused on battery, for example.
            if (known && mode != balanced && (Laptop.WriteMode(balanced) || Laptop.ReadMode() == balanced))
            {
                _modeTouched = false;
                Log.Info(Laptop.Brand + " power mode set to balanced instead");
                ModeStatus = "The laptop did not take its earlier mode back, so its balanced mode is set.";
                return false;
            }
            // Still RogControl's mode, so a later tick, the button or the exit tries again.
            _undoRetry = _now().AddMinutes(RetryMinutes);
            ModeStatus = "The laptop did not take its own power mode back yet. RogControl tries again; restarting the laptop also helps.";
            return false;
        }

        // The button 'Fans at full speed'. Not a saved setting, so it never comes on by itself.
        public bool SetFullFans(bool on, AppSettings s, bool dry)
        {
            lock (_gate)
            {
                if (Laptop == null || !Laptop.HasFullFans) return false;
                if (!on) { UndoFans(); return !FullFansOn; }
                if (!s.MakerControl) return false;
                if (dry)
                {
                    Log.Info("[DRYRUN] Would set the fans of the " + Laptop.Brand + " laptop to full speed");
                    FanStatus = "Dry run is on, so nothing was changed.";
                    return false;
                }
                // Even a refused call may have reached one fan, so it is taken back too.
                FullFansOn = true;
                bool ok = Laptop.WriteFullFans(true);
                _fansAt = _now();
                Log.Info(Laptop.Brand + " fans at full speed: " + (ok ? "sent" : "not accepted by the laptop"));
                if (!ok) UndoFans();
                FanStatus = ok ? "" : "The laptop did not accept full fan speed.";
                return ok;
            }
        }

        void UndoFans()
        {
            if (!FullFansOn) return;
            bool ok = Laptop.WriteFullFans(false);
            Log.Info(Laptop.Brand + " fans back to the laptop's own control: " + (ok ? "sent" : "not accepted by the laptop"));
            // Not accepted: still counts as on, so the next tick or the button tries again.
            FullFansOn = !ok;
            FanStatus = ok ? "" : "The laptop did not take the fans back yet. RogControl tries again; restarting the laptop also helps.";
        }

        void Limit(int percent, bool dry)
        {
            if (!Laptop.BatteryLimits.Contains(percent)) return;
            if (dry)
            {
                if (_dryLimit != percent) Log.Info("[DRYRUN] Would set the battery limit of the " + Laptop.Brand + " laptop to " + percent + "%");
                _dryLimit = percent;
                BatteryStatus = "Dry run is on, so nothing was changed.";
                return;
            }
            if (_sentLimit == percent || _now() < _limitRetry) return;
            bool ok = Laptop.ReadBatteryLimit() == percent || Laptop.WriteBatteryLimit(percent);
            Log.Info(Laptop.Brand + " battery limit " + percent + "%: " + (ok ? "in use" : "not accepted by the laptop"));
            if (ok) _sentLimit = percent; else _limitRetry = _now().AddMinutes(RetryMinutes);
            BatteryStatus = ok ? "" : "The laptop did not accept the battery limit.";
        }

        // When RogControl ends or gives control back: undoing its own changes is allowed in dry run too.
        public bool Undo()
        {
            lock (_gate)
            {
                if (Laptop == null) return true;
                bool mode = UndoMode();
                UndoFans();
                return mode && !FullFansOn;
            }
        }

        // 'Hand control back to Windows': also no battery limit any more.
        public bool NoBatteryLimit()
        {
            lock (_gate)
            {
                if (Laptop == null || Laptop.BatteryLimits.Length == 0) return true;
                _sentLimit = None;
                return Laptop.ReadBatteryLimit() == 100 || Laptop.WriteBatteryLimit(100);
            }
        }
    }
}
