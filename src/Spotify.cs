using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Krutilka
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int stateMask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int Item(int i, out IMMDevice d);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int ctx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr a, int b, out IntPtr c);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr a, int b, out IntPtr c);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator e);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int n);
        [PreserveSig] int GetSession(int i, out IAudioSessionControl2 s);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int s);
        [PreserveSig] int GetDisplayName(out IntPtr s);
        [PreserveSig] int SetDisplayName(IntPtr s, IntPtr ctx);
        [PreserveSig] int GetIconPath(out IntPtr s);
        [PreserveSig] int SetIconPath(IntPtr s, IntPtr ctx);
        [PreserveSig] int GetGroupingParam(out Guid g);
        [PreserveSig] int SetGroupingParam(IntPtr g, IntPtr ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int GetSessionIdentifier(out IntPtr s);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr s);
        [PreserveSig] int GetProcessId(out int pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float v, ref Guid ctx);
        [PreserveSig] int GetMasterVolume(out float v);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool m, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool m);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float v);
    }

    public class SpotifyState
    {
        public bool Running;     // процесс запущен
        public bool HasSound;    // есть звуковая сессия, громкость можно менять
        public int Volume;       // 0..100
        public bool Muted;
        public string Track = "";
        public string Artist = "";
        public CoverArt Cover = CoverArt.Empty;
    }

    /// <summary>Громкость Spotify в микшере Windows. Остальные программы не затрагиваются.</summary>
    public class SpotifyService
    {
        readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
        readonly List<ISimpleAudioVolume> sessions = new List<ISimpleAudioVolume>();
        int sessionsAt;
        int pendingSteps;
        Guid ctx = Guid.Empty;
        SpotifyState last = new SpotifyState();
        GlobalSystemMediaTransportControlsSessionManager media;

        public volatile bool Running;
        public volatile bool FastPolling;
        /// <summary>Уровень звука Spotify прямо сейчас, 0..1. Измеряется, только пока видна карточка.</summary>
        public volatile float Level;
        readonly ManualResetEvent cardVisible = new ManualResetEvent(false);
        volatile bool cardShown;
        public bool CardVisible
        {
            set { cardShown = value; if (value) cardVisible.Set(); else cardVisible.Reset(); }
        }
        /// <summary>Второй аргумент true, если изменение вызвано крутилкой.</summary>
        public event Action<SpotifyState, bool> Changed;

        public void Start()
        {
            var t = new Thread(Loop) { IsBackground = true, Name = "spotify" };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
            var m = new Thread(Measure) { IsBackground = true, Name = "meter" };
            m.SetApartmentState(ApartmentState.MTA);
            m.Start();
        }

        void Measure()
        {
            while (true)
            {
                cardVisible.WaitOne();
                float max = 0;
                lock (sessions) // Refresh освобождает эти же объекты
                    Guard(delegate
                    {
                        foreach (var s in sessions)
                        {
                            float v;
                            if (((IAudioMeterInformation)s).GetPeakValue(out v) == 0) max = Math.Max(max, v);
                        }
                    });
                Level = max;
                Thread.Sleep(20);
            }
        }

        void Loop()
        {
            Guard(delegate { Refresh(true); Publish(false); });
            while (true)
            {
                Action a;
                if (queue.TryTake(out a, cardShown ? 500 : FastPolling ? 1000 : 3000)) Guard(a);
                else Guard(delegate { Refresh(true); Publish(false); });
            }
        }

        static void Guard(Action a)
        {
            // Устройства вывода и сам Spotify могут исчезнуть в любой момент; следующий опрос всё перечитает.
            try { a(); }
            catch (COMException) { }
            catch (InvalidCastException) { }
            catch (TimeoutException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        void Refresh(bool force) { lock (sessions) RefreshSessions(force); }

        void RefreshSessions(bool force)
        {
            if (!force && sessions.Count > 0 && Environment.TickCount - sessionsAt < 2000) return;
            sessionsAt = Environment.TickCount;
            foreach (var s in sessions) Marshal.ReleaseComObject(s);
            sessions.Clear();

            var pids = new HashSet<int>();
            foreach (var p in Process.GetProcessesByName("Spotify")) { pids.Add(p.Id); p.Dispose(); }
            Running = pids.Count > 0;
            if (!Running) return;

            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            IMMDeviceCollection devs;
            if (en.EnumAudioEndpoints(0, 1, out devs) != 0) return;
            int n; devs.GetCount(out n);
            for (int i = 0; i < n; i++)
            {
                IMMDevice d; object o;
                if (devs.Item(i, out d) != 0) continue;
                var iid = typeof(IAudioSessionManager2).GUID;
                if (d.Activate(ref iid, 23, IntPtr.Zero, out o) == 0)
                {
                    IAudioSessionEnumerator se;
                    if (((IAudioSessionManager2)o).GetSessionEnumerator(out se) == 0)
                    {
                        int c; se.GetCount(out c);
                        for (int k = 0; k < c; k++)
                        {
                            IAudioSessionControl2 sc; int pid;
                            if (se.GetSession(k, out sc) != 0) continue;
                            sc.GetProcessId(out pid);
                            if (pids.Contains(pid)) sessions.Add((ISimpleAudioVolume)sc);
                            else Marshal.ReleaseComObject(sc);
                        }
                        Marshal.ReleaseComObject(se);
                    }
                    Marshal.ReleaseComObject(o);
                }
                Marshal.ReleaseComObject(d);
            }
            Marshal.ReleaseComObject(devs);
            Marshal.ReleaseComObject(en);
        }

        static T Await<T>(IAsyncOperation<T> op)
        {
            for (int i = 0; op.Status == AsyncStatus.Started; i++)
            {
                if (i > 300) throw new TimeoutException();
                Thread.Sleep(5);
            }
            return op.GetResults();
        }

        GlobalSystemMediaTransportControlsSession MediaSession()
        {
            if (media == null) media = Await(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
            foreach (var s in media.GetSessions())
                if (s.SourceAppUserModelId.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0) return s;
            return null;
        }

        void Publish(bool byKnob, bool readTrack = false)
        {
            var s = new SpotifyState { Running = Running, HasSound = sessions.Count > 0, Track = last.Track, Artist = last.Artist, Cover = last.Cover };
            if (s.HasSound)
            {
                float v; bool m;
                sessions[0].GetMasterVolume(out v);
                sessions[0].GetMute(out m);
                s.Volume = (int)Math.Round(v * 100);
                s.Muted = m;
            }
            if (!byKnob || readTrack)
            {
                s.Track = s.Artist = "";
                if (Running)
                    Guard(delegate
                    {
                        var ms = MediaSession();
                        if (ms == null) return;
                        var info = Await(ms.TryGetMediaPropertiesAsync());
                        s.Track = info.Title ?? "";
                        s.Artist = info.Artist ?? "";
                        s.Cover = ReadCover(info);
                    });
            }
            last = s;
            if (Changed != null) Changed(s, byKnob);
        }

        string coverKey;
        int coverKeyAt;
        byte[] coverBytes;
        CoverArt cover = CoverArt.Empty;

        // Обложка иногда приходит на секунду-другую позже названия, поэтому после смены трека проверяем её повторно.
        CoverArt ReadCover(GlobalSystemMediaTransportControlsSessionMediaProperties info)
        {
            var key = info.Artist + "\n" + info.Title;
            if (key != coverKey) { coverKey = key; coverKeyAt = Environment.TickCount; }
            else if (cover.Image != null && Environment.TickCount - coverKeyAt > 6000) return cover;
            if (info.Thumbnail == null) { coverBytes = null; return cover = CoverArt.Empty; }

            byte[] data;
            using (var stream = Await(info.Thumbnail.OpenReadAsync()))
            using (var reader = new DataReader(stream.GetInputStreamAt(0)))
            {
                Await(reader.LoadAsync((uint)stream.Size));
                data = new byte[reader.UnconsumedBufferLength];
                reader.ReadBytes(data);
            }
            if (coverBytes != null && Same(coverBytes, data)) return cover;
            coverBytes = data;
            return cover = CoverArt.From(data);
        }

        static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        /// <summary>Быстрое вращение складывается в одно изменение.</summary>
        public void Turn(int percent)
        {
            if (Interlocked.Add(ref pendingSteps, percent) == percent || queue.Count == 0)
                queue.Add(ApplyTurn);
        }

        void ApplyTurn()
        {
            int d = Interlocked.Exchange(ref pendingSteps, 0);
            if (d == 0) return;
            Refresh(false);
            if (sessions.Count > 0)
            {
                float v;
                sessions[0].GetMasterVolume(out v);
                SetAll(Math.Round(v * 100) + d);
                if (d > 0) foreach (var s in sessions) s.SetMute(false, ref ctx);
            }
            Publish(true);
        }

        void SetAll(double percent)
        {
            var f = (float)(Math.Max(0, Math.Min(100, percent)) / 100);
            foreach (var s in sessions) s.SetMasterVolume(f, ref ctx);
        }

        public void ToggleMute()
        {
            queue.Add(delegate
            {
                Refresh(false);
                if (sessions.Count > 0)
                {
                    bool m; sessions[0].GetMute(out m);
                    foreach (var s in sessions) s.SetMute(!m, ref ctx);
                }
                Publish(true);
            });
        }

        public void PlayPause()
        {
            queue.Add(delegate
            {
                var s = MediaSession();
                if (s == null) return;
                Await(s.TryTogglePlayPauseAsync());
                Refresh(false);
                Publish(true, true);
            });
        }

        public void Next()
        {
            queue.Add(delegate
            {
                var s = MediaSession();
                if (s == null) return;
                var before = TrackKey(s);
                Await(s.TrySkipNextAsync());
                WaitTrackChange(s, before);
                Refresh(false);
                Publish(true, true);
            });
        }

        /// <summary>
        /// Посреди песни Spotify по команде «назад» лишь перематывает её в начало.
        /// Если трек не сменился, повторяем команду.
        /// </summary>
        public void Previous()
        {
            queue.Add(delegate
            {
                var s = MediaSession();
                if (s == null) return;
                var before = TrackKey(s);
                Await(s.TrySkipPreviousAsync());
                if (!WaitTrackChange(s, before))
                {
                    Await(s.TrySkipPreviousAsync());
                    WaitTrackChange(s, before);
                }
                Refresh(false);
                Publish(true, true);
            });
        }

        static string TrackKey(GlobalSystemMediaTransportControlsSession s)
        {
            var i = Await(s.TryGetMediaPropertiesAsync());
            return i.Artist + "\n" + i.Title;
        }

        static bool WaitTrackChange(GlobalSystemMediaTransportControlsSession s, string before)
        {
            for (int i = 0; i < 8; i++)
            {
                Thread.Sleep(100);
                var now = TrackKey(s);
                if (now != before && now.Length > 1) return true;
            }
            return false;
        }
    }
}
