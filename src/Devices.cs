using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace Krutilka
{
    public enum DeviceKind { Keyboard, Mouse, Gamepad }
    public enum LinkKind { None, Cable, Radio, Bluetooth }

    /// <summary>Что известно об устройстве сейчас. Чего устройство не сообщило, того здесь нет.</summary>
    public class DeviceInfo
    {
        public DeviceKind Kind;
        public string Name;
        public LinkKind Link;
        public bool Online;
        public bool Asleep;          // приёмник на месте, устройство замолчало само после простоя
        public int Percent = -1;     // -1 = неизвестно
        public bool Rough;           // устройство сообщает заряд крупными ступенями
        public string Level = "";    // заряд словом, когда процентов нет
        public bool Charging;
        public DateTime ReadAt;

        public string LinkText
        {
            get
            {
                return Link == LinkKind.Cable ? "Кабель" : Link == LinkKind.Bluetooth ? "Bluetooth" :
                    Link == LinkKind.Radio ? (Kind == DeviceKind.Mouse ? "Радио LIGHTSPEED" : Kind == DeviceKind.Gamepad ? "Радиоадаптер Xbox" : "Радио 2,4 ГГц") : "";
            }
        }

        public string StateText { get { return Online ? LinkText : Asleep ? "Спит" : "Не на связи"; } }
        public string PercentText { get { return Percent < 0 ? Level : (Rough ? "≈" : "") + Percent + "%"; } }

        public bool Same(DeviceInfo o)
        {
            return o != null && Name == o.Name && Link == o.Link && Online == o.Online && Asleep == o.Asleep && Percent == o.Percent
                && Level == o.Level && Charging == o.Charging && ReadAt == o.ReadAt;
        }
    }

    /// <summary>Когда человек последний раз пользовался мышью и клавиатурой: так сон отличается от выключения.</summary>
    static class Activity
    {
        const int IdleMs = 45000;
        [StructLayout(LayoutKind.Sequential)] struct Pt { public int X, Y; }
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Pt p);
        static Pt last;
        public static volatile int MouseAt = Environment.TickCount, KeyAt = Environment.TickCount;

        public static void Sample()
        {
            Pt p;
            if (!GetCursorPos(out p) || p.X == last.X && p.Y == last.Y) return;
            last = p; MouseAt = Environment.TickCount;
        }
        public static bool Recent(int at, int ms) { return Environment.TickCount - at < ms; }
        public static bool MouseIdle { get { return !Recent(MouseAt, IdleMs); } }
        public static bool KeysIdle { get { return !Recent(KeyAt, IdleMs); } }
    }

    // ---------- джойстик ----------

    [Flags]
    public enum Pad
    {
        Up = 1, Down = 2, Left = 4, Right = 8, Menu = 0x10, View = 0x20, L3 = 0x40, R3 = 0x80,
        LB = 0x100, RB = 0x200, Guide = 0x400, A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000,
        LT = 0x10000, RT = 0x20000
    }

    public struct PadState
    {
        public Pad Buttons;
        public double LT, RT, LX, LY, RX, RY;        // курки 0..1, стики -1..1
    }

    public static class Gamepad
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Raw { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; public uint Pad; }

        // Функция №100 отличается от XInputGetState только тем, что сообщает и кнопку Xbox.
        [DllImport("xinput1_4.dll", EntryPoint = "#100")] static extern int XInputGetStateEx(int i, out Raw s);
        [DllImport("xinput1_4.dll")] static extern int XInputGetBatteryInformation(int i, byte type, byte[] info);

        static int slot;

        public static bool Read(out PadState s)
        {
            s = new PadState();
            Raw r;
            if (XInputGetStateEx(slot, out r) != 0)
            {
                int i = 0;
                while (i < 4 && XInputGetStateEx(i, out r) != 0) i++;
                if (i == 4) return false;
                slot = i;
            }
            s.Buttons = (Pad)r.Buttons;
            s.LT = r.LT / 255.0; s.RT = r.RT / 255.0;
            if (r.LT > 30) s.Buttons |= Pad.LT;
            if (r.RT > 30) s.Buttons |= Pad.RT;
            s.LX = Math.Max(-1, r.LX / 32767.0); s.LY = Math.Max(-1, r.LY / 32767.0);
            s.RX = Math.Max(-1, r.RX / 32767.0); s.RY = Math.Max(-1, r.RY / 32767.0);
            return true;
        }

        /// <summary>Путь к подключённому геймпаду или null.</summary>
        public static string Find(List<string> paths)
        {
            foreach (var p in paths) if (p.Contains("&ig_") && p.Contains("045e")) return p;
            return null;
        }

        public static LinkKind LinkOf(string path)
        {
            if (path.Contains("00001812-0000-1000-8000")) return LinkKind.Bluetooth;
            foreach (var id in Hid.Parents(path))
            {
                if (!id.StartsWith("USB\\VID_045E&PID_") || id.StartsWith("USB\\VID_045E&PID_02FF")) continue;
                foreach (var adapter in new[] { "02E6", "02FE", "091E", "0719", "0291" })
                    if (id.StartsWith("USB\\VID_045E&PID_" + adapter)) return LinkKind.Radio;
                return LinkKind.Cable;
            }
            return LinkKind.None;
        }

        /// <summary>Заряд словом: по кабелю и через адаптер геймпад сообщает только уровень.</summary>
        public static string Level()
        {
            var b = new byte[2];
            if (XInputGetBatteryInformation(slot, 0, b) != 0 || b[0] != 2 && b[0] != 3) return "";
            return new[] { "Почти пусто", "Низкий", "Средний", "Полный" }[Math.Min((int)b[1], 3)];
        }

        /// <summary>Заряд, прочитанный с самого геймпада по Bluetooth (не то, что запомнила Windows).</summary>
        public static int ReadBluetoothBattery(string path)
        {
            // …&rev_0523&3cfa064d3a40&ig_00…: адрес стоит перед ig_
            int end = path.IndexOf("&ig_", StringComparison.Ordinal);
            ulong address;
            if (end < 12 || !ulong.TryParse(path.Substring(end - 12, 12), System.Globalization.NumberStyles.HexNumber, null, out address)) return -1;
            using (var d = SpotifyService.Await(BluetoothLEDevice.FromBluetoothAddressAsync(address)))
            {
                if (d == null || d.ConnectionStatus != BluetoothConnectionStatus.Connected) return -1;
                var found = SpotifyService.Await(d.GetGattServicesForUuidAsync(GattServiceUuids.Battery, BluetoothCacheMode.Uncached));
                if (found.Status != GattCommunicationStatus.Success) return -1;
                int percent = -1;
                foreach (var service in found.Services)
                    using (service)
                    {
                        var chars = SpotifyService.Await(service.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel, BluetoothCacheMode.Uncached));
                        if (chars.Status != GattCommunicationStatus.Success) continue;
                        foreach (var c in chars.Characteristics)
                        {
                            var v = SpotifyService.Await(c.ReadValueAsync(BluetoothCacheMode.Uncached));
                            if (v.Status != GattCommunicationStatus.Success || v.Value.Length < 1) continue;
                            using (var r = DataReader.FromBuffer(v.Value)) percent = r.ReadByte();
                        }
                    }
                return percent <= 100 ? percent : -1;
            }
        }
    }

    /// <summary>Следит за мышью и джойстиком в одном фоновом потоке.</summary>
    public class DeviceWatch
    {
        const int BatteryMs = 300000;
        readonly LogitechMouse mouse = new LogitechMouse();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        DeviceInfo sentMouse, sentPad;
        int mouseBatteryAt, mousePingAt, padBatteryAt, dpiSent;
        bool mouseOnline, mouseAsleep, mouseKnown;
        DateTime mouseReadAt, padReadAt;
        string padPath; LinkKind padLink; int padPercent = -1; string padLevel = "";
        int wantDpi;                                 // 0 = менять не просили

        public event Action<DeviceInfo> Changed;
        /// <summary>DPI, минимум, максимум, шаг.</summary>
        public event Action<int, int, int, int> DpiChanged;
        public event Action<bool> DpiSaved;
        /// <summary>Открыта страница мыши: DPI читаем часто, чтобы видеть кнопку на самой мыши.</summary>
        public volatile bool WatchDpi;

        public void Start() { new Thread(Loop) { IsBackground = true, Name = "devices" }.Start(); }

        public void SetDpi(int dpi) { Interlocked.Exchange(ref wantDpi, dpi); wake.Set(); }

        void Loop()
        {
            while (true)
            {
                Activity.Sample();
                var paths = Hid.Paths();
                PollMouse(paths);
                PollPad(paths);
                wake.WaitOne(1000);
            }
        }

        static bool Due(ref int at, int ms, bool force)
        {
            int now = Environment.TickCount;
            if (!force && at != 0 && now - at < ms) return false;
            at = now == 0 ? 1 : now;
            return true;
        }

        void PollMouse(List<string> paths)
        {
            bool present = mouse.Open(paths), was = mouseOnline, first = false;
            if (!present) { mouseOnline = false; mouseAsleep = false; mouseKnown = false; }
            else
            {
                bool? linked = mouse.Linked;
                if (linked == false) mouseOnline = false;
                else if (linked == true && mouseKnown) mouseOnline = true;
                // Пинг не шлём спящей мыши: проверяем при старте и когда курсор задвигался.
                if (!mouseKnown || !mouseOnline && Activity.Recent(Activity.MouseAt, 2000))
                    if (Due(ref mousePingAt, 3000, !mouseKnown)) { mouseOnline = mouse.Ping(); mouseKnown = true; }
                if (was && !mouseOnline) mouseAsleep = Activity.MouseIdle;
                if (mouseOnline) mouseAsleep = false;
                first = mouseOnline && !was;
            }

            if (mouseOnline)
            {
                if (first && mouse.Dpi == 0) { mouse.ReadName(); mouse.ReadDpiRange(); }
                // Опрашиваем только пока мышью пользуются, чтобы не мешать ей уснуть.
                bool active = Activity.Recent(Activity.MouseAt, 10000);
                if (first || mouse.TakeBatteryChanged() || active && Environment.TickCount - mouseBatteryAt > BatteryMs)
                    if (Due(ref mouseBatteryAt, 0, true) && mouse.ReadBattery()) mouseReadAt = DateTime.Now;

                int want = Interlocked.Exchange(ref wantDpi, 0);
                if (want > 0) { bool ok = mouse.SetDpi(want); if (DpiSaved != null) DpiSaved(ok); dpiSent = 0; }
                else if (first || WatchDpi && active) mouse.ReadDpi();
                if (mouse.Dpi > 0 && mouse.Dpi != dpiSent)
                {
                    dpiSent = mouse.Dpi;
                    if (DpiChanged != null) DpiChanged(mouse.Dpi, mouse.DpiMin, mouse.DpiMax, mouse.DpiStep);
                }
            }
            else if (Interlocked.Exchange(ref wantDpi, 0) > 0 && DpiSaved != null) DpiSaved(false);

            Send(ref sentMouse, new DeviceInfo
            {
                Kind = DeviceKind.Mouse, Name = mouse.Name, Online = mouseOnline, Asleep = mouseAsleep, Link = present ? LinkKind.Radio : LinkKind.None,
                Percent = present ? mouse.Percent : -1, Rough = true, Charging = mouse.Charging, ReadAt = mouseReadAt
            });
        }

        void PollPad(List<string> paths)
        {
            var path = Gamepad.Find(paths);
            if (path != padPath)
            {
                padPath = path; padPercent = -1; padLevel = ""; padBatteryAt = 0;
                padLink = path == null ? LinkKind.None : Gamepad.LinkOf(path);
            }
            if (path != null && Due(ref padBatteryAt, padPercent < 0 && padLink == LinkKind.Bluetooth ? 10000 : 60000, false))
            {
                if (padLink == LinkKind.Bluetooth)
                {
                    try { int p = Gamepad.ReadBluetoothBattery(path); if (p >= 0) { padPercent = p; padReadAt = DateTime.Now; } }
                    catch (TimeoutException) { }
                    catch (COMException) { }              // связь пропала во время чтения
                    catch (ObjectDisposedException) { }
                    catch (UnauthorizedAccessException) { }
                }
                PadState s;
                if (padPercent < 0 && Gamepad.Read(out s)) { padLevel = Gamepad.Level(); padReadAt = DateTime.Now; }
            }
            Send(ref sentPad, new DeviceInfo
            {
                Kind = DeviceKind.Gamepad, Name = "Xbox Wireless Controller", Online = path != null, Link = padLink,
                Percent = padPercent, Level = padLevel, ReadAt = padReadAt
            });
        }

        void Send(ref DeviceInfo sent, DeviceInfo now)
        {
            if (now.Same(sent)) return;
            sent = now;
            if (Changed != null) Changed(now);
        }
    }
}
