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

    /// <summary>Чем управляет крутилка. Auto: тем, что сейчас играет.</summary>
    public enum MusicSource { Auto, Spotify, SoundCloud }

    public class SpotifyState
    {
        public MusicSource Source = MusicSource.Spotify; // Spotify или SoundCloud
        public string SourceName { get { return Source == MusicSource.SoundCloud ? "SoundCloud" : "Spotify"; } }
        public string OffTitle { get { return Source == MusicSource.SoundCloud ? "SoundCloud не играет" : "Spotify не запущен"; } }
        public bool Running;     // процесс запущен
        public bool HasSound;    // есть звуковая сессия, громкость можно менять
        public int Volume;       // 0..100
        public bool Muted;
        public bool Linked;      // расширение Firefox на связи
        public string Track = "";
        public string Artist = "";
        public CoverArt Cover = CoverArt.Empty;
        public bool Playing;
        public TimeSpan Duration, Position;  // Position верна на момент Stamp
        public DateTime Stamp;

        /// <summary>Сколько трека уже прошло, 0..1.</summary>
        public double Progress
        {
            get
            {
                if (Duration <= TimeSpan.Zero) return 0;
                var now = Position + (Playing ? DateTime.UtcNow - Stamp : TimeSpan.Zero);
                return Math.Max(0, Math.Min(1, now.TotalSeconds / Duration.TotalSeconds));
            }
        }

        /// <summary>«1:24 / 3:45» или пустая строка, если Spotify не сообщил длительность.</summary>
        public string TimeText
        {
            get
            {
                if (Duration <= TimeSpan.Zero) return "";
                var now = Position + (Playing ? DateTime.UtcNow - Stamp : TimeSpan.Zero);
                if (now > Duration) now = Duration;
                if (now < TimeSpan.Zero) now = TimeSpan.Zero;
                return Clock(now) + " / " + Clock(Duration);
            }
        }
        static string Clock(TimeSpan t) { return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : (int)t.TotalMinutes + ":" + t.Seconds.ToString("00"); }
    }

    /// <summary>
    /// Музыка: Spotify или SoundCloud в Firefox. Громкость меняется в микшере Windows, остальные программы не затрагиваются.
    /// SoundCloud с расширением Firefox управляется на самой странице. Без расширения остаётся громкость всего Firefox:
    /// в микшере она одна на все вкладки, поэтому трогаем её, только когда в нём выбран SoundCloud.
    /// </summary>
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
        volatile bool cardShown, previewShown;
        public bool CardVisible { set { cardShown = value; UpdateMeter(); } }
        /// <summary>Открыт предпросмотр карточки в окне программы: ему тоже нужны волны.</summary>
        public bool PreviewVisible { set { previewShown = value; UpdateMeter(); } }
        void UpdateMeter() { if (cardShown || previewShown) cardVisible.Set(); else cardVisible.Reset(); }

        public volatile MusicSource Mode = MusicSource.Auto;
        MusicSource source = MusicSource.Spotify;
        readonly SoundCloudTab tab = new SoundCloudTab();
        readonly CloudLink link = new CloudLink();
        CloudPage page;                              // вкладка, которой управляет расширение
        int linkPending;

        /// <summary>Страница, если сейчас громкость меняет расширение, иначе null.</summary>
        CloudPage Page { get { return source == MusicSource.SoundCloud && cloudHere && page != null && page.Works ? page : null; } }
        bool PageMuted { get { var p = Page; return p != null ? p.Muted : tab.Muted; } }
        const int GraceMs = 4000;                    // при смене трека страница и Windows обновляются не одновременно
        bool cloudHere;
        int cloudAt, chosenAt;

        static bool IsPlaying(GlobalSystemMediaTransportControlsSession s)
        {
            return s != null && s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        }

        /// <summary>Выбирает, чем управлять. true, если источник сменился.</summary>
        bool Choose(bool force)
        {
            if (!force && Environment.TickCount - chosenAt < 1000) return false;
            chosenAt = Environment.TickCount;
            var mode = Mode; var was = source;
            bool cloudPlays = false;
            if (mode == MusicSource.Spotify) cloudHere = false;
            else
                Guard(delegate
                {
                    var fox = Find(MusicSource.SoundCloud);
                    var title = fox == null ? "" : Await(fox.TryGetMediaPropertiesAsync()).Title;
                    var linked = link.Find(title);
                    if (linked != null) page = linked;
                    if (linked != null || fox != null && tab.Plays(title)) { cloudHere = true; cloudAt = Environment.TickCount; if (linked == null) page = null; }
                    else if (fox == null || Environment.TickCount - cloudAt > GraceMs) cloudHere = false;
                    cloudPlays = cloudHere && !(page != null && page.Works ? page.Muted : tab.Muted) && IsPlaying(fox);
                });
            if (mode != MusicSource.Auto) source = mode;
            else
            {
                bool spotifyPlays = false;
                Guard(delegate { spotifyPlays = IsPlaying(Find(MusicSource.Spotify)); });
                if (cloudPlays && !spotifyPlays) source = MusicSource.SoundCloud;
                else if (spotifyPlays && !cloudPlays || !cloudHere) source = MusicSource.Spotify;
                // Играют оба или никто: остаёмся на прежнем.
            }
            return source != was;
        }

        /// <summary>Настройку источника поменяли: применить сразу.</summary>
        public void Recheck() { queue.Add(delegate { Refresh(true); Publish(false); }); }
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
            link.Changed += delegate
            {
                if (Interlocked.Exchange(ref linkPending, 1) == 0)
                    queue.Add(delegate { linkPending = 0; Refresh(true); Publish(false); });
            };
            link.Start();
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

        /// <summary>Перечитывает источник и громкость. true, если источник сменился.</summary>
        bool Refresh(bool force)
        {
            bool other = Choose(force);
            lock (sessions) RefreshSessions(force || other); // не держим замок, пока опрашиваем Firefox
            return other;
        }

        void RefreshSessions(bool force)
        {
            if (!force && sessions.Count > 0 && Environment.TickCount - sessionsAt < 2000) return;
            sessionsAt = Environment.TickCount;
            foreach (var s in sessions) Marshal.ReleaseComObject(s);
            sessions.Clear();

            var pids = new HashSet<int>();
            bool cloud = source == MusicSource.SoundCloud;
            foreach (var p in Process.GetProcessesByName(cloud ? "firefox" : "Spotify")) { pids.Add(p.Id); p.Dispose(); }
            Running = pids.Count > 0 && (!cloud || cloudHere);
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

        internal static T Await<T>(IAsyncOperation<T> op)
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
            return source == MusicSource.SoundCloud && !cloudHere ? null : Find(source);
        }

        static bool Owns(MusicSource source, string app)
        {
            if (source == MusicSource.Spotify) return app.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0;
            // 308046B0AF4A39CB: так Windows называет Firefox, установленный в обычную папку.
            return app.IndexOf("firefox", StringComparison.OrdinalIgnoreCase) >= 0 || app.StartsWith("308046B0AF4A39CB", StringComparison.OrdinalIgnoreCase);
        }

        GlobalSystemMediaTransportControlsSession Find(MusicSource source)
        {
            if (media == null) media = Await(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
            foreach (var s in media.GetSessions())
                if (Owns(source, s.SourceAppUserModelId)) return s;
            return null;
        }

        void Publish(bool byKnob, bool readTrack = false)
        {
            var p = Page;
            var s = new SpotifyState { Linked = link.Connected, Source = source, Running = Running, HasSound = p != null || sessions.Count > 0, Track = last.Track, Artist = last.Artist, Cover = last.Cover,
                Playing = last.Playing, Duration = last.Duration, Position = last.Position, Stamp = last.Stamp };
            if (sessions.Count > 0)
            {
                float v; bool m;
                sessions[0].GetMasterVolume(out v);
                sessions[0].GetMute(out m);
                s.Volume = (int)Math.Round(v * 100);
                s.Muted = m || source == MusicSource.SoundCloud && PageMuted;
            }
            else if (p != null) s.Muted = p.Muted;
            if (p != null) s.Volume = p.Volume;
            if (!byKnob || readTrack || s.Source != last.Source)
            {
                s.Track = s.Artist = ""; s.Playing = false; s.Duration = TimeSpan.Zero;
                if (Running)
                    Guard(delegate
                    {
                        var ms = MediaSession();
                        if (ms == null) return;
                        var info = Await(ms.TryGetMediaPropertiesAsync());
                        s.Track = info.Title ?? "";
                        s.Artist = info.Artist ?? "";
                        s.Cover = ReadCover(info);
                        var line = ms.GetTimelineProperties();
                        s.Playing = ms.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                        s.Duration = line.EndTime - line.StartTime; s.Position = line.Position - line.StartTime;
                        s.Stamp = line.LastUpdatedTime.UtcDateTime;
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
            var p = Page;
            if (p != null)
            {
                // Выключенный звук вращением вниз не включаем.
                if (d > 0 || !p.Muted) link.SetVolume(p, p.Volume + d);
                if (d > 0) foreach (var s in sessions) s.SetMute(false, ref ctx);
            }
            else if (sessions.Count > 0)
            {
                float v;
                sessions[0].GetMasterVolume(out v);
                SetAll(Math.Round(v * 100) + d);
                if (d > 0) foreach (var s in sessions) s.SetMute(false, ref ctx);
                if (d > 0 && source == MusicSource.SoundCloud && tab.Muted) tab.ToggleMute();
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
                var p = Page;
                if (p != null)
                {
                    bool m = false; if (sessions.Count > 0) sessions[0].GetMute(out m);
                    if (m) foreach (var s in sessions) s.SetMute(false, ref ctx);
                    if (!m || p.Muted) link.ToggleMute(p);
                }
                else if (sessions.Count > 0)
                {
                    bool m; sessions[0].GetMute(out m);
                    // У SoundCloud есть своя кнопка звука, и другие вкладки она не трогает. Не вышло: глушим Firefox в микшере.
                    bool page = source == MusicSource.SoundCloud && !m && tab.ToggleMute();
                    if (!page && !(source == MusicSource.SoundCloud && !m && tab.Muted)) foreach (var s in sessions) s.SetMute(!m, ref ctx);
                }
                Publish(true);
            });
        }

        public void PlayPause()
        {
            queue.Add(delegate
            {
                Choose(false);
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
                Choose(false);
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
                Choose(false);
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
