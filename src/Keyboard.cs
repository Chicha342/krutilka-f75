using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Krutilka
{
    public class KeyboardException : Exception
    {
        public KeyboardException(string m) : base(m) { }
    }

    /// <summary>Снимок настроек, прочитанных с клавиатуры.</summary>
    public class KeyboardState
    {
        public byte[] Led;      // 128 байт: эффекты и настройки
        public byte[] Palette;  // 512 байт: по 7 цветов на эффект
        public byte[] Keys;     // 378 байт: R[126] G[126] B[126]
        public bool Radio;      // прочитано по радио
    }

    /// <summary>
    /// Протокол AULA F75 по кабелю (258A:010C). Обмен по радио устроен иначе и живёт в F75Radio:
    /// смешивать их блоки настроек нельзя.
    /// </summary>
    public static class F75
    {
        public const int OffEffect = 10, OffWinLock = 15, OffSide = 18, OffSleep = 24, OffKnob = 26;
        public const int LedLen = 128, PaletteLen = 512, KeysLen = 378, Matrix = 126;
        public const int PaletteEditable = 23 * 21;
        const int ReportLen = 520, SettleMs = 400;

        public static int SlotOffset(int effect) { return 58 + 2 * (effect - 1); }

        static bool LedOffsetAllowed(int i)
        {
            return i == OffEffect || i == OffWinLock || i == OffSide || i == OffSleep || i == OffKnob
                || (i >= 58 && i < 126);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string n, uint a, uint s, IntPtr p, uint d, uint f, IntPtr t);
        [DllImport("hid.dll", SetLastError = true)]
        static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int n);
        [DllImport("hid.dll", SetLastError = true)]
        static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int n);
        [DllImport("hid.dll")]
        static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")]
        static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")]
        static extern int HidP_GetCaps(IntPtr p, [Out] ushort[] caps);
        [DllImport("hid.dll")]
        static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_Interface_List_SizeW(out int len, ref Guid g, string id, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_Interface_ListW(ref Guid g, string id, [Out] char[] buf, int len, int flags);
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int vk);

        static SafeFileHandle OpenPath(string path, uint access)
        {
            return CreateFile(path, access, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        }

        static List<string> HidPaths()
        {
            var res = new List<string>();
            Guid g; HidD_GetHidGuid(out g);
            int len;
            if (CM_Get_Device_Interface_List_SizeW(out len, ref g, null, 0) != 0 || len < 2) return res;
            var buf = new char[len];
            if (CM_Get_Device_Interface_ListW(ref g, null, buf, len, 0) != 0) return res;
            res.AddRange(new string(buf).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries));
            return res;
        }

        /// <summary>Путь к настроечному интерфейсу или null, если кабель не подключён.</summary>
        public static string Find()
        {
            foreach (var p in HidPaths())
            {
                if (p.IndexOf("vid_258a&pid_010c", StringComparison.OrdinalIgnoreCase) < 0) continue;
                using (var h = OpenPath(p, 0))
                {
                    if (h.IsInvalid) continue;
                    IntPtr pre;
                    if (!HidD_GetPreparsedData(h, out pre)) continue;
                    var caps = new ushort[32];
                    HidP_GetCaps(pre, caps);
                    HidD_FreePreparsedData(pre);
                    if (caps[1] == 0xFF00 && caps[4] == ReportLen) return p;
                }
            }
            return null;
        }


        static byte[] Request(byte cmd, int len)
        {
            var b = new byte[ReportLen];
            b[0] = 6; b[1] = cmd; b[4] = 1; b[6] = (byte)len; b[7] = (byte)(len >> 8);
            return b;
        }

        // Во время обмена прошивка не должна обрабатывать нажатия, иначе клавиша может «залипнуть».
        static void WaitKeysReleased()
        {
            var end = Environment.TickCount + 5000;
            int quietSince = Environment.TickCount;
            while (true)
            {
                bool down = false;
                for (int vk = 8; vk < 255; vk++)
                    if ((GetAsyncKeyState(vk) & 0x8000) != 0) { down = true; break; }
                int now = Environment.TickCount;
                if (down) quietSince = now;
                if (now - quietSince >= 150) return;
                if (now - end > 0) throw new KeyboardException("Отпустите клавиши и повторите");
                Thread.Sleep(15);
            }
        }

        static byte[] Read(SafeFileHandle h, byte cmd, int len)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                WaitKeysReleased();
                if (HidD_SetFeature(h, Request(cmd, len), ReportLen))
                {
                    Thread.Sleep(20);
                    var r = new byte[ReportLen];
                    r[0] = 6;
                    if (HidD_GetFeature(h, r, ReportLen) && r[0] == 6 && r[1] == cmd)
                    {
                        var data = new byte[len];
                        Array.Copy(r, 8, data, 0, len);
                        return data;
                    }
                }
                Thread.Sleep(100);
            }
            throw new KeyboardException("Клавиатура не отвечает. Переподключите кабель");
        }

        static byte[] ReadLed(SafeFileHandle h)
        {
            var d = Read(h, 0x84, LedLen);
            if (d[126] != 0x5A || d[127] != 0xA5) throw new KeyboardException("Незнакомый формат настроек клавиатуры");
            return d;
        }

        static byte[] ReadPalette(SafeFileHandle h)
        {
            var d = Read(h, 0x8A, PaletteLen);
            if (d[506] != 0x5A || d[507] != 0xA5) throw new KeyboardException("Незнакомый формат палитры клавиатуры");
            return d;
        }

        static void Write(SafeFileHandle h, byte cmd, byte[] data)
        {
            WaitKeysReleased();
            var b = Request(cmd, data.Length);
            Array.Copy(data, 0, b, 8, data.Length);
            if (!HidD_SetFeature(h, b, ReportLen)) throw new KeyboardException("Не удалось записать настройки. Проверьте кабель");
            Thread.Sleep(SettleMs);
        }

        public static void Verify(byte[] want, byte[] got)
        {
            for (int i = 0; i < want.Length; i++)
                if (want[i] != got[i]) throw new KeyboardException("Клавиатура не приняла настройку, попробуйте ещё раз");
        }

        static SafeFileHandle Open()
        {
            var p = Find();
            if (p == null) throw new KeyboardException("Подключите клавиатуру кабелем");
            var h = OpenPath(p, 0xC0000000);
            if (h.IsInvalid) throw new KeyboardException("Клавиатура занята другой программой");
            return h;
        }

        public static KeyboardState ReadAll()
        {
            using (var h = Open())
                return new KeyboardState { Led = ReadLed(h), Palette = ReadPalette(h), Keys = Read(h, 0x86, KeysLen) };
        }

        public static void CheckAllowed(IDictionary<int, byte> led, IDictionary<int, byte> palette)
        {
            foreach (var kv in led)
                if (!LedOffsetAllowed(kv.Key)) throw new KeyboardException("Запись в неизвестную настройку запрещена");
            foreach (var kv in palette)
                if (kv.Key < 21 || kv.Key >= PaletteEditable) throw new KeyboardException("Запись в неизвестную настройку запрещена");
        }

        public static KeyboardState Apply(IDictionary<int, byte> led, IDictionary<int, byte> palette, byte[] keys)
        {
            CheckAllowed(led, palette);
            using (var h = Open())
            {
                var curLed = ReadLed(h);
                var curPal = ReadPalette(h);
                var curKeys = Read(h, 0x86, KeysLen);

                if (keys != null && !Same(keys, curKeys))
                {
                    Write(h, 0x06, keys);
                    curKeys = Read(h, 0x86, KeysLen);
                    Verify(keys, curKeys);
                }

                bool resendLed = false;
                var pal = (byte[])curPal.Clone();
                foreach (var kv in palette) pal[kv.Key] = kv.Value;
                if (!Same(pal, curPal))
                {
                    Write(h, 0x0A, pal);
                    curPal = ReadPalette(h);
                    Verify(pal, curPal);
                    resendLed = true;
                }

                var l = (byte[])curLed.Clone();
                foreach (var kv in led) l[kv.Key] = kv.Value;
                if (resendLed || !Same(l, curLed))
                {
                    Write(h, 0x04, l);
                    curLed = ReadLed(h);
                    Verify(l, curLed);
                }
                return new KeyboardState { Led = curLed, Palette = curPal, Keys = curKeys };
            }
        }

        public static bool Same(byte[] a, byte[] b)
        {
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }

    /// <summary>Весь обмен с клавиатурой, по кабелю и по радио, идёт через один фоновый поток.</summary>
    public class KeyboardService
    {
        const int BatteryMs = 300000;
        readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
        readonly F75Radio radio = new F75Radio();
        LinkKind link;
        bool online, asleep, loaded, linkSeen;
        int askedAt, batteryAt, loadAt;
        /// <summary>Открыто окно программы. Без него лишний раз клавиатуру по радио не читаем.</summary>
        public volatile bool Wanted;
        bool everLoaded;
        DateTime readAt;
        DeviceInfo sent;

        public event Action<KeyboardState> Loaded;
        public event Action<DeviceInfo> Changed;
        public event Action<string> Failed;
        public event Action Saved;

        public void Start() { new Thread(Loop) { IsBackground = true, Name = "keyboard" }.Start(); }

        void Loop()
        {
            while (true)
            {
                Action a;
                Guard(Watch);
                if (queue.TryTake(out a, 1500)) Guard(a);
            }
        }

        static bool Passed(int at, int ms) { return at == 0 || Environment.TickCount - at > ms; }

        void Watch()
        {
            var paths = Hid.Paths();
            bool cable = F75.Find() != null, dongle = radio.Open(paths), bluetooth = false;
            foreach (var p in paths) if (p.Contains("3554") && p.Contains("pid") && p.Contains("fa07")) bluetooth = true;

            bool air = !cable && link == LinkKind.Radio && online;
            if (cable) air = false;
            else if (dongle)
            {
                bool? told = radio.TakePushed();
                if (told != null) air = told.Value;
                if (Passed(askedAt, 3000)) { askedAt = Environment.TickCount; air = radio.Online() ?? air; }
            }
            else air = false;

            var now = cable ? LinkKind.Cable : air ? LinkKind.Radio : bluetooth ? LinkKind.Bluetooth : dongle ? LinkKind.Radio : LinkKind.None;
            bool on = cable || air || bluetooth;
            if (now != link || on != online || !linkSeen)
            {
                asleep = online && !on && dongle && Activity.KeysIdle;
                if (on) asleep = false;
                link = now; online = on; linkSeen = true;
                loaded = false; loadAt = 0; batteryAt = 0;
                Publish();
            }

            if (online && link == LinkKind.Radio && Passed(batteryAt, radio.Percent < 0 ? 15000 : BatteryMs))
            {
                batteryAt = Environment.TickCount;
                if (radio.ReadBattery()) { readAt = DateTime.Now; Publish(); }
                else batteryAt -= BatteryMs - 30000; // мешали нажатия: повторим скоро
            }
            if (online && link != LinkKind.Bluetooth && !loaded && (Wanted || !everLoaded || link == LinkKind.Cable) && Passed(loadAt, 10000)) { loadAt = Environment.TickCount; Load(); }
        }

        void Publish()
        {
            var d = new DeviceInfo
            {
                Kind = DeviceKind.Keyboard, Name = "AULA F75", Online = online, Asleep = asleep, Link = link,
                Percent = link == LinkKind.Radio ? radio.Percent : -1, Charging = link == LinkKind.Radio && radio.Charging, ReadAt = readAt
            };
            if (d.Same(sent)) return;
            sent = d;
            Raise(Changed, d);
        }

        void Load()
        {
            var s = link == LinkKind.Cable ? F75.ReadAll() : radio.ReadAll();
            Backup(s);
            loaded = everLoaded = true;
            Raise(Loaded, s);
        }

        // Самые первые прочитанные настройки сохраняются, чтобы к ним можно было вернуться.
        // Радио и кабель хранят их по-разному, поэтому и копии разные.
        static void Backup(KeyboardState s)
        {
            try
            {
                var f = Path.Combine(Settings.Folder, s.Radio ? "keyboard-original-radio.txt" : "keyboard-original.txt");
                if (File.Exists(f)) return;
                Directory.CreateDirectory(Settings.Folder);
                File.WriteAllLines(f, new[] { BitConverter.ToString(s.Led), BitConverter.ToString(s.Palette), BitConverter.ToString(s.Keys) });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        void Guard(Action a)
        {
            try { a(); }
            catch (KeyboardException e) { Raise(Failed, e.Message); }
            catch (Exception e) { Raise(Failed, "Ошибка обмена с клавиатурой: " + e.Message); }
        }

        static void Raise<T>(Action<T> ev, T arg) { if (ev != null) ev(arg); }

        /// <summary>Перечитать настройки: их могли поменять кнопками на самой клавиатуре.</summary>
        public void Reload() { queue.Add(delegate { if (online && link != LinkKind.Bluetooth) Load(); }); }

        public void Apply(Dictionary<int, byte> led, Dictionary<int, byte> palette, byte[] keys)
        {
            queue.Add(delegate
            {
                try
                {
                    if (F75.Find() != null) F75.Apply(led, palette, keys);
                    else if (link == LinkKind.Radio && online) radio.Apply(led, palette, keys);
                    else throw new KeyboardException("Клавиатура не на связи, настройка не сохранена");
                }
                catch (KeyboardException)
                {
                    loaded = false; loadAt = Environment.TickCount; // чуть позже покажем, что в клавиатуре на самом деле
                    throw;
                }
                if (Saved != null) Saved();
            });
        }
    }
}