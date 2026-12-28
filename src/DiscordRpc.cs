using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Krutilka
{
    using Json = Dictionary<string, object>;

    public enum RpcStatus { Off, NoDiscord, NeedAuth, Authorizing, Live, Failed }

    /// <summary>
    /// Официальное локальное подключение к Discord (RPC через именованный канал).
    /// Работает и тогда, когда окно Discord закрыто игрой. Права только на чтение голосового состояния.
    /// </summary>
    public class DiscordRpc
    {
        class RpcException : Exception { public RpcException(string m) : base(m) { } }

        // Не const, чтобы тесты могли подставить свой сервер.
        static string PipeName = "discord-ipc-";
        static string TokenUrl = "https://discord.com/api/oauth2/token";
        static string TokenFile = Path.Combine(Settings.Folder, "discord-token.bin");
        public const string Redirect = "http://localhost";
        static readonly string[] Scopes = { "rpc", "rpc.voice.read" };

        readonly Settings settings;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        readonly Queue<Json> backlog = new Queue<Json>();
        volatile NamedPipeClientStream pipe;
        volatile bool askUser;       // пользователь нажал «Подключить», можно показать запрос в Discord
        bool authFailed;             // без нового нажатия больше не пробуем
        int nonce;

        string me, channel;
        readonly Dictionary<string, string> people = new Dictionary<string, string>();
        bool selfMute, selfDeaf, serverMute, serverDeaf;
        MuteState sentMute;
        int highReads, lowReads, sentPing;

        public event Action<RpcStatus, string> StatusChanged;
        public event Action<MuteState> MuteChanged;
        public event Action<int> PingChanged;
        /// <summary>Имя и true, если человек зашёл, false, если вышел.</summary>
        public event Action<string, bool> PersonMoved;

        public DiscordRpc(Settings s) { settings = s; }

        public void Start() { new Thread(Loop) { IsBackground = true, Name = "discord-rpc" }.Start(); }

        /// <summary>Подключиться заново; Discord спросит у пользователя разрешение, если его ещё нет.</summary>
        public void Connect() { askUser = true; Drop(); }

        public void Disconnect()
        {
            DeleteToken();
            Drop();
        }

        void Drop()
        {
            var p = pipe;
            if (p != null) p.Dispose(); // прерывает ожидание в рабочем потоке
            wake.Set();
        }

        void Status(RpcStatus s, string text) { if (StatusChanged != null) StatusChanged(s, text); }

        void Loop()
        {
            while (true)
            {
                int pause = 5000;
                if (askUser) authFailed = false;
                if (settings.DiscordAppId.Length == 0) { Status(RpcStatus.Off, ""); pause = Timeout.Infinite; }
                else if (authFailed) pause = Timeout.Infinite;
                else
                {
                    try { Session(); }
                    catch (RpcException e) { authFailed = true; askUser = false; Status(RpcStatus.Failed, e.Message); }
                    catch (IOException) { Status(RpcStatus.NoDiscord, ""); }
                    catch (TimeoutException) { Status(RpcStatus.NoDiscord, ""); }
                    catch (ObjectDisposedException) { Status(RpcStatus.NoDiscord, ""); pause = 0; }
                    catch (InvalidOperationException) { Status(RpcStatus.NoDiscord, ""); }
                    catch (UnauthorizedAccessException) { Status(RpcStatus.Failed, "Windows не пускает к Discord. Он запущен от имени администратора?"); }
                    finally
                    {
                        var p = pipe; pipe = null;
                        if (p != null) p.Dispose();
                        Reset();
                    }
                }
                wake.WaitOne(pause);
            }
        }

        void Reset()
        {
            backlog.Clear(); people.Clear();
            channel = null;
            selfMute = selfDeaf = serverMute = serverDeaf = false;
            sentMute = new MuteState();
            highReads = lowReads = sentPing = 0;
        }

        // ---------- соединение ----------

        void Session()
        {
            pipe = Open();
            Send(0, new Json { { "v", 1 }, { "client_id", settings.DiscordAppId } });
            var ready = Receive();
            var user = Obj(Obj(ready, "data"), "user");
            me = Str(user, "id");

            if (!SignIn())
            {
                Status(RpcStatus.NeedAuth, "");
                wake.WaitOne(); // ждём кнопку «Подключить»
                wake.Set();
                return;
            }
            askUser = false;

            Status(RpcStatus.Live, "");
            foreach (var e in new[] { "VOICE_SETTINGS_UPDATE", "VOICE_CHANNEL_SELECT", "VOICE_CONNECTION_STATUS" }) Subscribe(e, null);
            ReadSettings(Data(Call("GET_VOICE_SETTINGS", null)));
            ReadChannel();
            while (true) Handle(backlog.Count > 0 ? backlog.Dequeue() : Receive());
        }

        static NamedPipeClientStream Open()
        {
            for (int i = 0; i < 10; i++)
            {
                var p = new NamedPipeClientStream(".", PipeName + i, PipeDirection.InOut, PipeOptions.Asynchronous);
                try { p.Connect(150); return p; }
                catch (TimeoutException) { p.Dispose(); }
                catch (IOException) { p.Dispose(); }
            }
            throw new TimeoutException();
        }

        void Send(int op, Json body)
        {
            var data = Encoding.UTF8.GetBytes(json.Serialize(body));
            var frame = new byte[8 + data.Length];
            BitConverter.GetBytes(op).CopyTo(frame, 0);
            BitConverter.GetBytes(data.Length).CopyTo(frame, 4);
            data.CopyTo(frame, 8);
            var p = pipe;
            if (p == null) throw new ObjectDisposedException("pipe");
            p.Write(frame, 0, frame.Length);
            p.Flush();
        }

        byte[] ReadExact(int n)
        {
            var b = new byte[n];
            for (int got = 0; got < n;)
            {
                var p = pipe;
                if (p == null) throw new ObjectDisposedException("pipe");
                int r = p.Read(b, got, n - got);
                if (r == 0) throw new EndOfStreamException();
                got += r;
            }
            return b;
        }

        Json Receive()
        {
            while (true)
            {
                var head = ReadExact(8);
                int op = BitConverter.ToInt32(head, 0), len = BitConverter.ToInt32(head, 4);
                if (len < 0 || len > 32 * 1024 * 1024) throw new IOException("bad frame");
                Json body;
                try { body = json.Deserialize<Json>(Encoding.UTF8.GetString(ReadExact(len))) ?? new Json(); }
                catch (ArgumentException) { throw new IOException("bad json"); }
                if (op == 3) { Send(4, body); continue; }
                if (op == 2) // Discord закрывает соединение с объяснением
                {
                    if (Str(body, "code") == "4000") throw new RpcException("Discord не знает приложение с таким ID. Проверьте, что скопировали Application ID целиком");
                    throw new IOException(Str(body, "message"));
                }
                return body;
            }
        }

        /// <summary>Отправляет команду и ждёт ответ. События, пришедшие раньше ответа, откладываются.</summary>
        Json Call(string cmd, Json args, string evt = null)
        {
            var id = (++nonce).ToString(CultureInfo.InvariantCulture);
            var body = new Json { { "cmd", cmd }, { "args", args ?? new Json() }, { "nonce", id } };
            if (evt != null) body["evt"] = evt;
            Send(1, body);
            while (true)
            {
                var r = Receive();
                if (Str(r, "nonce") == id) return r;
                backlog.Enqueue(r);
            }
        }

        void Subscribe(string evt, Json args) { Call("SUBSCRIBE", args, evt); }

        // ---------- вход ----------

        bool SignIn()
        {
            var t = LoadToken();
            if (t != null)
            {
                if (long.Parse(Str(t, "expires"), CultureInfo.InvariantCulture) < DateTime.UtcNow.AddDays(1).Ticks) t = Renew(t);
                if (t != null && Authenticate(t)) return true;
                // Токен могли отозвать в настройках Discord.
                if (t != null) { t = Renew(t); if (t != null && Authenticate(t)) return true; }
                DeleteToken();
            }
            if (!askUser) return false;

            Status(RpcStatus.Authorizing, "");
            var random = new byte[32];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(random);
            var verifier = Url64(random);
            string challenge;
            using (var sha = SHA256.Create()) challenge = Url64(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));

            var r = Call("AUTHORIZE", new Json {
                { "client_id", settings.DiscordAppId }, { "scopes", Scopes },
                { "code_challenge", challenge }, { "code_challenge_method", "S256" } });
            if (Str(r, "evt") == "ERROR") throw new RpcException(Explain(Str(Data(r), "message")));

            string error;
            var token = Request(new Json {
                { "grant_type", "authorization_code" }, { "code", Str(Data(r), "code") }, { "redirect_uri", Redirect },
                { "client_id", settings.DiscordAppId }, { "code_verifier", verifier } }, out error);
            if (token == null) throw new RpcException(Explain(error));
            if (!Authenticate(token)) throw new RpcException("Discord не принял вход. Попробуйте подключить ещё раз");
            return true;
        }

        static string Explain(string e)
        {
            var s = (e ?? "").ToLowerInvariant();
            if (s.Contains("denied") || s.Contains("cancel")) return "Вы отклонили запрос в Discord. Нажмите «Подключить» ещё раз и разрешите";
            if (s.Contains("redirect")) return "На странице OAuth2 добавьте адрес " + Redirect + " в Redirects и сохраните";
            if (s.Contains("invalid_client") || s.Contains("unauthorized")) return "На странице OAuth2 включите Public Client и сохраните";
            if (s.Contains("scope")) return "Discord не дал доступ. Приложение должно быть создано с этого же аккаунта";
            return "Discord ответил: " + (s.Length == 0 ? "нет связи с сервером" : e);
        }

        static string Url64(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }

        bool Authenticate(Json token)
        {
            var r = Call("AUTHENTICATE", new Json { { "access_token", Str(token, "access_token") } });
            if (Str(r, "evt") == "ERROR") return false;
            var id = Str(Obj(Data(r), "user"), "id");
            if (id.Length > 0) me = id;
            return true;
        }

        Json Renew(Json old)
        {
            string error;
            return Request(new Json { { "grant_type", "refresh_token" }, { "refresh_token", Str(old, "refresh_token") }, { "client_id", settings.DiscordAppId } }, out error);
        }

        /// <summary>Получает токен и сохраняет его. Нет связи = TimeoutException, отказ Discord = null и текст ошибки.</summary>
        Json Request(Json form, out string error)
        {
            error = null;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var parts = new List<string>();
            foreach (var kv in form) parts.Add(kv.Key + "=" + Uri.EscapeDataString((string)kv.Value));
            var data = Encoding.ASCII.GetBytes(string.Join("&", parts));
            try
            {
                var q = (HttpWebRequest)WebRequest.Create(TokenUrl);
                q.Method = "POST"; q.ContentType = "application/x-www-form-urlencoded"; q.UserAgent = "Krutilka/1.0"; q.Timeout = 15000;
                using (var s = q.GetRequestStream()) s.Write(data, 0, data.Length);
                using (var a = q.GetResponse())
                using (var r = new StreamReader(a.GetResponseStream()))
                {
                    var t = json.Deserialize<Json>(r.ReadToEnd());
                    t["expires"] = DateTime.UtcNow.AddSeconds(double.Parse(Str(t, "expires_in"), CultureInfo.InvariantCulture)).Ticks.ToString(CultureInfo.InvariantCulture);
                    t["app"] = settings.DiscordAppId;
                    SaveToken(t);
                    return t;
                }
            }
            catch (WebException e)
            {
                var http = e.Response as HttpWebResponse;
                if (http == null || (int)http.StatusCode >= 500) throw new TimeoutException();
                using (var r = new StreamReader(http.GetResponseStream())) error = r.ReadToEnd();
                return null;
            }
        }

        // Токен зашифрован Windows под текущего пользователя.
        void SaveToken(Json t)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TokenFile));
            File.WriteAllBytes(TokenFile, ProtectedData.Protect(Encoding.UTF8.GetBytes(json.Serialize(t)), null, DataProtectionScope.CurrentUser));
        }

        Json LoadToken()
        {
            try
            {
                if (!File.Exists(TokenFile)) return null;
                var t = json.Deserialize<Json>(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(TokenFile), null, DataProtectionScope.CurrentUser)));
                return Str(t, "app") == settings.DiscordAppId ? t : null;
            }
            catch (CryptographicException) { return null; }
            catch (ArgumentException) { return null; }
        }

        static void DeleteToken()
        {
            try { File.Delete(TokenFile); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // ---------- события ----------

        void Handle(Json m)
        {
            var d = Data(m);
            switch (Str(m, "evt"))
            {
                case "VOICE_SETTINGS_UPDATE": ReadSettings(d.ContainsKey("mute") ? d : Data(Call("GET_VOICE_SETTINGS", null))); break;
                case "VOICE_CHANNEL_SELECT": ReadChannel(); break;
                case "VOICE_CONNECTION_STATUS": ReadConnection(d); break;
                case "VOICE_STATE_CREATE": Person(d, true); break;
                case "VOICE_STATE_UPDATE": ReadOwn(d); break;
                case "VOICE_STATE_DELETE": Person(d, false); break;
            }
        }

        void ReadSettings(Json d)
        {
            selfMute = Bool(d, "mute"); selfDeaf = Bool(d, "deaf");
            PublishMute();
        }

        void PublishMute()
        {
            bool deaf = selfDeaf || serverDeaf;
            var now = settings.ShowDiscord ? new MuteState(selfMute || serverMute || deaf, deaf) : new MuteState();
            if (now.Same(sentMute)) return;
            sentMute = now;
            if (MuteChanged != null) MuteChanged(now);
        }

        /// <summary>Перечитать настройки показа.</summary>
        public void Recheck() { if (pipe != null) PublishMute(); }

        static readonly string[] PersonEvents = { "VOICE_STATE_CREATE", "VOICE_STATE_UPDATE", "VOICE_STATE_DELETE" };

        void ReadChannel()
        {
            var c = Data(Call("GET_SELECTED_VOICE_CHANNEL", null));
            var id = Str(c, "id");
            if (id.Length == 0) id = null;
            if (id != channel)
            {
                if (channel != null) foreach (var e in PersonEvents) Call("UNSUBSCRIBE", new Json { { "channel_id", channel } }, e);
                channel = id;
                if (id != null)
                {
                    foreach (var e in PersonEvents) Subscribe(e, new Json { { "channel_id", id } });
                    c = Data(Call("GET_SELECTED_VOICE_CHANNEL", null)); // между запросом и подпиской кто-то мог зайти
                }
            }
            people.Clear();
            serverMute = serverDeaf = false;
            object list;
            if (id != null && c.TryGetValue("voice_states", out list) && list is IEnumerable)
                foreach (var s in (IEnumerable)list)
                {
                    var v = s as Json;
                    if (v == null) continue;
                    people[Str(Obj(v, "user"), "id")] = NameOf(v);
                    ReadOwn(v);
                }
            if (id == null) SetPing(0);
            PublishMute();
        }

        static string NameOf(Json v)
        {
            var u = Obj(v, "user");
            foreach (var n in new[] { Str(v, "nick"), Str(u, "global_name"), Str(u, "username") }) if (n.Length > 0) return n;
            return "Кто-то";
        }

        // Мут от модератора приходит в голосовом состоянии, а не в настройках.
        void ReadOwn(Json v)
        {
            if (Str(Obj(v, "user"), "id") != me) return;
            var s = Obj(v, "voice_state");
            serverMute = Bool(s, "mute") || Bool(s, "suppress");
            serverDeaf = Bool(s, "deaf");
            PublishMute();
        }

        void Person(Json v, bool joined)
        {
            var id = Str(Obj(v, "user"), "id");
            bool known = people.ContainsKey(id);
            var name = known && !joined ? people[id] : NameOf(v);
            if (joined) people[id] = name; else people.Remove(id);
            if (id == me) { if (joined) ReadOwn(v); return; }
            if (known == joined) return; // повтор: уже знаем
            if (settings.ShowJoins && PersonMoved != null) PersonMoved(name, joined);
        }

        void ReadConnection(Json d)
        {
            var state = Str(d, "state");
            object v;
            if (state != "VOICE_CONNECTED" && state != "CONNECTED" || !settings.ShowPing) { highReads = lowReads = 0; SetPing(0); return; }
            if (!d.TryGetValue("last_ping", out v) || v == null) return;
            int ms = (int)Math.Round(Convert.ToDouble(v, CultureInfo.InvariantCulture));
            // Одиночный скачок не считается: нужны два замера подряд.
            if (ms >= settings.PingLimit) { highReads++; lowReads = 0; }
            else if (ms < settings.PingLimit * .85) { lowReads++; highReads = 0; }
            SetPing((sentPing > 0 ? lowReads < 2 : highReads >= 2) ? ms : 0);
        }

        void SetPing(int ms)
        {
            if (ms == sentPing) return;
            sentPing = ms;
            if (PingChanged != null) PingChanged(ms);
        }

        // ---------- разбор JSON ----------

        static Json Obj(Json d, string k) { object v; return d.TryGetValue(k, out v) && v is Json ? (Json)v : new Json(); }
        static Json Data(Json d) { return Obj(d, "data"); }
        static string Str(Json d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : ""; }
        static bool Bool(Json d, string k) { object v; return d.TryGetValue(k, out v) && v is bool && (bool)v; }
    }
}
