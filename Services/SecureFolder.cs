using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace RogControl.Services
{
    // RogControl runs elevated, so the files it trusts (settings, self-test gates, crash markers, test state) live in
    // %ProgramData%\RogControl, where only Administrators and SYSTEM have access: a program without elevation can neither
    // change them nor redirect the app's writes there with links. Versions before 22 used %APPDATA%\RogControl, which the
    // user can write; its files are copied over once (Migrate). The starter (Launcher/Program.cs) uses the same folder.
    public static class SecureFolder
    {
        public static readonly SecurityIdentifier Admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        public static readonly SecurityIdentifier SystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        public const string MovedNote = "moved-to-ProgramData.txt";

        static readonly object Gate = new object();
        static string _data;
        static List<(bool warn, string text)> _notes = new List<(bool, string)>();

        public static string ProgramData { get { return Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData); } }
        public static string OldDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RogControl"); } }
        // Why the normal data folder was not used; null when it was.
        public static string Problem { get; private set; }

        // The data folder (Log.Dir). Created, checked and migrated on first use.
        public static string Data
        {
            get
            {
                string d = _data;
                if (d != null) return d;
                lock (Gate) { if (_data == null) _data = Prepare(); }
                Flush();
                return _data;
            }
        }

        // Full control for Administrators and SYSTEM only, inherited by everything inside, nothing inherited from the parent.
        public static DirectorySecurity AdminOnly(bool owner)
        {
            var ds = new DirectorySecurity();
            ds.SetAccessRuleProtection(true, false);
            foreach (var sid in new[] { Admins, SystemSid })
                ds.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            if (owner) ds.SetOwner(Admins);
            return ds;
        }

        // For program folders: Administrators and SYSTEM full control, Users read and execute, owner Administrators.
        public static DirectorySecurity ProgramAcl()
        {
            var ds = AdminOnly(true);
            ds.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            return ds;
        }

        // Creates a folder under %ProgramData% admin-only, or checks an existing one: every folder from ProgramData down must be a
        // real folder (no link) owned by Administrators or SYSTEM (a folder a user made in ProgramData is owned by that user and
        // is refused). Then sets the admin-only access on it again. Throws with a readable message when it is refused.
        public static void Secure(string path)
        {
            string root = ProgramData.TrimEnd(Path.DirectorySeparatorChar);
            string full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException(full + " is not in " + root + ".");
            if ((new DirectoryInfo(root).Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(root + " is a link, not a folder.");
            string cur = root;
            foreach (var part in full.Substring(root.Length + 1).Split(Path.DirectorySeparatorChar))
            {
                cur = Path.Combine(cur, part);
                var di = new DirectoryInfo(cur);
                if (!di.Exists)
                {
                    if (File.Exists(cur)) throw new IOException(cur + " is a file, not a folder.");
                    di.Create(AdminOnly(true));
                    di.Refresh();
                }
                if ((di.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException(cur + " is a link, not a folder.");
                var o = di.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
                if (o == null || (!o.Equals(Admins) && !o.Equals(SystemSid))) throw new IOException(cur + " is not owned by Administrators.");
            }
            new DirectoryInfo(full).SetAccessControl(AdminOnly(false));
        }

        static readonly SecurityIdentifier Users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);

        // Lets Users list the data folder itself (this folder only, nothing inherited), so Explorer and Excel, which run
        // without elevation, can open the shared folders and files below. Settings, gates and markers stay admin-only.
        static void AllowList(string dir)
        {
            try
            {
                var di = new DirectoryInfo(dir);
                var ds = di.GetAccessControl(AccessControlSections.Access);
                ds.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
                di.SetAccessControl(ds);
            }
            catch (Exception ex) { Note(false, "Data folder: listing for users not allowed: " + ex.Message); }
        }

        // A subfolder Users may read but not change (recordings): checked and created like the data folder, then read access
        // for Users on it and everything inside.
        public static string ReadableFolder(string path)
        {
            Secure(path);
            var di = new DirectoryInfo(path);
            var ds = di.GetAccessControl(AccessControlSections.Access);
            ds.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(ds);
            return path;
        }

        // Read access for Users on one file in the data folder (the log), never write.
        public static void ReadableFile(string file)
        {
            try
            {
                var fi = new FileInfo(file);
                if (!fi.Exists || (fi.Attributes & FileAttributes.ReparsePoint) != 0) return;
                var fs = fi.GetAccessControl(AccessControlSections.Access);
                fs.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.Read, AccessControlType.Allow));
                fi.SetAccessControl(fs);
            }
            catch { }
        }

        static void Note(bool warn, string text) { _notes.Add((warn, text)); }

        // Log lines from Prepare, written once the folder is known (Log needs it).
        static void Flush()
        {
            List<(bool warn, string text)> n;
            lock (Gate)
            {
                if (_notes.Count == 0) return;
                n = _notes;
                _notes = new List<(bool, string)>();
            }
            foreach (var m in n) { if (m.warn) Log.Warn(m.text); else Log.Info(m.text); }
        }

        static string Prepare()
        {
            string dir = Path.Combine(ProgramData, "RogControl");
            try { Secure(dir); }
            catch (Exception first)
            {
                // A folder made by someone else, or a link, is never used: rename it (the link itself, not its target) and start fresh.
                string aside = dir + ".untrusted-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                try
                {
                    Directory.Move(dir, aside);
                    Secure(dir);
                    Problem = first.Message + " It was renamed to " + Path.GetFileName(aside) + " and not used.";
                    Note(true, "Data folder: " + Problem);
                }
                catch (Exception second)
                {
                    // Last resort: a new admin-only folder for this session, so nothing untrusted is read.
                    string alt = dir + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    try
                    {
                        Secure(alt);
                        Problem = first.Message + " It could not be renamed (" + second.Message + "); this session uses " + alt + ".";
                        Note(true, "Data folder: " + Problem);
                        return alt;
                    }
                    catch (Exception third)
                    {
                        // Only possible without administrator rights, and then nothing here runs elevated.
                        Problem = first.Message + " " + third.Message;
                        Note(true, "Data folder not secured: " + Problem);
                        return dir;
                    }
                }
            }
            AllowList(dir);
            Migrate(dir);
            return dir;
        }

        // Once: the new folder has no settings.json yet and %APPDATA%\RogControl exists without the moved note. Only settings.json
        // and profiles\*.json are copied (links are skipped, never followed, existing files kept): the old folder is writable by
        // the user, so gates, crash markers, test state and every other file there are never carried into the trusted folder,
        // and the copied files are cleaned (Sanitize) so they cannot switch off safety switches or set programs, paths, devices
        // or update sources. The old folder stays as it was, plus a note.
        static void Migrate(string dir)
        {
            string old = OldDir;
            try
            {
                if (File.Exists(Path.Combine(dir, "settings.json")) || !Directory.Exists(old)) return;
                string note = Path.Combine(old, MovedNote);
                if (File.Exists(note)) return;
                if (LinkOnPath(old)) { Note(true, "Old data folder " + old + " is or lies in a link; nothing was copied from it."); return; }
                int n = 0;
                string settings = Path.Combine(dir, "settings.json");
                if (CopyClean(Path.Combine(old, "settings.json"), settings, false)) n++;
                var oldProfiles = new DirectoryInfo(Path.Combine(old, "profiles"));
                if (oldProfiles.Exists && (oldProfiles.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    string newProfiles = Path.Combine(dir, "profiles");
                    foreach (var fi in oldProfiles.EnumerateFiles("*.json"))
                    {
                        if (!fi.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                        Directory.CreateDirectory(newProfiles);
                        string to = Path.Combine(newProfiles, fi.Name);
                        if (CopyClean(fi.FullName, to, true)) n++;
                    }
                }
                Note(false, "Data folder moved to " + dir + " (only Administrators and SYSTEM have access): " + n + " files (settings.json, profiles) copied from " + old + "; other files there were not copied.");
                // The old folder is writable by the user: create the note only as a new file, never through an existing file or link.
                if (LinkOnPath(old)) return;
                using (var f = new FileStream(note, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var w = new StreamWriter(f))
                    w.Write("RogControl keeps its settings, profiles, recordings and logs in " + dir + " since version 22." + Environment.NewLine
                        + "settings.json and the profiles were copied there once (safety switches, update, program and device settings set back to their defaults) and the files in this folder are no longer used. You can delete this folder." + Environment.NewLine);
            }
            catch (Exception ex) { Note(true, "Old data from " + old + " not (fully) copied: " + ex.Message); }
        }

        // Settings that a user-writable settings file or profile must never bring into the trusted folder: safety switches,
        // update source and installation, programs and paths the elevated app runs, and the firmware device for the charge
        // limit. They are set back to the defaults of Models/AppSettings.cs.
        static readonly string[] ResetOnMigrate =
        {
            "DryRun", "UvAck", "UvExtendedRange", "UvApplyOnStart", "UvCrashGuard", "GpuCurveAck", "GpuCurveEnabled", "GpuClockAck", "GpuPowerAck", "MakerControl", "ChargeBypassTest", "StartWithWindows",
            "UpdateMode", "UpdateAutoInstall", "UpdateRepo", "UpdateToken", "PrereqAutoUpdate",
            "YCruncherExe", "CpuTuneLoad", "AsusBatteryLimitDeviceId"
        };

        // Copies to a temporary name, cleans it and only then gives it its real name, so a crash in between never leaves an
        // unchecked settings.json or profile in the trusted folder. True when the file arrived.
        static bool CopyClean(string from, string to, bool profile)
        {
            if (File.Exists(to) || Directory.Exists(to)) return false;
            string tmp = to + ".migrating";
            try { File.Delete(tmp); } catch { }
            if (!CopyFile(from, tmp)) return false;
            if (!Sanitize(tmp, Path.GetFileName(to), profile)) return false;
            try { File.Move(tmp, to); return true; }
            catch (Exception ex)
            {
                try { File.Delete(tmp); } catch { }
                Note(true, "Copied " + Path.GetFileName(to) + " from the old data folder not kept: " + ex.Message);
                return false;
            }
        }

        // Resets ResetOnMigrate in a copied settings.json (profile: in its "Settings" object). A file that is not a JSON object
        // is deleted, so nothing unchecked stays in the trusted folder. True when the file was cleaned and kept.
        static bool Sanitize(string file, string name, bool profile)
        {
            try
            {
                var root = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file)) as System.Text.Json.Nodes.JsonObject;
                if (root == null) throw new FormatException("not a JSON object");
                var target = root;
                if (profile)
                {
                    target = null;
                    foreach (var kv in root)
                        if (string.Equals(kv.Key, "Settings", StringComparison.OrdinalIgnoreCase)) target = kv.Value as System.Text.Json.Nodes.JsonObject;
                }
                var reset = new List<string>();
                if (target != null)
                {
                    var defaults = (System.Text.Json.Nodes.JsonObject)System.Text.Json.JsonSerializer.SerializeToNode(new RogControl.Models.AppSettings());
                    foreach (var key in ResetOnMigrate)
                    {
                        var present = new List<string>();
                        foreach (var kv in target) if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) present.Add(kv.Key);
                        if (present.Count == 0) continue;
                        bool changed = false;
                        foreach (var k in present)
                        {
                            if (!System.Text.Json.Nodes.JsonNode.DeepEquals(target[k], defaults[key]) || k != key) changed = true;
                            target.Remove(k);
                        }
                        target[key] = defaults[key]?.DeepClone();
                        if (changed) reset.Add(key);
                    }
                }
                File.WriteAllText(file, root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
                if (reset.Count > 0)
                    Note(true, "Copied " + (profile ? "profile " + name : name) + " from the old data folder: set back to defaults: " + string.Join(", ", reset) + ".");
                return true;
            }
            catch (Exception ex)
            {
                try { File.Delete(file); } catch { }
                Note(true, "Copied " + name + " from the old data folder could not be checked (" + ex.Message + ") and was not kept.");
                return false;
            }
        }

        // True when the folder or any folder above it is a link (junction, symbolic link, mount point).
        static bool LinkOnPath(string path)
        {
            var di = new DirectoryInfo(Path.GetFullPath(path));
            for (; di != null; di = di.Parent)
                if (di.Exists && (di.Attributes & FileAttributes.ReparsePoint) != 0) return true;
            return false;
        }

        // Copies one file as a new file, so it gets the admin-only access of the new folder, not the old file's. Links and
        // existing targets are skipped. True when copied.
        static bool CopyFile(string from, string to)
        {
            var fi = new FileInfo(from);
            if (!fi.Exists || (fi.Attributes & FileAttributes.ReparsePoint) != 0 || File.Exists(to) || Directory.Exists(to)) return false;
            try
            {
                using (var i = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var o = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    i.CopyTo(o);
                File.SetLastWriteTimeUtc(to, fi.LastWriteTimeUtc);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
