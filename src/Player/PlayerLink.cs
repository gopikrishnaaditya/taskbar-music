using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace TaskbarMusic
{
    // What the rest of the widget sees of the built-in player: what it plays, buttons to press, and
    // questions to ask YouTube Music. The player itself exists only while you have chosen it.
    class PlayerLink
    {
        readonly Dictionary<int, TaskCompletionSource<Dictionary<string, object>>> pending = new Dictionary<int, TaskCompletionSource<Dictionary<string, object>>>();
        readonly Dictionary<int, Action<Dictionary<string, object>>> partials = new Dictionary<int, Action<Dictionary<string, object>>>();
        int nextId;

        public BuiltInPlayer Player { get; private set; }
        // What it says is playing, when it said so, and when that started.
        public Dictionary<string, object> State = new Dictionary<string, object>();
        public DateTime StateAt, Since;
        // Something you should know, shown on top of the next page.
        public string Notice = "";
        public bool Playing { get { return Json.Flag(State, "playing"); } }
        public bool HasTitle { get { return Json.Text(State, "title").Length > 0; } }

        public event Action StateReceived;
        // The player was chosen, left, or signed in to, so pages look different.
        public event Action Changed;

        public void Start()
        {
            Sync();
            Settings.Changed += () =>
            {
                bool had = Player != null;
                Sync();
                if (had == (Player != null)) return;
                if (Player != null) Player.Begin();
                RaiseChanged();
            };
        }

        public void Stop() { if (Player != null) Player.Stop(); }

        void RaiseChanged() { var c = Changed; if (c != null) c(); }
        void RaiseState() { var s = StateReceived; if (s != null) s(); }

        void Sync()
        {
            bool want = Settings.Player;
            if (want == (Player != null)) return;
            Notice = "";
            if (!want) { var old = Player; Player = null; old.Stop(); PageCache.Clear(); return; }
            Player = new BuiltInPlayer { Account = Settings.Account ?? "" };
            Player.Received += Handle;
            Player.Lost += OnLost;
            Player.Recovered += RaiseChanged;
            Player.Crashed += () => { Notice = "The player stopped unexpectedly and was started again. Pick something to play."; RaiseChanged(); };
        }

        void OnLost()
        {
            State = new Dictionary<string, object>();
            foreach (var p in pending.Values.ToList()) p.TrySetException(new InvalidOperationException("YouTube Music was reloading. Try again."));
            pending.Clear();
            partials.Clear();
            RaiseState();
        }

        void Handle(string text)
        {
            var m = Json.Read(text);
            string type = Json.Text(m, "type");
            if (type == "state" && Player != null)
            {
                bool was = Playing;
                State = m;
                StateAt = DateTime.UtcNow;
                if (Playing) Notice = "";
                if (Playing && !was) Since = StateAt;
                Player.Playing = Playing;
                // Left out while the page does not know yet.
                string account = m.ContainsKey("account") ? Json.Text(m, "account") : Player.Account;
                bool moved = account != Player.Account;
                Player.Account = account;
                if (moved) { PageCache.Clear(); Settings.RememberAccount(account); } // perhaps someone else's pages
                RaiseState();
                if (moved) RaiseChanged();
            }
            else if (type == "partial")
            {
                int id = (int)Json.Number(m, "id");
                Action<Dictionary<string, object>> onPart;
                if (!partials.TryGetValue(id, out onPart)) return;
                onPart(Json.Object(m, "data") ?? new Dictionary<string, object>());
            }
            else if (type == "result")
            {
                int id = (int)Json.Number(m, "id");
                partials.Remove(id);
                TaskCompletionSource<Dictionary<string, object>> done;
                if (!pending.TryGetValue(id, out done)) return;
                pending.Remove(id);
                string error = Json.Text(m, "error");
                if (error.Length > 0) done.TrySetException(new InvalidOperationException(error));
                else done.TrySetResult(Json.Object(m, "data") ?? new Dictionary<string, object>());
            }
        }

        public void Command(string name, object value = null)
        {
            if (Player != null) Player.Post(Json.Write(new Dictionary<string, object> { { "type", "command" }, { "name", name }, { "value", value } }), true);
        }

        public async Task<Dictionary<string, object>> Request(string name, Dictionary<string, object> args = null, Action<Dictionary<string, object>> onPart = null)
        {
            var player = Player;
            if (player == null) throw new InvalidOperationException("The built-in player is switched off.");
            await player.WhenReady(); // says what is wrong if it cannot
            int id = ++nextId;
            var done = new TaskCompletionSource<Dictionary<string, object>>();
            pending[id] = done;
            if (onPart != null) partials[id] = onPart;
            player.Post(Json.Write(new Dictionary<string, object> { { "type", "request" }, { "id", id }, { "name", name }, { "args", args } }), name == "play");
            if (await Task.WhenAny(done.Task, Task.Delay(12000)) != done.Task)
            {
                pending.Remove(id);
                partials.Remove(id);
                throw new TimeoutException("YouTube Music took too long to answer.");
            }
            return await done.Task;
        }
    }
}
