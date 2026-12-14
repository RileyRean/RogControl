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

        // Once: the new folder has no settings.json yet and %APPDATA%\RogControl exists without the moved note. Files and folders
        // are copied (links are skipped, never followed, existing files kept); the old folder stays as it was, plus a note.
        static void Migrate(string dir)
        {
            string old = OldDir;
            try
            {
                if (File.Exists(Path.Combine(dir, "settings.json")) || !Directory.Exists(old)) return;
                string note = Path.Combine(old, MovedNote);
                if (File.Exists(note)) return;
                if (LinkOnPath(old)) { Note(true, "Old data folder " + old + " is or lies in a link; nothing was copied from it."); return; }
                int n = CopyTree(old, dir, 0);
                Note(false, "Data folder moved to " + dir + " (only Administrators and SYSTEM have access): " + n + " files copied from " + old + ".");
                // The old folder is writable by the user: create the note only as a new file, never through an existing file or link.
                if (LinkOnPath(old)) return;
                using (var f = new FileStream(note, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var w = new StreamWriter(f))
                    w.Write("RogControl keeps its settings, profiles, recordings and logs in " + dir + " since version 22." + Environment.NewLine
                        + "The files in this folder were copied there once and are no longer used. You can delete this folder." + Environment.NewLine);
            }
            catch (Exception ex) { Note(true, "Old data from " + old + " not (fully) copied: " + ex.Message); }
        }

        // True when the folder or any folder above it is a link (junction, symbolic link, mount point).
        static bool LinkOnPath(string path)
        {
            var di = new DirectoryInfo(Path.GetFullPath(path));
            for (; di != null; di = di.Parent)
                if (di.Exists && (di.Attributes & FileAttributes.ReparsePoint) != 0) return true;
            return false;
        }

        static int CopyTree(string src, string dst, int depth)
        {
            if (depth > 4) return 0;
            Directory.CreateDirectory(dst);
            int n = 0;
            foreach (var fsi in new DirectoryInfo(src).EnumerateFileSystemInfos())
            {
                if ((fsi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                string to = Path.Combine(dst, fsi.Name);
                if (fsi is DirectoryInfo) { n += CopyTree(fsi.FullName, to, depth + 1); continue; }
                if (fsi.Name.Equals(MovedNote, StringComparison.OrdinalIgnoreCase) || File.Exists(to) || Directory.Exists(to)) continue;
                try
                {
                    // Copied as new files, so they get the admin-only access of the new folder, not the old file's.
                    using (var i = new FileStream(fsi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var o = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        i.CopyTo(o);
                    File.SetLastWriteTimeUtc(to, fsi.LastWriteTimeUtc);
                    n++;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return n;
        }
    }
}
