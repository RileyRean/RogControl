using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using RogControl.Models;

namespace RogControl.Services
{
    // Runtime translation of the interface (AppSettings.Language: "en" or "sk").
    //
    // The English text stays in the code and XAML. Apply walks the logical and visual tree and replaces texts that match a
    // key of the dictionary exactly (Services/LocSk.cs): TextBlock.Text, Run.Text, string Content (buttons, check boxes,
    // radio buttons, labels, combo box items), string Header (Expander, TabItem, MenuItem, GroupBox), string ToolTip,
    // AutomationProperties.Name and Window.Title. Only local values are touched: bound texts, template parts and text
    // boxes are left alone. Each changed element remembers its English text (attached Memo), so switching back to
    // English works without a restart. Elements that load later (cards built on demand, menus, tooltips, search results)
    // are translated by a class handler on Loaded. Texts that code sets after an element has loaded (status lines) stay
    // as set unless the code passes them through Loc.T. Combo boxes that hold plain strings get an item template that
    // translates the shown text, so the selected item stays the same object.
    public static class Loc
    {
        public const string English = "en";
        public const string Slovak = "sk";

        static Func<AppSettings> _settings;
        static bool _hooked;
        static bool _used;          // something was translated once: keep handling Loaded also in English (to restore)
        static string _applied = English;
        static Dictionary<string, string> _reverse;
        static Dictionary<string, string> _ignoreCase;
        static DataTemplate _stringTemplate;
        static MethodInfo _comboUpdate;

        // Raised on the UI thread after the language changed (the tray menu sets its texts again).
        public static event Action Changed;

        public static void Init(AppSettings settings) { Init(() => settings); }

