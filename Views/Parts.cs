using System;
using System.Windows;
using RogControl.Services;

namespace RogControl
{
    // A text or row inside a card that is only for some PCs. Both variants of a text are built and one is shown, so a change
    // of the language still finds its English text (Services/Loc.cs).
    static class Parts
    {
        public static T When<T>(T element, Func<SystemCheck, bool> shown) where T : UIElement
        {
            Action set = () => element.Visibility = shown(SystemCheck.Now) ? Visibility.Visible : Visibility.Collapsed;
            SystemCheck.Changed += () => element.Dispatcher.BeginInvoke(set);
            set();
            return element;
        }

        // The hardware check found no ASUS laptop firmware. Unknown is not enough.
        public static bool NoAsus(SystemCheck c) { return c.Asus == Support.No; }
        public static bool MaybeAsus(SystemCheck c) { return c.Asus != Support.No; }
    }
}
