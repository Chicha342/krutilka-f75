using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Krutilka
{
    /// <summary>Поиск HID-устройств и обмен отчётами.</summary>
    public static class Hid
    {
        [StructLayout(LayoutKind.Sequential)]
        struct PropKey { public Guid Id; public int Pid; public PropKey(string g, int p) { Id = new Guid(g); Pid = p; } }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string n, uint a, uint s, IntPtr p, uint d, uint f, IntPtr t);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, [Out] ushort[] caps);
        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_Interface_List_SizeW(out int len, ref Guid g, string id, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_Interface_ListW(ref Guid g, string id, [Out] char[] buf, int len, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_Interface_PropertyW(string path, ref PropKey key, out int type, byte[] buf, ref int size, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Locate_DevNodeW(out int node, string id, int flags);
        [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out int parent, int node, int flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        static extern int CM_Get_Device_IDW(int node, StringBuilder buf, int len, int flags);

        /// <summary>Пути всех подключённых HID-интерфейсов строчными буквами.</summary>
        public static List<string> Paths()
        {
            var res = new List<string>();
            Guid g; HidD_GetHidGuid(out g);
            int len;
            if (CM_Get_Device_Interface_List_SizeW(out len, ref g, null, 0) != 0 || len < 2) return res;
            var buf = new char[len];
            if (CM_Get_Device_Interface_ListW(ref g, null, buf, len, 0) != 0) return res;
            foreach (var p in new string(buf).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries)) res.Add(p.ToLowerInvariant());
            return res;
        }

        /// <summary>Совпадает ли страница, назначение и длина входного отчёта.</summary>
        public static bool Is(string path, int usagePage, int usage, int inputLength)
        {
            using (var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                IntPtr pre;
                if (h.IsInvalid || !HidD_GetPreparsedData(h, out pre)) return false;
                var caps = new ushort[32];
                HidP_GetCaps(pre, caps);
                HidD_FreePreparsedData(pre);
                return caps[1] == usagePage && caps[0] == usage && caps[2] == inputLength;
            }
        }

        /// <summary>Идентификаторы родителей устройства, от ближнего к дальнему.</summary>
        public static List<string> Parents(string path)
        {
            var res = new List<string>();
            var key = new PropKey("78c34fc8-104a-4aca-9ea4-524d52996e57", 256); // DEVPKEY_Device_InstanceId
            var buf = new byte[1024]; int size = buf.Length, type, node;
            if (CM_Get_Device_Interface_PropertyW(path, ref key, out type, buf, ref size, 0) != 0) return res;
            if (CM_Locate_DevNodeW(out node, Encoding.Unicode.GetString(buf, 0, size).TrimEnd('\0'), 0) != 0) return res;
            var id = new StringBuilder(400);
            while (res.Count < 8 && CM_Get_Parent(out node, node, 0) == 0 && CM_Get_Device_IDW(node, id, id.Capacity, 0) == 0)
                res.Add(id.ToString().ToUpperInvariant());
            return res;
        }

        public static FileStream Open(string path, int reportLength)
        {
            var h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
            if (h.IsInvalid) { h.Dispose(); return null; }
            return new FileStream(h, FileAccess.ReadWrite, reportLength, true);
        }
    }

    /// <summary>Открытый HID-интерфейс: пишет отчёты и отдаёт всё, что пришло.</summary>
    public class HidPipe : IDisposable
    {
        readonly FileStream file;
        readonly int length;
        public readonly string Path;
        public volatile bool Closed;

        HidPipe(string path, FileStream f, int len, Action<byte[]> received)
        {
            Path = path; file = f; length = len;
            new Thread(delegate() { Loop(received); }) { IsBackground = true, Name = "hid" }.Start();
        }

        public static HidPipe Open(string path, int length, Action<byte[]> received)
        {
            var f = Hid.Open(path, length);
            return f == null ? null : new HidPipe(path, f, length, received);
        }

        void Loop(Action<byte[]> received)
        {
            try
            {
                while (true)
                {
                    var b = new byte[length];
                    if (file.Read(b, 0, length) == 0) break;
                    received(b);
                }
            }
            catch (IOException) { }                 // приёмник вынули
            catch (ObjectDisposedException) { }
            catch (OperationCanceledException) { }
            catch (UnauthorizedAccessException) { }
            Closed = true;
        }

        public bool Write(byte[] report)
        {
            try { file.Write(report, 0, report.Length); file.Flush(); return true; }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (OperationCanceledException) { }
            catch (UnauthorizedAccessException) { }
            return false;
        }

        public void Dispose() { Closed = true; file.Dispose(); }
    }
}
