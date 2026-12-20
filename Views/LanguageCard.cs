using System.Windows;
using System.Windows.Controls;
using RogControl.Services;

namespace RogControl
{
    // Language of the interface (General section): English or Slovak, through Services/Loc.cs. A switch: saved and
    // applied at once, no Apply button. The title and the note are in both languages on purpose (they are not in the
    // dictionary), so the card can be found whichever language is shown.
    public class LanguageCard : Border
    {
        readonly MainWindow _w;
        readonly RadioButton _en = new RadioButton { Content = "English", GroupName = "RogControlLanguage", Margin = new Thickness(0, 4, 18, 4) };
        readonly RadioButton _sk = new RadioButton { Content = "Slovenčina", GroupName = "RogControlLanguage", Margin = new Thickness(0, 4, 18, 4) };
        bool _loading;

        public LanguageCard(MainWindow w)
        {
            _w = w;
            GeneralExtras.Style(this);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            row.Children.Add(_en);
            row.Children.Add(_sk);
            Child = Ui.Stack(
                Ui.Title("Language / Jazyk"),
                Ui.Note("Applies at once. A few status lines and messages change at their next update or after a restart of RogControl.\n"
                    + "Prejaví sa hneď. Niektoré stavové riadky a hlásenia sa zmenia pri ďalšej aktualizácii alebo po reštarte RogControl."),
                row);
            _en.Checked += (s, a) => Pick(Loc.English);
            _sk.Checked += (s, a) => Pick(Loc.Slovak);
            SettingsEvents.Replaced += Load;
            Load();
        }

        void Load()
        {
            _loading = true;
            try
            {
                bool sk = Loc.Normalize(_w.Engine.Settings.Language) == Loc.Slovak;
                _sk.IsChecked = sk;
                _en.IsChecked = !sk;
            }
            finally { _loading = false; }
        }

        void Pick(string lang)
        {
            if (_loading || Loc.Normalize(_w.Engine.Settings.Language) == lang) return;
            Loc.SetLanguage(lang);
            _w.Engine.SettingsChanged();
            Log.Info("Interface language: " + (lang == Loc.Slovak ? "Slovak" : "English"));
        }
    }
}
