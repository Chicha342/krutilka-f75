using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace Krutilka
{
    /// <summary>
    /// Мышь Logitech через приёмник LIGHTSPEED, протокол HID++ 2.0.
    /// Все вызовы, кроме Received, идут из одного потока DeviceWatch.
    /// </summary>
    public class LogitechMouse : IDisposable
    {
        const byte Device = 1, Me = 0xB;             // номер мыши у приёмника и наша метка в запросах
        const int FeatName = 0x0005, FeatBattery = 0x1000, FeatDpi = 0x2201;

        HidPipe shortPipe, longPipe;
        readonly Dictionary<int, byte> features = new Dictionary<int, byte>();
        readonly object gate = new object();
        byte[] waiting, answer;
        bool failed;
        volatile int link = -1;                      // -1 неизвестно, 0 нет связи, 1 есть
        volatile bool batteryChanged;

        public string Name { get; private set; }
        public int Percent { get; private set; }     // -1, пока не прочитан
        public bool Charging { get; private set; }
        public int Dpi { get; private set; }         // 0, пока не прочитан
        public int DpiMin { get; private set; }
        public int DpiMax { get; private set; }
        public int DpiStep { get; private set; }

        public LogitechMouse() { Name = "Мышь Logitech"; Percent = -1; DpiMin = 200; DpiMax = 12000; DpiStep = 50; }

        public bool Present { get { return longPipe != null && !longPipe.Closed; } }
        /// <summary>Последнее, что приёмник сообщил о связи: null, если ещё неизвестно.</summary>
        public bool? Linked { get { int l = link; return l < 0 ? (bool?)null : l == 1; } }
        public bool TakeBatteryChanged() { bool b = batteryChanged; batteryChanged = false; return b; }

        public bool Open(List<string> paths)
        {
            if (Present) return true;
            Close();
            string s = null, l = null;
            foreach (var p in paths)
            {
                if (!p.Contains("vid_046d")) continue;
                if (l == null && Hid.Is(p, 0xFF00, 2, 20)) l = p;
                else if (s == null && Hid.Is(p, 0xFF00, 1, 7)) s = p;
            }
            if (l == null || s == null) return false;
            longPipe = HidPipe.Open(l, 20, Received);
            shortPipe = HidPipe.Open(s, 7, Received);
            if (longPipe == null || shortPipe == null) { Close(); return false; }
            // Просим приёмник сообщать, когда мышь появляется и пропадает.
            shortPipe.Write(new byte[] { 0x10, 0xFF, 0x80, 0x00, 0x00, 0x01, 0x00 });
            return true;
        }

        void Close()
        {
            if (longPipe != null) longPipe.Dispose();
            if (shortPipe != null) shortPipe.Dispose();
            longPipe = shortPipe = null;
            features.Clear();
            link = -1; Percent = -1; Dpi = 0;
        }

        public void Dispose() { Close(); }

        void Received(byte[] r)
        {
            if (r[1] != Device) return;
            if (r[0] == 0x10 && r[2] == 0x41) { link = (r[4] & 0x40) == 0 ? 1 : 0; return; }
            lock (gate)
            {
                byte battery;
                if (r[0] == 0x11 && features.TryGetValue(FeatBattery, out battery) && r[2] == battery && r[3] == 0) batteryChanged = true;
                if (waiting == null) return;
                bool error = (r[2] == 0x8F || r[2] == 0xFF) && r[3] == waiting[2] && r[4] == waiting[3];
                if (!error && (r[0] != 0x11 || r[2] != waiting[2] || r[3] != waiting[3])) return;
                failed = error; answer = r; waiting = null;
                Monitor.PulseAll(gate);
            }
        }

        /// <summary>Ответ мыши (16 байт) или null, если она молчит или отказала.</summary>
        byte[] Ask(byte feature, byte function, params byte[] args)
        {
            if (!Present) return null;
            var q = new byte[20];
            q[0] = 0x11; q[1] = Device; q[2] = feature; q[3] = (byte)(function << 4 | Me);
            args.CopyTo(q, 4);
            lock (gate) { waiting = q; answer = null; failed = false; }
            bool sent = longPipe.Write(q);
            lock (gate)
            {
                int end = Environment.TickCount + 1200;
                while (sent && answer == null)
                {
                    int left = end - Environment.TickCount;
                    if (left <= 0 || !Monitor.Wait(gate, left)) break;
                }
                waiting = null;
                if (answer == null || failed) return null;
                var d = new byte[16];
                Array.Copy(answer, 4, d, 0, 16);
                return d;
            }
        }

        bool Feature(int id, out byte index)
        {
            lock (gate) if (features.TryGetValue(id, out index)) return index != 0;
            var r = Ask(0, 0, (byte)(id >> 8), (byte)id);
            if (r == null) { index = 0; return false; }
            index = r[0];
            lock (gate) features[id] = index;
            return index != 0;
        }

        /// <summary>Отвечает ли мышь прямо сейчас.</summary>
        public bool Ping()
        {
            var r = Ask(0, 1, 0, 0, 0x5A);
            bool ok = r != null && r[2] == 0x5A;
            if (ok) link = 1;
            return ok;
        }

        public void ReadName()
        {
            byte f;
            if (!Feature(FeatName, out f)) return;
            var n = Ask(f, 0);
            if (n == null) return;
            var s = new StringBuilder();
            for (int i = 0; i < n[0]; i += 16)
            {
                var part = Ask(f, 1, (byte)i);
                if (part == null) return;
                s.Append(Encoding.ASCII.GetString(part));
            }
            // «G304 Lightspeed Wireless Gaming Mouse» → «Logitech G304»
            var words = s.ToString().TrimEnd('\0').Split(' ');
            if (words[0].Length > 0) Name = "Logitech " + words[0];
        }

        public bool ReadBattery()
        {
            byte f;
            if (!Feature(FeatBattery, out f)) return false;
            var r = Ask(f, 0);
            if (r == null || r[0] == 0 || r[0] > 100) return false; // 0 = мышь пока не знает
            Percent = r[0];
            Charging = r[2] >= 1 && r[2] <= 4;
            return true;
        }

        public void ReadDpiRange()
        {
            byte f;
            if (!Feature(FeatDpi, out f)) return;
            var r = Ask(f, 1, 0);
            if (r == null) return;
            int min = 0, max = 0, step = 0;
            for (int i = 1; i + 1 < r.Length; i += 2)
            {
                int v = r[i] << 8 | r[i + 1];
                if (v == 0) break;
                if (v >> 13 == 7) step = v & 0x1FFF;
                else { if (min == 0) min = v; max = v; }
            }
            if (min == 0 || max <= min || step == 0) return;
            DpiMin = min; DpiMax = max; DpiStep = step;
        }

        public bool ReadDpi()
        {
            byte f;
            if (!Feature(FeatDpi, out f)) return false;
            var r = Ask(f, 2, 0);
            if (r == null) return false;
            Dpi = r[1] << 8 | r[2];
            return true;
        }

        /// <summary>Меняет DPI и перечитывает его у мыши. false, если она не приняла значение.</summary>
        public bool SetDpi(int dpi)
        {
            byte f;
            if (dpi < DpiMin || dpi > DpiMax || (dpi - DpiMin) % DpiStep != 0 || !Feature(FeatDpi, out f)) return false;
            if (Ask(f, 3, 0, (byte)(dpi >> 8), (byte)dpi) == null) return false;
            return ReadDpi() && Dpi == dpi;
        }
    }
}
