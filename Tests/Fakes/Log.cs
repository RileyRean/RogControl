using System;
using System.Collections.Generic;
using System.IO;

namespace RogControl.Services
{
    // Test stand-in for the product's Log (Services/Log.cs writes to %ProgramData%\RogControl, which the tests must not
    // touch). Same method names; keeps the lines in memory so tests can check that a refusal or rejection was logged.
    public static class Log
    {
        static readonly object Gate = new object();
        static readonly List<string> Lines = new List<string>();
        public static bool Verbose;

        // The data folder of the files the product writes (settings.json, the crash guard's marker): a new one for each test run.
        static string _dir;
        public static string Dir
        {
            get
            {
                lock (Gate)
                {
                    if (_dir != null) return _dir;
                    string d = Path.Combine(Path.GetTempPath(), "RogControl.Tests-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(d);
                    AppDomain.CurrentDomain.ProcessExit += (s, e) => { try { Directory.Delete(d, true); } catch (IOException) { } };
                    return _dir = d;
                }
            }
            set { lock (Gate) _dir = value; }
        }

        public static void Debug(string m) { if (Verbose) Add("DEBUG", m); }
        public static void Info(string m) { Add("INFO", m); }
        public static void Warn(string m) { Add("WARN", m); }
        public static void Error(string m) { Add("ERROR", m); }

        static void Add(string level, string m) { lock (Gate) Lines.Add("[" + level + "] " + m); }

        public static List<string> Snapshot() { lock (Gate) return new List<string>(Lines); }
    }
}
