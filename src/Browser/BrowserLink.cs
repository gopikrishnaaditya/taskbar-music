using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace NowPlayingWidget
{
    class BrowserLink
    {
        // Only this PC can reach 127.0.0.1, and only our own extension's ID is let in.
        const string Address = "http://127.0.0.1:47615/";
        const string ExtensionOrigin = "chrome-extension://ebphbibeabkmgpoopjeliffomfdickoi";
        const int MaxMessage = 16 * 1024 * 1024;

        static readonly byte[] PingBytes = Encoding.UTF8.GetBytes("{\"type\":\"ping\"}");
        readonly Dictionary<int, TaskCompletionSource<Dictionary<string, object>>> pending = new Dictionary<int, TaskCompletionSource<Dictionary<string, object>>>();
        readonly SemaphoreSlim sending = new SemaphoreSlim(1);
        readonly DispatcherTimer ping = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        WebSocket socket;
        int nextId;

        public event Action<Dictionary<string, object>> StateReceived;
        public event Action ConnectionChanged;
        public bool Connected { get { return socket != null; } }

        static string LinkedFile { get { return AppData.File("browser-linked.txt"); } }
        // Once the extension has connected, the widget listens to it alone: that is what filters the sites.
        public bool EverLinked { get; private set; }

        public async void Start()
        {
            EverLinked = File.Exists(LinkedFile);
            // Regular messages stop the browser from putting the extension to sleep.
            ping.Tick += async (s, e) => await SendRaw(PingBytes);
            ping.Start();
            var listener = new HttpListener();
            listener.Prefixes.Add(Address);
            try { listener.Start(); }
            catch (HttpListenerException ex) { Log.Write(ex); return; }
            while (true)
            {
                try
                {
                    var context = await listener.GetContextAsync();
                    if (!context.Request.IsWebSocketRequest || context.Request.Headers["Origin"] != ExtensionOrigin) Refuse(context, 403);
                    else if (socket != null) Refuse(context, 409); // another browser is already linked
                    else
                    {
                        var accepted = await context.AcceptWebSocketAsync(null);
                        socket = accepted.WebSocket;
                        if (!EverLinked) { EverLinked = true; File.WriteAllText(LinkedFile, "The browser extension has connected."); }
                        var ignored = Receive(socket);
                        RaiseConnection();
                    }
                }
                catch (Exception ex) { Log.Write(ex); }
            }
        }

        static void Refuse(HttpListenerContext c, int status) { c.Response.StatusCode = status; c.Response.Close(); }
        void RaiseConnection() { var c = ConnectionChanged; if (c != null) c(); }

        async Task Receive(WebSocket ws)
        {
            var buffer = new byte[64 * 1024];
            try
            {
                while (ws.State == WebSocketState.Open)
                {
                    using (var message = new MemoryStream())
                    {
                        WebSocketReceiveResult part;
                        do
                        {
                            part = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);
                            message.Write(buffer, 0, part.Count);
                            if (message.Length > MaxMessage) throw new InvalidDataException("Message too large");
                        } while (!part.EndOfMessage);
                        if (part.MessageType == WebSocketMessageType.Close) break;
                        Handle(Json.Read(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length)));
                    }
                }
            }
            catch (WebSocketException) { } // the browser closed
            catch (Exception ex) { Log.Write(ex); }
            ws.Dispose();
            socket = null;
            foreach (var p in pending.Values) p.TrySetException(new InvalidOperationException("The browser disconnected."));
            pending.Clear();
            RaiseConnection();
        }

        void Handle(Dictionary<string, object> m)
        {
            string type = Json.Text(m, "type");
            if (type == "state") { var s = StateReceived; if (s != null) s(m); }
            else if (type == "result")
            {
                int id = (int)Json.Number(m, "id");
                TaskCompletionSource<Dictionary<string, object>> waiting;
                if (!pending.TryGetValue(id, out waiting)) return;
                pending.Remove(id);
                string error = Json.Text(m, "error");
                if (error.Length > 0) waiting.TrySetException(new InvalidOperationException(error));
                else waiting.TrySetResult(Json.Object(m, "data") ?? new Dictionary<string, object>());
            }
        }

        Task Send(Dictionary<string, object> message)
        {
            return SendRaw(Encoding.UTF8.GetBytes(Json.Write(message)));
        }

        async Task SendRaw(byte[] payload)
        {
            var ws = socket;
            if (ws == null) return;
            await sending.WaitAsync();
            try
            {
                if (ws.State == WebSocketState.Open)
                    await ws.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch (WebSocketException) { }
            catch (ObjectDisposedException) { }
            finally { sending.Release(); }
        }

        public void Command(string name, object value = null)
        {
            var ignored = Send(new Dictionary<string, object> { { "type", "command" }, { "name", name }, { "value", value } });
        }

        public async Task<Dictionary<string, object>> Request(string name, Dictionary<string, object> args = null)
        {
            if (socket == null) throw new InvalidOperationException("Not connected to your browser.");
            int id = ++nextId;
            var waiting = new TaskCompletionSource<Dictionary<string, object>>();
            pending[id] = waiting;
            await Send(new Dictionary<string, object> { { "type", "request" }, { "id", id }, { "name", name }, { "args", args } });
            // Generous, because YouTube Music may have to open in a new tab first.
            if (await Task.WhenAny(waiting.Task, Task.Delay(35000)) != waiting.Task)
            {
                pending.Remove(id);
                throw new TimeoutException("YouTube Music took too long to answer.");
            }
            return await waiting.Task;
        }

        public static void OpenYouTubeMusic()
        {
            const string url = "https://music.youtube.com/";
            string dia = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\Dia.exe");
            try { Process.Start(new ProcessStartInfo(dia, url) { UseShellExecute = false }); }
            catch (Exception ex)
            {
                Log.Write(ex);
                Process.Start(url); // no Dia: use the default browser
            }
        }
    }
}
