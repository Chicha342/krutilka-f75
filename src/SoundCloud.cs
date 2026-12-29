using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace Krutilka
{
    /// <summary>
    /// Вкладка SoundCloud в Firefox. Windows сообщает, что играет в Firefox, но не говорит, на каком сайте.
    /// Поэтому сверяем название с плеером на самой странице: YouTube и другие вкладки так не попадут под крутилку.
    /// </summary>
    class SoundCloudTab
    {
        const int SearchMs = 5000;
        AutomationElement player, document;
        string searched;
        int searchedAt;

        /// <summary>На странице SoundCloud нажат его собственный значок «без звука».</summary>
        public bool Muted { get; private set; }

        /// <summary>Играет ли в Firefox именно SoundCloud.</summary>
        public bool Plays(string title)
        {
            title = Clean(title);
            if (title.Length == 0) return false;
            if (player != null && Try(delegate { return Matches(player, title); })) return true;
            // Полный поиск по вкладкам дороже: если играет другой сайт, повторяем его нечасто.
            if (title == searched && Environment.TickCount - searchedAt < SearchMs) return false;
            searched = title; searchedAt = Environment.TickCount;
            return Try(delegate
            {
                foreach (var p in Find())
                    if (Matches(p.Value, title)) { player = p.Value; document = p.Key; searched = null; return true; }
                return false;
            });
        }

        static bool Try(Func<bool> a)
        {
            // Вкладку могут закрыть в любой момент.
            try { return a(); }
            catch (ElementNotAvailableException) { }
            catch (COMException) { }
            catch (InvalidOperationException) { }
            catch (TimeoutException) { }
            return false;
        }
        static string Clean(string s) { return Regex.Replace(s ?? "", @"\s+", " ").Trim(); }

        static AutomationElementCollection Parts(AutomationElement root)
        {
            var c = new CacheRequest();
            c.Add(AutomationElement.ClassNameProperty); c.Add(AutomationElement.NameProperty);
            using (c.Activate()) return root.FindAll(TreeScope.Descendants, Condition.TrueCondition);
        }

        bool Matches(AutomationElement player, string title)
        {
            bool same = false, muted = false;
            foreach (AutomationElement e in Parts(player))
            {
                var cls = e.Cached.ClassName;
                // Имя ссылки: «Current track: название», первая часть зависит от языка сайта.
                if (cls.Contains("playbackSoundBadge__titleLink")) same = Clean(e.Cached.Name).EndsWith(title, StringComparison.Ordinal);
                else if (cls.StartsWith("volume ", StringComparison.Ordinal) && cls.Contains("muted")) muted = true;
            }
            if (same) Muted = muted;
            return same;
        }

        static List<KeyValuePair<AutomationElement, AutomationElement>> Find()
        {
            var list = new List<KeyValuePair<AutomationElement, AutomationElement>>(); // страница и её плеер
            var ids = new HashSet<int>();
            foreach (var p in Process.GetProcessesByName("firefox")) { ids.Add(p.Id); p.Dispose(); }
            if (ids.Count == 0) return list;
            var windows = AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "MozillaWindowClass"));
            foreach (AutomationElement w in windows)
            {
                if (!ids.Contains(w.Current.ProcessId)) continue;
                foreach (AutomationElement d in w.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document)))
                {
                    object v;
                    if (!d.TryGetCurrentPattern(ValuePattern.Pattern, out v)) continue;
                    var url = ((ValuePattern)v).Current.Value ?? "";
                    if (!url.StartsWith("https://soundcloud.com/", StringComparison.OrdinalIgnoreCase)) continue;
                    var found = d.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ClassNameProperty, "playControls__inner"));
                    if (found != null) list.Add(new KeyValuePair<AutomationElement, AutomationElement>(d, found));
                }
            }
            return list;
        }

        /// <summary>
        /// Включить или выключить звук кнопкой на самой странице. false, если вкладка не на виду:
        /// фоновым вкладкам Firefox откладывает нажатия, и кнопка сработала бы когда-нибудь потом.
        /// </summary>
        public bool ToggleMute()
        {
            if (player == null) return false;
            return Try(delegate
            {
                if (document.Current.IsOffscreen) return false;
                foreach (AutomationElement e in Parts(player))
                {
                    if (!e.Cached.ClassName.Contains("volume__button")) continue;
                    ((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                    Muted = !Muted;
                    return true;
                }
                return false;
            });
        }
    }
}