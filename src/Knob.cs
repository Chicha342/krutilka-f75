using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

namespace Krutilka
{
    public enum PressAction { Player, Mute }

    public class Settings
    {
        public static readonly string Folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Krutilka F75");
        static readonly string FilePath = Path.Combine(Folder, "settings.txt");
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Krutilka F75";

        public volatile bool KnobEnabled = true;
        public volatile bool FallbackToSystem = false;
        public volatile bool ShowOverlay = true;
        public volatile bool Autostart = true;
        public volatile bool ShowDiscord = true;
        public volatile bool ShowPing = true;
        public volatile bool ShowJoins = true;
        public volatile int PingLimit = 100;
        public volatile string DiscordAppId = "";
        public volatile int Step = 2;
        public volatile PressAction Press = PressAction.Player;

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                var d = new Dictionary<string, string>();
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) d[line.Substring(0, i)] = line.Substring(i + 1);
                }
                string v; int n; PressAction p;
                if (d.TryGetValue("knob", out v)) s.KnobEnabled = v == "1";
                if (d.TryGetValue("fallback", out v)) s.FallbackToSystem = v == "1";
                if (d.TryGetValue("overlay", out v)) s.ShowOverlay = v == "1";
                if (d.TryGetValue("autostart", out v)) s.Autostart = v == "1";
                if (d.TryGetValue("discord", out v)) s.ShowDiscord = v == "1";
                if (d.TryGetValue("discordapp", out v)) s.DiscordAppId = v.Trim();
                if (d.TryGetValue("ping", out v)) s.ShowPing = v == "1";
                if (d.TryGetValue("joins", out v)) s.ShowJoins = v == "1";
                if (d.TryGetValue("pinglimit", out v) && int.TryParse(v, out n)) s.PingLimit = Math.Max(30, Math.Min(1000, n));
                if (d.TryGetValue("step", out v) && int.TryParse(v, out n)) s.Step = Math.Max(1, Math.Min(20, n));
                if (d.TryGetValue("onpress", out v) && Enum.TryParse(v, out p)) s.Press = p;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return s;
        }

        public void Save()
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllLines(FilePath, new[] {
                "knob=" + (KnobEnabled ? 1 : 0), "fallback=" + (FallbackToSystem ? 1 : 0),
                "overlay=" + (ShowOverlay ? 1 : 0), "autostart=" + (Autostart ? 1 : 0),
                "discord=" + (ShowDiscord ? 1 : 0), "ping=" + (ShowPing ? 1 : 0), "joins=" + (ShowJoins ? 1 : 0), "pinglimit=" + PingLimit, "discordapp=" + DiscordAppId,
                "step=" + Step, "onpress=" + Press });
        }

        /// <summary>Приводит автозапуск Windows в соответствие с настройкой (и с текущим местом exe).</summary>
        public void SyncAutostart()
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (Autostart) k.SetValue(RunName, "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\" --tray");
                else k.DeleteValue(RunName, false);
            }
        }
    }

    /// <summary>
    /// Крутилка присылает обычные клавиши громкости. Перехватываем их до Windows,
    /// чтобы системная громкость не менялась, и отдаём Spotify.
    /// </summary>
    public class KnobHook
    {
        delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWindowsHookEx(int id, HookProc p, IntPtr mod, uint thread);
        [DllImport("user32.dll")]
        static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr GetModuleHandle(string n);
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int vk);

        const int Mute = 0xAD, Down = 0xAE, Up = 0xAF, Ctrl = 0x11;
        readonly Settings settings;
        readonly SpotifyService spotify;
        readonly HookProc proc;
        readonly bool[] swallowed = new bool[3];
        IntPtr hook;
        bool deafenDown, muteDown;

        /// <summary>Нажаты клавиши мута Discord. Сами клавиши проходят дальше как обычно.</summary>
        public Action<int> DiscordKey;

        public KnobHook(Settings s, SpotifyService sp)
        {
            settings = s; spotify = sp;
            proc = OnKey; // ссылка в поле, чтобы делегат не собрал сборщик мусора
        }

        public void Start()
        {
            var t = new Thread(delegate()
            {
                Install();
                // Windows может молча снять перехват (сон, долгая нагрузка), поэтому ставим его заново.
                var timer = new System.Windows.Forms.Timer { Interval = 30000 };
                timer.Tick += delegate { Install(); };
                timer.Start();
                System.Windows.Forms.Application.Run();
            });
            t.IsBackground = true;
            t.Name = "knob";
            t.Priority = ThreadPriority.Highest;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        void Install()
        {
            var fresh = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0);
            if (fresh == IntPtr.Zero) return;
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            hook = fresh;
        }

        IntPtr OnKey(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0)
            {
                int vk = Marshal.ReadInt32(l);
                bool down = ((int)w & 1) == 0;
                if (vk >= Mute && vk <= Up && Handle(vk, down)) return (IntPtr)1;
                if (vk == DiscordService.KeyDeafen) Notify(vk, down, ref deafenDown);
                else if (vk == DiscordService.KeyMute) Notify(vk, down, ref muteDown);
            }
            return CallNextHookEx(hook, code, w, l);
        }

        void Notify(int vk, bool down, ref bool held)
        {
            if (down && !held && DiscordKey != null) DiscordKey(vk);
            held = down;
        }

        bool Handle(int vk, bool down)
        {
            int i = vk - Mute;
            if (!down) { bool was = swallowed[i]; swallowed[i] = false; return was; }

            // Ctrl + крутилка всегда меняет общую громкость.
            bool take = settings.KnobEnabled && (GetAsyncKeyState(Ctrl) & 0x8000) == 0
                && (spotify.Running || !settings.FallbackToSystem);
            if (!take) return false;

            bool repeat = swallowed[i];
            swallowed[i] = true;
            if (vk == Up) spotify.Turn(settings.Step);
            else if (vk == Down) spotify.Turn(-settings.Step);
            else if (!repeat) Press();
            return true;
        }

        // Ждём, не последует ли ещё одно нажатие: 1 = пауза, 2 = следующий трек, 3 = предыдущий.
        const int PressGapMs = 380;
        readonly object pressLock = new object();
        Timer pressTimer;
        int presses;

        public void Press()
        {
            if (settings.Press == PressAction.Mute) { spotify.ToggleMute(); return; }
            lock (pressLock)
            {
                if (pressTimer == null) pressTimer = new Timer(delegate { FinishPresses(); });
                presses++;
                pressTimer.Change(presses >= 3 ? 0 : PressGapMs, Timeout.Infinite);
            }
        }

        void FinishPresses()
        {
            int n;
            lock (pressLock) { n = presses; presses = 0; }
            if (n == 1) spotify.PlayPause();
            else if (n == 2) spotify.Next();
            else if (n >= 3) spotify.Previous();
        }
    }
}
