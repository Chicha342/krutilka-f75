using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace Krutilka
{
    public struct MuteState
    {
        public bool Mic, Deaf;
        public MuteState(bool mic, bool deaf) { Mic = mic; Deaf = deaf; }
        public bool Same(MuteState o) { return Mic == o.Mic && Deaf == o.Deaf; }
    }

    /// <summary>
    /// Читает из окна Discord через специальные возможности Windows: кнопки «микрофон» и «наушники»,
    /// пинг и список людей в вашем голосовом канале. Ничего не нажимает и никуда не отправляет.
    /// </summary>
    public class DiscordService
    {
        public const int KeyDeafen = 0xDD, KeyMute = 0xDC; // ъ и \
        const int SettleMs = 2500;
        static readonly string[] ProcessNames = { "Discord", "DiscordPTB", "DiscordCanary", "Vesktop" };
        static readonly TreeWalker Walker = TreeWalker.RawViewWalker;

        readonly Settings settings;
        readonly ConcurrentQueue<int> keys = new ConcurrentQueue<int>();
        readonly AutoResetEvent wake = new AutoResetEvent(false);

        IntPtr window;
        TogglePattern mic, deaf;
        MuteState? truth;            // последнее, что сказал сам Discord
        MuteState? guess;            // поправка по нажатиям, пока Discord не виден и не обновляет кнопки
        MuteState sentMute;
        bool micBeforeDeaf;
        readonly Dictionary<int, bool> keyDeafens = new Dictionary<int, bool> { { KeyDeafen, true }, { KeyMute, false } };

        AutomationElement pingText, channelItem;
        string call;                 // «канал / сервер» текущего звонка
        int callSince, nextScan;
        HashSet<string> people;      // кто был в канале при прошлом опросе; null = ещё не знаем
        readonly HashSet<string> missing = new HashSet<string>(); // пропали в прошлый опрос, ждём подтверждения
        int highReads, lowReads, sentPing;
        bool sentGuess;
        readonly NetProbe net = new NetProbe();
        int voiceBase, netBase = -1; // пинг войса и сети, замеренные, когда окно Discord было видно

        public event Action<MuteState> MuteChanged;
        /// <summary>Пинг в мс, если он высокий, иначе 0. Второй аргумент: значение примерное.</summary>
        public event Action<int, bool> PingChanged;
        /// <summary>Имя и true, если человек зашёл, false, если вышел.</summary>
        public event Action<string, bool> PersonMoved;
        /// <summary>true, пока работает официальное подключение: окно Discord тогда не читаем.</summary>
        public volatile bool Suspended;

        public DiscordService(Settings s) { settings = s; }

        bool Wanted { get { return !Suspended && (settings.ShowDiscord || settings.ShowPing || settings.ShowJoins); } }

        public void Start()
        {
            var t = new Thread(Loop) { IsBackground = true, Name = "discord" };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }

        /// <summary>Вызывается из перехвата клавиш, поэтому только ставит отметку.</summary>
        public void KeyPressed(int vk) { if (settings.ShowDiscord && !Suspended) { keys.Enqueue(vk); wake.Set(); } }
        public void Recheck() { wake.Set(); }

        void Loop()
        {
            bool odd = false;
            while (true)
            {
                int key;
                if (!Wanted)
                {
                    while (keys.TryDequeue(out key)) { }
                    Forget();
                }
                else if (keys.TryDequeue(out key)) AfterKey(key);
                else
                {
                    PollMute();
                    if (odd = !odd) Safely(PollVoice, LeaveCall);
                }
                PublishMute();
                if (keys.IsEmpty) wake.WaitOne(Wanted && truth != null ? 400 : 3000);
            }
        }

        // Окно могли закрыть или перерисовать в любой момент: тогда элементы находим заново.
        static void Safely(Action read, Action failed)
        {
            try { read(); return; }
            catch (ElementNotAvailableException) { }
            catch (InvalidOperationException) { }
            catch (COMException) { }
            catch (TimeoutException) { }
            catch (ArgumentException) { }
            failed();
        }

        void Forget()
        {
            mic = deaf = null;
            truth = guess = null;
            LeaveCall();
        }

        // ---------- мут ----------

        void PublishMute()
        {
            var now = settings.ShowDiscord ? guess ?? truth ?? new MuteState() : new MuteState();
            if (now.Same(sentMute)) return;
            sentMute = now;
            if (MuteChanged != null) MuteChanged(now);
        }

        void PollMute()
        {
            MuteState? fresh = null;
            Safely(delegate
            {
                if (mic == null && !FindButtons()) return;
                bool d = deaf.Current.ToggleState == ToggleState.On;
                fresh = new MuteState(d || mic.Current.ToggleState == ToggleState.On, d);
            }, delegate { mic = deaf = null; });

            if (fresh == null)
            {
                // Кнопок не видно (например, открыты настройки Discord). Мут от этого не снимается:
                // помним последнее состояние, пока Discord запущен.
                if (Windows().Count == 0) Forget();
                return;
            }
            if (truth == null || !fresh.Value.Same(truth.Value) || !Covered()) guess = null;
            truth = fresh;
        }

        void AfterKey(int key)
        {
            if (truth == null) PollMute();
            if (truth == null) return;
            var before = truth.Value;
            for (int i = 0; i < 8; i++)
            {
                Thread.Sleep(70);
                PollMute();
                if (truth == null) return;
                if (truth.Value.Same(before)) continue;
                keyDeafens[key] = truth.Value.Deaf != before.Deaf; // запоминаем, что клавиша делает на самом деле
                return;
            }
            // Невидимое окно не обновляет кнопки. Сочетание при этом работает, поэтому считаем сами.
            if (mic == null || Covered()) guess = Predict(guess ?? truth.Value, keyDeafens[key]);
        }

        MuteState Predict(MuteState s, bool deafens)
        {
            if (!deafens) return s.Deaf ? new MuteState(false, false) : new MuteState(!s.Mic, false);
            if (s.Deaf) return new MuteState(micBeforeDeaf, false);
            micBeforeDeaf = s.Mic;
            return new MuteState(true, true);
        }

        static AutomationElementCollection Find(AutomationElement root, params ControlType[] types)
        {
            var cache = new CacheRequest { TreeFilter = Automation.RawViewCondition };
            cache.Add(AutomationElement.ClassNameProperty);
            cache.Add(AutomationElement.NameProperty);
            var any = new Condition[types.Length];
            for (int i = 0; i < types.Length; i++) any[i] = new PropertyCondition(AutomationElement.ControlTypeProperty, types[i]);
            using (cache.Activate())
                return root.FindAll(TreeScope.Descendants, any.Length == 1 ? any[0] : new OrCondition(any));
        }

        static bool HasClass(AutomationElement e, string part) { return e.Cached.ClassName.IndexOf(part, StringComparison.Ordinal) >= 0; }

        bool FindButtons()
        {
            foreach (var h in Windows())
            {
                TogglePattern first = null;
                foreach (AutomationElement b in Find(AutomationElement.FromHandle(h), ControlType.Button))
                {
                    // Эти две кнопки внизу слева идут подряд: сначала микрофон, потом наушники.
                    if (!HasClass(b, "audioButton")) continue;
                    object p;
                    if (!b.TryGetCurrentPattern(TogglePattern.Pattern, out p)) continue;
                    if (first == null) { first = (TogglePattern)p; continue; }
                    mic = first; deaf = (TogglePattern)p; window = h;
                    return true;
                }
            }
            return false;
        }

        // ---------- пинг и участники ----------

        void LeaveCall()
        {
            pingText = channelItem = null;
            people = null;
            highReads = lowReads = 0;
            net.Active = false;
            netBase = -1;
            SendPing(0, false);
        }

        void PollVoice()
        {
            if (mic == null || !settings.ShowPing && !settings.ShowJoins) { if (mic != null) LeaveCall(); return; }
            if (pingText == null)
            {
                if (Environment.TickCount - nextScan < 0) return;
                nextScan = Environment.TickCount + 2000; // пока звонка нет, ищем не чаще раза в две секунды
                if (!FindCall()) { call = null; return; }
            }

            var m = System.Text.RegularExpressions.Regex.Match(pingText.Current.Name, @"^\D*(\d+)");
            net.Active = settings.ShowPing;
            bool stale = Covered();
            if (m.Success && settings.ShowPing) ReadPing(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), stale);
            else SendPing(0, false);
            if (settings.ShowJoins) Safely(PollPeople, delegate { channelItem = null; people = null; });
        }

        /// <summary>Панель звонка: кнопка пинга, рядом подсказка «22 ms» и ссылка «канал / сервер».</summary>
        bool FindCall()
        {
            foreach (AutomationElement b in Find(AutomationElement.FromHandle(window), ControlType.Button))
            {
                if (!HasClass(b, "clickablePing")) continue;
                AutomationElement text = null; string link = null;
                for (var s = Walker.GetNextSibling(b); s != null; s = Walker.GetNextSibling(s))
                {
                    if (text == null)
                    {
                        var c = Walker.GetFirstChild(s);
                        if (c != null && c.Current.ControlType == ControlType.Text) text = c;
                    }
                    if (s.Current.ControlType == ControlType.Hyperlink) { link = s.Current.Name; break; }
                }
                if (text == null) return false;
                if (link != call) { call = link; callSince = Environment.TickCount; people = null; }
                pingText = text;
                channelItem = null;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Закрытое другими окно не обновляет цифры. Тогда берём последний известный пинг войса
        /// и прибавляем то, на сколько с тех пор изменилась связь до серверов Discord.
        /// </summary>
        void ReadPing(int shown, bool stale)
        {
            int now = net.Ms;
            if (!stale || netBase < 0) { voiceBase = shown; netBase = now; }
            if (!stale) CheckPing(shown, false);
            else if (now < 0) SendPing(0, false);
            else CheckPing(Math.Max(1, voiceBase + now - netBase), true);
        }

        void CheckPing(int ms, bool approximate)
        {
            // Одиночный скачок не считается: нужны три замера подряд.
            if (ms >= settings.PingLimit) { highReads++; lowReads = 0; }
            else if (ms < settings.PingLimit * .85) { lowReads++; highReads = 0; }
            if (sentPing > 0 ? lowReads < 3 : highReads >= 3) SendPing(ms, approximate);
            else SendPing(0, false);
        }

        void SendPing(int ms, bool approximate)
        {
            if (ms == sentPing && approximate == sentGuess) return;
            sentPing = ms; sentGuess = approximate;
            if (PingChanged != null) PingChanged(ms, approximate);
        }

        void PollPeople()
        {
            int cut = call == null ? -1 : call.LastIndexOf(" / ", StringComparison.Ordinal);
            if (cut < 0) return; // личный звонок: списка участников сбоку нет
            if (channelItem == null)
            {
                people = null;
                channelItem = FindChannel(call.Substring(0, cut), call.Substring(cut + 3));
                if (channelItem == null) return; // открыт другой сервер
            }

            var now = new HashSet<string>();
            foreach (AutomationElement b in Find(channelItem, ControlType.Button))
            {
                if (!HasClass(b, "focusTarget")) continue;
                var box = Walker.GetParent(b);
                if (box != null && box.Current.ClassName.IndexOf("voiceUser", StringComparison.Ordinal) >= 0) now.Add(b.Cached.Name);
            }
            if (now.Count == 0) { channelItem = null; people = null; return; }

            // Сразу после входа в канал список ещё заполняется: это не новые люди.
            if (people != null && Environment.TickCount - callSince > SettleMs && PersonMoved != null)
            {
                foreach (var name in now) if (!people.Contains(name)) PersonMoved(name, true);
                foreach (var name in people)
                    if (!now.Contains(name) && !missing.Remove(name)) { missing.Add(name); now.Add(name); }
                    else if (!now.Contains(name)) PersonMoved(name, false);
                missing.IntersectWith(now);
            }
            else missing.Clear();
            people = now;
        }

        AutomationElement FindChannel(string channel, string server)
        {
            foreach (AutomationElement link in Find(AutomationElement.FromHandle(window), ControlType.Hyperlink, ControlType.Button))
            {
                if (!HasClass(link, "link_") || !link.Cached.Name.StartsWith(channel + " (", StringComparison.Ordinal)) continue;
                var item = Walker.GetParent(link);
                while (item != null && item.Current.ControlType != ControlType.ListItem) item = Walker.GetParent(item);
                // Одноимённый канал может быть и на другом сервере, поэтому сверяем заголовок списка.
                var up = item;
                for (int i = 0; i < 6 && up != null; i++)
                {
                    up = Walker.GetParent(up);
                    if (up != null && up.Current.Name.StartsWith(server, StringComparison.Ordinal)) return item;
                }
            }
            return null;
        }

        // ---------- окна ----------

        static List<IntPtr> Windows()
        {
            var ids = new HashSet<int>();
            foreach (var n in ProcessNames)
                foreach (var p in Process.GetProcessesByName(n)) { ids.Add(p.Id); p.Dispose(); }
            var res = new List<IntPtr>();
            if (ids.Count == 0) return res;
            EnumWindows((h, l) =>
            {
                int pid;
                GetWindowThreadProcessId(h, out pid);
                if (ids.Contains(pid) && GetWindowTextLength(h) > 0)
                {
                    var c = new StringBuilder(64);
                    GetClassName(h, c, 64);
                    if (c.ToString().StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) res.Add(h);
                }
                return true;
            }, IntPtr.Zero);
            return res;
        }

        /// <summary>Окно свёрнуто, спрятано или целиком закрыто другими: в таком виде Discord его не перерисовывает.</summary>
        bool Covered()
        {
            RECT r;
            if (IsIconic(window) || !IsWindowVisible(window) || !GetWindowRect(window, out r)) return true;
            for (int i = 1; i < 8; i++)
                for (int k = 1; k < 8; k++)
                {
                    var p = new POINT { X = r.L + (r.R - r.L) * i / 8, Y = r.T + (r.B - r.T) * k / 8 };
                    if (GetAncestor(WindowFromPoint(p), 2) == window) return false;
                }
            return true;
        }

        struct RECT { public int L, T, R, B; }
        struct POINT { public int X, Y; }
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    }

    /// <summary>Обычный ping до discord.com раз в две секунды, только во время звонка.</summary>
    class NetProbe
    {
        readonly ManualResetEvent on = new ManualResetEvent(false);
        readonly Queue<int> last = new Queue<int>();
        volatile int ms = -1;
        volatile bool active;
        bool started;

        /// <summary>Лучший из трёх последних замеров, чтобы одиночный скачок не считался; -1, если данных нет.</summary>
        public int Ms { get { return ms; } }

        public bool Active
        {
            set
            {
                if (value == active) return;
                active = value;
                if (!value) { on.Reset(); return; }
                on.Set();
                if (started) return;
                started = true;
                new Thread(Loop) { IsBackground = true, Name = "net" }.Start();
            }
        }

        void Loop()
        {
            bool answered = false; // если ping запрещён в сети, молчание не означает плохую связь
            using (var ping = new System.Net.NetworkInformation.Ping())
                while (true)
                {
                    if (!on.WaitOne(0)) { last.Clear(); ms = -1; on.WaitOne(); }
                    int got = 1000;
                    try
                    {
                        var r = ping.Send("discord.com", 1000);
                        if (r.Status == System.Net.NetworkInformation.IPStatus.Success) { got = (int)Math.Max(1, r.RoundtripTime); answered = true; }
                    }
                    catch (System.Net.NetworkInformation.PingException) { }
                    last.Enqueue(got);
                    if (last.Count > 3) last.Dequeue();
                    int best = 1000;
                    foreach (var v in last) best = Math.Min(best, v);
                    ms = answered ? best : -1;
                    Thread.Sleep(2000);
                }
        }
    }
}
