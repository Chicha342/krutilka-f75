using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Krutilka
{
    /// <summary>Вкладка SoundCloud, о которой сообщило расширение Firefox.</summary>
    public class CloudPage
    {
        public int Tab;
        public string Title = "";
        public volatile int Volume;
        public volatile bool Muted, Broken, Gone;
        internal int Asked, AskedAt;
        /// <summary>Вкладка на связи, и её ползунок слушается.</summary>
        public bool Works { get { return !Gone && !Broken; } }
    }

    /// <summary>
    /// Связь с расширением Firefox: оно двигает громкость на самой странице SoundCloud.
    /// Слушаем только этот компьютер и пускаем только расширения Firefox, обычный сайт подключиться не может.
    /// </summary>
    public class CloudLink
    {
        public const int Port = 47653;
        const int AnswerMs = 1500;
        readonly object gate = new object(), sending = new object();
        readonly Dictionary<int, CloudPage> pages = new Dictionary<int, CloudPage>();
        WebSocket socket;
        int commands;

        /// <summary>На странице что-то поменялось не по нашей команде.</summary>
        public event Action Changed;
        public bool Connected { get { lock (gate) return socket != null; } }

        public void Start() { Task.Run((Func<Task>)Listen); }

        async Task Listen()
        {
            while (true)
            {
                using (var server = new HttpListener())
                {
                    server.Prefixes.Add("http://localhost:" + Port + "/");
                    try
                    {
                        server.Start();
                        while (true) { var c = await server.GetContextAsync(); var talk = Accept(c); }
                    }
                    catch (HttpListenerException) { } // адрес занят другой программой
                }
                await Task.Delay(10000);
            }
        }

        static bool Allowed(HttpListenerRequest r)
        {
            return r.IsWebSocketRequest && (r.Headers["Origin"] ?? "").StartsWith("moz-extension://", StringComparison.Ordinal);
        }

        async Task Accept(HttpListenerContext c)
        {
            WebSocket s = null;
            try
            {
                if (!Allowed(c.Request)) { c.Response.StatusCode = 403; c.Response.Close(); return; }
                s = (await c.AcceptWebSocketAsync(null)).WebSocket;
                lock (gate) { Forget(); socket = s; }
                Raise();
                var buffer = new byte[16384];
                while (true)
                {
                    int n = 0; WebSocketReceiveResult r;
                    do
                    {
                        if (n == buffer.Length) return; // таких длинных сообщений у расширения нет
                        r = await s.ReceiveAsync(new ArraySegment<byte>(buffer, n, buffer.Length - n), CancellationToken.None);
                        n += r.Count;
                    } while (!r.EndOfMessage);
                    if (r.MessageType == WebSocketMessageType.Close) return;
                    if (Read(Encoding.UTF8.GetString(buffer, 0, n))) Raise();
                }
            }
            catch (WebSocketException) { }   // Firefox закрыли
            catch (HttpListenerException) { }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                bool mine;
                lock (gate) { mine = s != null && socket == s; if (mine) { socket = null; Forget(); } }
                if (s != null) s.Dispose();
                if (mine) Raise();
            }
        }

        void Raise() { var h = Changed; if (h != null) h(); }
        void Forget() { foreach (var p in pages.Values) p.Gone = true; pages.Clear(); }

        static T Get<T>(Dictionary<string, object> d, string key, T other)
        {
            object v; return d.TryGetValue(key, out v) && v is T ? (T)v : other;
        }

        bool Read(string text)
        {
            Dictionary<string, object> d;
            try { d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text); }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            int tab = d == null ? -1 : Get(d, "tab", -1);
            if (tab < 0) return false;
            lock (gate)
            {
                CloudPage p;
                bool known = pages.TryGetValue(tab, out p);
                if (Get(d, "gone", false)) { if (known) { p.Gone = true; pages.Remove(tab); } return known; }
                if (!known) pages[tab] = p = new CloudPage { Tab = tab };
                string title = Clean(Get(d, "title", ""));
                int volume = Math.Max(0, Math.Min(100, Get(d, "volume", 0)));
                bool muted = Get(d, "muted", false), broken = Get(d, "broken", false);
                // Крутилку крутят быстрее, чем страница отвечает: устаревшие ответы не должны откатывать громкость.
                bool late = Get(d, "done", 0) < p.Asked && Environment.TickCount - p.AskedAt < AnswerMs;
                bool changed = !known || title != p.Title || broken != p.Broken || !late && (volume != p.Volume || muted != p.Muted);
                p.Title = title; p.Broken = broken;
                if (!late) { p.Volume = volume; p.Muted = muted; }
                return changed;
            }
        }

        static string Clean(string s) { return Regex.Replace(s ?? "", @"\s+", " ").Trim(); }

        /// <summary>Вкладка, где включён этот трек. null, если такой нет или её ползунок не слушается.</summary>
        public CloudPage Find(string title)
        {
            title = Clean(title);
            if (title.Length == 0) return null;
            lock (gate)
                foreach (var p in pages.Values)
                    if (p.Works && p.Title == title) return p;
            return null;
        }

        public void SetVolume(CloudPage p, int percent)
        {
            percent = Math.Max(0, Math.Min(100, percent));
            Ask(p, "\"volume\":" + percent, delegate { p.Volume = percent; p.Muted = false; });
        }

        public void ToggleMute(CloudPage p) { Ask(p, "\"toggle\":true", delegate { p.Muted = !p.Muted; }); }

        void Ask(CloudPage p, string what, Action expect)
        {
            WebSocket s; int id;
            lock (gate)
            {
                s = socket;
                if (s == null || p.Gone) return;
                p.Asked = id = ++commands; p.AskedAt = Environment.TickCount;
                expect();
            }
            var bytes = Encoding.UTF8.GetBytes("{\"tab\":" + p.Tab + ",\"id\":" + id + "," + what + "}");
            lock (sending)
                try { s.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None).Wait(500); }
                catch (AggregateException) { }        // соединение закрылось, об этом сообщит Accept
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
        }
    }
}