using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace RogControl.Services
{
    // Windows visual effects that cost GPU and battery: transparency (Settings > Personalization > Colors) and the
    // animation effects (Settings > Accessibility > Visual effects, plus the minimize/maximize animation).
    // RogControl turns them off together with energy saver and puts the user's own values back afterwards.
    // The original values are kept in a file while they are off, so a crash cannot leave them off for good.
    public static class VisualEffects
    {
        public class Saved
        {
            public int Transparency { get; set; } = 1;
            public bool ClientAnimation { get; set; } = true;
            public int MinAnimate { get; set; } = 1;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct AnimationInfo
        {
            public uint cbSize;
            public int iMinAnimate;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SystemParametersInfo(uint action, uint param, ref bool value, uint winIni);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint winIni);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool SystemParametersInfo(uint action, uint param, ref AnimationInfo value, uint winIni);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);

        const uint SPI_GETANIMATION = 0x0048, SPI_SETANIMATION = 0x0049;
        const uint SPI_GETCLIENTAREAANIMATION = 0x1042, SPI_SETCLIENTAREAANIMATION = 0x1043;
        const uint SPIF_UPDATEINIFILE = 0x01, SPIF_SENDCHANGE = 0x02;
        const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        static readonly object Gate = new object();
        static string FilePath { get { return Path.Combine(Log.Dir, "visual-effects-original.json"); } }

        public static bool ReducedByUs { get { return File.Exists(FilePath); } }

        public static Saved Read()
        {
            var v = new Saved();
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(PersonalizeKey))
                {
                    object t = k != null ? k.GetValue("EnableTransparency") : null;
                    if (t is int) v.Transparency = (int)t;
                }
            }
            catch { }
            bool ca = true;
            if (SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, ref ca, 0)) v.ClientAnimation = ca;
            var ai = new AnimationInfo { cbSize = (uint)Marshal.SizeOf(typeof(AnimationInfo)) };
            if (SystemParametersInfo(SPI_GETANIMATION, ai.cbSize, ref ai, 0)) v.MinAnimate = ai.iMinAnimate;
            return v;
        }

        public static string Describe(Saved v)
        {
            return "transparency " + (v.Transparency != 0 ? "on" : "off") + ", animations " + (v.ClientAnimation ? "on" : "off") + ", minimize animation " + (v.MinAnimate != 0 ? "on" : "off");
        }

        static void Write(Saved v)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(PersonalizeKey)) k.SetValue("EnableTransparency", v.Transparency, RegistryValueKind.DWord);
            IntPtr r;
            // Explorer and the taskbar pick up the transparency change from this broadcast.
            SendMessageTimeout(new IntPtr(0xFFFF), 0x001A, IntPtr.Zero, "ImmersiveColorSet", 0x0002, 1000, out r);
            SystemParametersInfo(SPI_SETCLIENTAREAANIMATION, 0, new IntPtr(v.ClientAnimation ? 1 : 0), SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
            var ai = new AnimationInfo { cbSize = (uint)Marshal.SizeOf(typeof(AnimationInfo)), iMinAnimate = v.MinAnimate };
            SystemParametersInfo(SPI_SETANIMATION, ai.cbSize, ref ai, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        }

        // Turns transparency and animations off, after saving the current values (only the first time).
        public static string Reduce()
        {
            lock (Gate)
            {
                try
                {
                    var now = Read();
                    if (!File.Exists(FilePath))
                    {
                        if (now.Transparency == 0 && !now.ClientAnimation && now.MinAnimate == 0) return "already off";
                        ConfigService.WriteAtomic(FilePath, JsonSerializer.Serialize(now));
                    }
                    Write(new Saved { Transparency = 0, ClientAnimation = false, MinAnimate = 0 });
                    return "turned off (were: " + Describe(now) + ")";
                }
                catch (Exception ex) { return "FAILED: " + ex.Message; }
            }
        }

        // Puts back the values saved by Reduce. Does nothing when RogControl did not change them.
        public static string Restore()
        {
            lock (Gate)
            {
                try
                {
                    if (!File.Exists(FilePath)) return "not changed by RogControl";
                    var v = JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath)) ?? new Saved();
                    Write(v);
                    File.Delete(FilePath);
                    return "restored (" + Describe(v) + ")";
                }
                catch (Exception ex) { return "FAILED: " + ex.Message; }
            }
        }
    }
}