        // A getter, so a settings object that is replaced later (reset, profile) is still read.
        public static void Init(Func<AppSettings> settings)
        {
            _settings = settings;
            _applied = Language;
            if (_applied != English) _used = true;
            if (_hooked) return;
            _hooked = true;
            EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded), true);
            EventManager.RegisterClassHandler(typeof(FrameworkContentElement), FrameworkContentElement.LoadedEvent, new RoutedEventHandler(OnLoaded), true);
            // A loaded profile or a reset can change the language too.
            SettingsEvents.Replaced += () => { if (Language != _applied) Refresh(); };
        }

        // "en" or "sk"; anything else (missing, unknown) is English.
        public static string Normalize(string lang)
        {
            if (string.IsNullOrWhiteSpace(lang)) return English;
            lang = lang.Trim().ToLowerInvariant();
            return lang == "sk" || lang.StartsWith("sk-", StringComparison.Ordinal) || lang == "slovak" || lang == "slovenčina" ? Slovak : English;
        }

        public static string Language
        {
            get
            {
                AppSettings s = null;
                try { s = _settings == null ? null : _settings(); } catch { }
                return Normalize(s == null ? null : s.Language);
            }
        }

        public static bool IsSlovak { get { return Language == Slovak; } }

        // The text in the current language; English (or a text without a translation) comes back unchanged.
        public static string T(string en)
        {
            if (en == null || !IsSlovak) return en;
            return Lookup(en) ?? en;
        }

        // The same for a sentence with values in it: {0}, {1} ... are filled in after the translation.
        public static string F(string en, params object[] values)
        {
            return string.Format(System.Globalization.CultureInfo.CurrentCulture, T(en), values);
        }

        // Saves the language and translates every open window at once.
        public static void SetLanguage(string lang)
        {
            var s = _settings == null ? null : _settings();
            if (s == null) return;
            s.Language = Normalize(lang);
            Refresh();
        }

        // Translates (or restores) every open window, then tells the listeners (tray menu).
        public static void Refresh()
        {
            _applied = Language;
            if (_applied != English) _used = true;
            var app = Application.Current;
            if (app != null)
                foreach (Window w in app.Windows) Apply(w);
            var h = Changed;
            if (h != null)
                foreach (Action a in h.GetInvocationList())
                {
                    try { a(); }
                    catch (Exception ex) { Log.Warn("Language change: a listener failed: " + ex.Message); }
                }
        }

        // Translates a whole tree (logical and visual) to the current language, or back to English.
        public static void Apply(DependencyObject root)
        {
            if (root == null || (!_used && !IsSlovak)) return;
            if (IsSlovak) _used = true;
            try { Walk(root, new HashSet<DependencyObject>()); }
            catch (Exception ex) { Log.Warn("Translating the interface failed: " + ex.Message); }
        }

        // ---------- lookup ----------

        internal static string Lookup(string en)
        {
            if (string.IsNullOrEmpty(en)) return null;
            string sk;
            if (LocSk.Map.TryGetValue(en, out sk)) return sk;
            // Same text with spaces around it.
            string trimmed = en.Trim();
            if (trimmed.Length == 0) return null;
            if (trimmed.Length != en.Length)
            {
                var inner = Lookup(trimmed);
                if (inner == null) return null;
                int lead = en.IndexOf(trimmed, StringComparison.Ordinal);
                return en.Substring(0, lead) + inner + en.Substring(lead + trimmed.Length);
            }
            // A label with a colon after it.
            if (en.Length > 1 && en[en.Length - 1] == ':' && LocSk.Map.TryGetValue(en.Substring(0, en.Length - 1), out sk)) return sk + ":";
            // Headings shown in capitals (left menu groups).
            if (IsUpper(en))
            {
                if (_ignoreCase == null)
                {
                    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in LocSk.Map) if (!d.ContainsKey(kv.Key)) d[kv.Key] = kv.Value;
                    _ignoreCase = d;
                }
                if (_ignoreCase.TryGetValue(en, out sk)) return sk.ToUpper(System.Globalization.CultureInfo.GetCultureInfo("sk-SK"));
            }
            // A fixed beginning followed by a name or a number.
            foreach (var p in LocSk.Prefixes)
                if (en.Length > p.Key.Length && en.StartsWith(p.Key, StringComparison.Ordinal)) return p.Value + en.Substring(p.Key.Length);
            return null;
        }

        static bool IsUpper(string s)
        {
            bool letter = false;
            foreach (char c in s)
            {
                if (char.IsLower(c)) return false;
                if (char.IsLetter(c)) letter = true;
            }
            return letter;
        }

        // Slovak text back to English, for texts that code put through T without the element remembering the English.
        static string Reverse(string sk)
        {
            if (_reverse == null)
            {
                var d = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kv in LocSk.Map) if (!d.ContainsKey(kv.Value)) d[kv.Value] = kv.Key;
                _reverse = d;
            }
            string en;
            return _reverse.TryGetValue(sk, out en) ? en : null;
        }

        // ---------- tree ----------

        static void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (!_used && !IsSlovak) return;
            var d = sender as DependencyObject;
            if (d == null) return;
            try
            {
                One(d);
                // Runs inside a text block do not always get their own Loaded event.
                var tb = d as TextBlock;
                if (tb != null && !(tb.ReadLocalValue(TextBlock.TextProperty) is string))
                    foreach (var i in tb.Inlines) Inline(i);
            }
            catch (Exception ex) { Log.Debug("Translating an element failed: " + ex.Message); }
        }

        static void Inline(Inline i)
        {
            if (i is Run) { Prop(i, Run.TextProperty); return; }
            var span = i as Span;
            if (span != null) foreach (var c in span.Inlines) Inline(c);
        }

        static void Walk(DependencyObject d, HashSet<DependencyObject> seen)
        {
            if (d == null || !seen.Add(d)) return;
            try { One(d); }
            catch (Exception ex) { Log.Debug("Translating an element failed: " + ex.Message); }
            if (Skip(d)) return;
            foreach (object c in LogicalTreeHelper.GetChildren(d))
            {
                var cd = c as DependencyObject;
                if (cd != null) Walk(cd, seen);
            }
            if (d is Visual || d is System.Windows.Media.Media3D.Visual3D)
            {
                int n = VisualTreeHelper.GetChildrenCount(d);
                for (int k = 0; k < n; k++) Walk(VisualTreeHelper.GetChild(d, k), seen);
            }
            // Tooltips and context menus are not in either tree until they open.
            var fe = d as FrameworkElement;
            if (fe != null)
            {
                Walk(fe.ToolTip as DependencyObject, seen);
                Walk(fe.ContextMenu, seen);
            }
        }

        // Text the user types is never translated (only the box's tooltip and screen-reader name are).
        static bool Skip(DependencyObject d)
        {
            return d is TextBoxBase || d is PasswordBox;
        }

        static void One(DependencyObject d)
        {
            var fe = d as FrameworkElement;
            var fce = d as FrameworkContentElement;
            if (fe != null)
            {
                Prop(d, FrameworkElement.ToolTipProperty);
                Prop(d, AutomationProperties.NameProperty);
            }
            else if (fce != null)
            {
                Prop(d, FrameworkContentElement.ToolTipProperty);
            }

            var tb = d as TextBlock;
            if (tb != null) { Prop(d, TextBlock.TextProperty); return; }
            var run = d as Run;
            if (run != null)
            {
                // A text block whose Text property is set makes its own Run: the text block is translated instead.
                var owner = run.Parent as TextBlock;
                if (owner == null || !(owner.ReadLocalValue(TextBlock.TextProperty) is string)) Prop(d, Run.TextProperty);
                return;
            }
            var w = d as Window;
            if (w != null) Prop(d, Window.TitleProperty);
            if (d is HeaderedContentControl) Prop(d, HeaderedContentControl.HeaderProperty);
            else if (d is HeaderedItemsControl && !IsProfileName(((HeaderedItemsControl)d).Header as string)) Prop(d, HeaderedItemsControl.HeaderProperty);
            var cc = d as ContentControl;
            if (cc != null && !(d is Window) && cc.Content is string && !IsItemCopy(cc) && Prop(d, ContentControl.ContentProperty))
            {
                // The closed combo box keeps showing the old text of its selected item until it is rebuilt.
                var item = d as ComboBoxItem;
                var owner = item == null ? null : ItemsControl.ItemsControlFromItemContainer(item) as ComboBox;
                if (owner != null && ReferenceEquals(owner.SelectedItem, item)) RefreshSelectionBox(owner);
            }
            var combo = d as ComboBox;
            if (combo != null) Combo(combo);
        }

        // A container an ItemsControl made for a plain string item: the item itself stays, the combo box template shows it.
        static bool IsItemCopy(ContentControl c)
        {
            var ic = ItemsControl.ItemsControlFromItemContainer(c);
            if (ic == null) return false;
            object item = ic.ItemContainerGenerator.ItemFromContainer(c);
            return item != null && item != DependencyProperty.UnsetValue && !ReferenceEquals(item, c);
        }

        sealed class Memo
        {
            public readonly Dictionary<DependencyProperty, KeyValuePair<string, string>> Values = new Dictionary<DependencyProperty, KeyValuePair<string, string>>();
            public bool ComboTemplate;
            public string ComboLang;
        }

        static readonly DependencyProperty MemoProperty = DependencyProperty.RegisterAttached("LocMemo", typeof(Memo), typeof(Loc), new PropertyMetadata(null));

        static Memo GetMemo(DependencyObject d, bool create)
        {
            var m = d.GetValue(MemoProperty) as Memo;
            if (m == null && create) { m = new Memo(); d.SetValue(MemoProperty, m); }
            return m;
        }

        // Translates one property when it holds a local string value. The memo keeps (English, shown); when the property
        // no longer shows what Loc set, code changed it, and the new value counts as the English text.
        // Returns true when the shown text changed.
        static bool Prop(DependencyObject d, DependencyProperty p)
        {
            string cur = d.ReadLocalValue(p) as string;
            if (string.IsNullOrEmpty(cur)) return false;
            var memo = GetMemo(d, false);
            KeyValuePair<string, string> m;
            bool has = memo != null && memo.Values.TryGetValue(p, out m) && m.Value == cur;
            string en = has ? memo.Values[p].Key : cur;
            string want;
            if (IsSlovak) want = Lookup(en) ?? en;
            else
            {
                want = en;
                if (!has) { var back = Reverse(cur); if (back != null) { en = back; want = back; } }
            }
            bool changed = !string.Equals(want, cur, StringComparison.Ordinal);
            if (changed) d.SetValue(p, want);
            if (!string.Equals(want, en, StringComparison.Ordinal)) GetMemo(d, true).Values[p] = new KeyValuePair<string, string>(en, want);
            else if (memo != null) memo.Values.Remove(p);
            return changed;
        }

        // Profile names are the user's own words: a profile called 'Silent' keeps that name.
        static bool IsProfileName(string s)
        {
            if (string.IsNullOrEmpty(s) || Lookup(s) == null) return false;
            try { return RogControl.ProfileStore.Exists(s); } catch { return false; }
        }

        static bool InProfilePicker(DependencyObject d)
        {
            for (int i = 0; d != null && i < 12; i++)
            {
                if (d is RogControl.ProfilePicker) return true;
                d = LogicalTreeHelper.GetParent(d) ?? (d is Visual ? VisualTreeHelper.GetParent(d) : null);
            }
            return false;
        }

        // ---------- combo boxes with string items ----------

        sealed class TextConverter : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            {
                var s = value as string;
                return s == null ? value : T(s);
            }
            public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) { return value; }
        }

        static DataTemplate StringTemplate()
        {
            if (_stringTemplate != null) return _stringTemplate;
            var f = new FrameworkElementFactory(typeof(TextBlock));
            f.SetBinding(TextBlock.TextProperty, new Binding { Converter = new TextConverter() });
            var t = new DataTemplate { VisualTree = f };
            t.Seal();
            return _stringTemplate = t;
        }

        static void Combo(ComboBox c)
        {
            var memo = GetMemo(c, false);
            bool ours = memo != null && memo.ComboTemplate;
            if (!ours)
            {
                if (!IsSlovak || c.ItemTemplate != null || c.ItemTemplateSelector != null || !string.IsNullOrEmpty(c.DisplayMemberPath) || c.Items.Count == 0) return;
                if (InProfilePicker(c)) return;
                foreach (object i in c.Items) if (!(i is string)) return;
                if (!c.Items.Cast<object>().Any(i => Lookup((string)i) != null)) return;
                memo = GetMemo(c, true);
                memo.ComboTemplate = true;
            }
            if (memo.ComboLang == Language) return;
            memo.ComboLang = Language;
            // Setting the template again makes the binding convert again in the new language.
            c.ItemTemplate = null;
            c.ItemTemplate = StringTemplate();
            RefreshSelectionBox(c);
        }

        // The closed combo box shows a copy of the selected item made when the selection changed; ComboBox has no public
        // way to rebuild it without changing the selection (which would run the app's SelectionChanged handlers).
        static void RefreshSelectionBox(ComboBox c)
        {
            try
            {
                if (_comboUpdate == null) _comboUpdate = typeof(ComboBox).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                if (_comboUpdate != null) _comboUpdate.Invoke(c, null);
            }
            catch (Exception ex) { Log.Debug("Combo box text not refreshed: " + ex.Message); }
        }
    }
}
