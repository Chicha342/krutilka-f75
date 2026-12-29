using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Krutilka
{
    /// <summary>
    /// AULA F75 через приёмник 2.4G (3554:FA09): отчёт 0x13, 20 байт, контрольная сумма в конце.
    /// Блок настроек по радио отличается от кабельного. Чужая F75 перестала печатать после того,
    /// как в неё записали кабельный блок. Поэтому здесь всегда читается радиоблок самой клавиатуры,
    /// в нём меняются только известные байты, а результат перечитывается.
    /// </summary>
    public class F75Radio : IDisposable
    {
        const byte ReadLedCmd = 0x44, WriteLedCmd = 0x04, ReadKeysCmd = 0x42, WriteKeysCmd = 0x02, ReadPalCmd = 0x49, WritePalCmd = 0x09;
        const int Chunk = 14, PaletteLen = 490;

        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

        HidPipe pipe;
        readonly object gate = new object();
        readonly Queue<byte[]> inbox = new Queue<byte[]>();
        volatile int pushed = -1;                    // 1 / 0: клавиатура сама сообщила, что появилась / пропала

        public bool Present { get { return pipe != null && !pipe.Closed; } }
        public int Percent { get; private set; }
        public bool Charging { get; private set; }

        public F75Radio() { Percent = -1; }

        public bool Open(List<string> paths)
        {
            if (Present) return true;
            Dispose();
            foreach (var p in paths)
                if (p.Contains("vid_3554&pid_fa09") && Hid.Is(p, 0xFF02, 2, 20)) { pipe = HidPipe.Open(p, 20, Received); break; }
            return pipe != null;
        }

        public void Dispose() { if (pipe != null) pipe.Dispose(); pipe = null; Percent = -1; pushed = -1; }

        static byte Sum(byte[] b) { int s = 0; for (int i = 0; i < 19; i++) s += b[i]; return (byte)s; }

        void Received(byte[] r)
        {
            if (r[0] != 0x13 || (r[4] & 15) > Chunk || r[19] != Sum(r)) return;
            if (r[1] == 0x0A && r[5] == 2) pushed = r[6] == 1 ? 1 : 0;
            lock (gate) { inbox.Enqueue(r); if (inbox.Count > 300) inbox.Dequeue(); Monitor.PulseAll(gate); }
        }

        /// <summary>Сообщение клавиатуры о появлении или пропаже, если оно пришло.</summary>
        public bool? TakePushed() { int p = pushed; pushed = -1; return p < 0 ? (bool?)null : p == 1; }

        byte[] Next(int ms)
        {
            lock (gate)
            {
                int end = Environment.TickCount + ms;
                while (inbox.Count == 0)
                {
                    int left = end - Environment.TickCount;
                    if (left <= 0 || !Monitor.Wait(gate, left)) return inbox.Count > 0 ? inbox.Dequeue() : null;
                }
                return inbox.Dequeue();
            }
        }

        void Drain() { lock (gate) inbox.Clear(); }

        /// <summary>
        /// Пока клавиатура отвечает на запрос, она может потерять отпускание клавиши.
        /// Ждём, пока все клавиши отпущены 400 мс подряд.
        /// </summary>
        static bool Quiet(int timeout)
        {
            int start = Environment.TickCount, since = start;
            while (true)
            {
                int now = Environment.TickCount;
                for (int vk = 8; vk < 255; vk++) if ((GetAsyncKeyState(vk) & 0x8000) != 0) { since = now; break; }
                if (now - since >= 400) return true;
                if (now - start > timeout) return false;
                Thread.Sleep(15);
            }
        }

        static byte[] Packet(byte cmd, int count, int index, byte[] data, int offset, int length)
        {
            var b = new byte[20];
            b[0] = 0x13; b[1] = cmd; b[2] = (byte)count; b[3] = (byte)index; b[4] = (byte)length;
            if (length > 0) Array.Copy(data, offset, b, 5, length);
            b[19] = Sum(b);
            return b;
        }

        byte[] Single(byte cmd, int wait)
        {
            Drain();
            if (!Present || !pipe.Write(Packet(cmd, 1, 0, null, 0, 0))) return null;
            int end = Environment.TickCount + wait;
            while (true)
            {
                int left = end - Environment.TickCount;
                var r = left > 0 ? Next(left) : null;
                if (r == null) return null;
                if (r[1] == cmd && (r[2] & 0x80) == 0) return r;
            }
        }

        /// <summary>На связи ли клавиатура. Отвечает сам приёмник, клавиатуру это не будит.</summary>
        public bool? Online()
        {
            var r = Single(0x07, 400);
            return r == null ? (bool?)null : r[5] == 1;
        }

        public bool ReadBattery()
        {
            if (!Quiet(1500)) return false;
            var r = Single(0x4A, 700);
            if (r == null || r[5] == 0 || r[5] > 100) return false;
            Percent = r[5];
            Charging = (r[6] & 0x10) != 0;
            return true;
        }

        // ---------- настройки ----------

        const int QuietMs = 15000; // сколько ждать паузы в наборе текста: при нажатых клавишах ничего не отправляем

        static KeyboardException Lost() { return new KeyboardException("Клавиатура не отвечает по радио. Нажмите любую клавишу и повторите"); }

        /// <summary>Таблица приходит кусками по 14 байт; потерянные куски добираются повторными запросами.</summary>
        byte[] Read(byte cmd, int length)
        {
            var data = new byte[length];
            var have = new bool[(length + Chunk - 1) / Chunk];
            int missing = have.Length;
            for (int attempt = 0; attempt < 6 && missing > 0; attempt++)
            {
                if (!Quiet(QuietMs)) throw new KeyboardException("Отпустите клавиши и повторите");
                Drain();
                if (!Present || !pipe.Write(Packet(cmd, 1, 0, null, 0, 0))) throw Lost();
                byte[] r;
                while (missing > 0 && (r = Next(350)) != null)
                {
                    int i = r[3], n = r[4] & 15;
                    if (r[1] != cmd || (r[2] & 0x80) != 0 || i >= have.Length || have[i]) continue;
                    if (n != Math.Min(Chunk, length - i * Chunk) && i < have.Length - 1) continue;
                    Array.Copy(r, 5, data, i * Chunk, Math.Min(n, length - i * Chunk));
                    have[i] = true; missing--;
                }
            }
            if (missing > 0) throw Lost();
            return data;
        }

        /// <summary>Каждый пакет клавиатура возвращает как подтверждение; следующий уходит только после него.</summary>
        void Write(byte cmd, byte[] data)
        {
            if (!Quiet(QuietMs)) throw new KeyboardException("Отпустите клавиши и повторите");
            int count = (data.Length + Chunk - 1) / Chunk;
            for (int i = 0; i < count; i++)
            {
                var p = Packet(cmd, count, i, data, i * Chunk, Math.Min(Chunk, data.Length - i * Chunk));
                bool ok = false;
                for (int attempt = 0; attempt < 5 && !ok; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(100 * attempt);
                    Drain();
                    if (!Present || !pipe.Write(p)) throw Lost();
                    int end = Environment.TickCount + 400, left;
                    while (!ok && (left = end - Environment.TickCount) > 0)
                    {
                        var r = Next(left);
                        ok = r != null && r[1] == cmd && r[2] == count && r[3] == i;
                    }
                }
                if (!ok) throw Lost();
                Thread.Sleep(15);
            }
            Thread.Sleep(500); // клавиатура сохраняет
        }

        // Два одинаковых чтения подряд: по искажённому блоку ничего не пишем.
        byte[] ReadLed()
        {
            var a = Read(ReadLedCmd, F75.LedLen);
            if (a[126] != 0x5A || a[127] != 0xA5) throw new KeyboardException("Незнакомый формат настроек клавиатуры");
            return a;
        }

        byte[] ReadPalette()
        {
            var full = new byte[F75.PaletteLen];
            Read(ReadPalCmd, PaletteLen).CopyTo(full, 0);
            return full;
        }

        public KeyboardState ReadAll()
        {
            return new KeyboardState { Led = ReadLed(), Palette = ReadPalette(), Keys = Read(ReadKeysCmd, F75.KeysLen), Radio = true };
        }

        public void Apply(IDictionary<int, byte> led, IDictionary<int, byte> palette, byte[] keys)
        {
            F75.CheckAllowed(led, palette);
            if (keys != null && !F75.Same(keys, Read(ReadKeysCmd, F75.KeysLen)))
            {
                Write(WriteKeysCmd, keys);
                F75.Verify(keys, Read(ReadKeysCmd, F75.KeysLen));
            }
            if (palette.Count > 0)
            {
                var cur = Read(ReadPalCmd, PaletteLen);
                var want = (byte[])cur.Clone();
                foreach (var kv in palette) want[kv.Key] = kv.Value;
                if (!F75.Same(want, cur)) { Write(WritePalCmd, want); F75.Verify(want, Read(ReadPalCmd, PaletteLen)); }
            }
            if (led.Count > 0)
            {
                var cur = ReadLed();
                if (!F75.Same(cur, ReadLed())) throw new KeyboardException("Связь нестабильна, ничего не записано. Повторите ближе к приёмнику");
                if (cur[14] != 1) throw new KeyboardException("Незнакомый формат настроек по радио, ничего не записано");
                var want = (byte[])cur.Clone();
                foreach (var kv in led) want[kv.Key] = kv.Value;
                if (!F75.Same(want, cur)) { Write(WriteLedCmd, want); F75.Verify(want, ReadLed()); }
            }
        }
    }
}
