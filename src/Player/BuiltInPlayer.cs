using System;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace NowPlayingWidget
{
    // YouTube Music inside the widget itself, so no browser or extension is needed. It uses WebView2,
    // the browser engine that is part of Windows 11, with its own sign-in kept in our data folder.
    // The page lives in a window that stays hidden unless you sign in or ask to see it.
    class BuiltInPlayer
    {
        const string Home = "https://music.youtube.com/";
        const string SignInPage = "https://accounts.google.com/ServiceLogin?service=youtube&continue=https%3A%2F%2Fwww.youtube.com%2Fsignin%3Faction_handle_signin%3Dtrue%26next%3Dhttps%253A%252F%252Fmusic.youtube.com%252F";
        static readonly TimeSpan SleepAfter = TimeSpan.FromMinutes(AppData.Profile.Length > 0 ? 1 : 30);

        readonly DispatcherTimer idle = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        readonly DispatcherTimer rest = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        TaskCompletionSource<bool> loaded = new TaskCompletionSource<bool>();
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        Window window;
        CoreWebView2Controller controller;
        CoreWebView2 view;
        Task starting;
        bool stopped, signingIn;
        DateTime usedAt;

        public event Action<string> Received;
        // The page went away (closed, crashed or reloading), so what it last said no longer holds.
        public event Action Lost;
        // It stopped in the middle of a song.
        public event Action Crashed;
        // It answers again after it could not load.
        public event Action Recovered;
        bool failed;

        // The page has loaded and answers.
        public bool Ready { get; private set; }
        public bool Playing;
        public string Account = ""; // see Settings.Account
        public bool SignedIn { get { return Account.Length > 0; } }

        public BuiltInPlayer() { idle.Tick += (s, e) => SleepIfIdle(); rest.Tick += (s, e) => RestIfHidden(); NetworkChange.NetworkAvailabilityChanged += OnNetwork; }

        // ---- Starting and stopping -----------------------------------------------------------------

        public Task Start()
        {
            if (starting == null || starting.IsFaulted) starting = Create();
            return starting;
        }

        // Starts without waiting; whoever needs an answer later hears about problems then.
        public async void Begin()
        {
            try { await Start(); }
            catch (InvalidOperationException) { } // logged
        }

        // Waits until YouTube Music answers, or says why it does not.
        public async Task WhenReady()
        {
            await Start();
            if (Ready) return;
            if (view == null) throw new InvalidOperationException("The built-in player was closed.");
            if (loaded.Task.IsFaulted) { loaded = new TaskCompletionSource<bool>(); view.Navigate(Home); } // try once more
            var wait = loaded.Task;
            for (int attempt = 0; await Task.WhenAny(wait, Task.Delay(20000)) != wait; attempt++)
            {
                if (attempt == 0 && view != null && !window.IsVisible) { Log.Info("The built-in player is stuck loading; loading it again"); view.Navigate(Home); continue; }
                failed = true;
                throw new TimeoutException("YouTube Music took too long to load.");
            }
            await wait;
        }

        // Back online: pages that said so load by themselves.
        void OnNetwork(object sender, NetworkAvailabilityEventArgs e)
        {
            if (!e.IsAvailable) return;
            ui.BeginInvoke(new Action(async () =>
            {
                if (stopped || view == null || !loaded.Task.IsFaulted) return;
                await Task.Delay(2000); // the connection needs a moment
                try { await WhenReady(); }
                catch (Exception ex) { Log.Info("The built-in player is still not back: " + ex.Message); }
            }));
        }

        // A clean start, for when YouTube Music hangs.
        public void Restart() { Log.Info("Starting the built-in player again"); Release(); Begin(); }

        async Task Create()
        {
            Log.Info("Starting the built-in player");
            window = new Window { Title = "YouTube Music - Now Playing Widget", Width = 1100, Height = 760, MinWidth = 420, MinHeight = 400, Background = Brushes.Black, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            window.Closing += (s, e) => { if (!stopped) { e.Cancel = true; HideWindow(); } };
            window.SizeChanged += (s, e) => Fit();
            window.StateChanged += (s, e) => Fit();
            window.DpiChanged += (s, e) => Fit();
            var handle = new WindowInteropHelper(window).EnsureHandle();
            try
            {
                // Play is pressed in the widget, never in the page, so the page may not insist on a click.
                // The page is hidden, so the graphics driver would only cost memory (about 150 MB, measured).
                var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required --disable-gpu");
                var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppData.Folder, "player"), options);
                if (stopped) return;
                var made = await environment.CreateCoreWebView2ControllerAsync(handle);
                if (stopped) { made.Close(); return; }
                controller = made;
                view = made.CoreWebView2;
                view.Settings.AreDevToolsEnabled = false;
                view.Settings.IsStatusBarEnabled = false;
                view.WebMessageReceived += OnMessage;
                view.NavigationStarting += (s, e) => NotReady();
                view.NavigationCompleted += OnNavigated;
                view.NewWindowRequested += OnNewWindow;
                view.PermissionRequested += (s, e) => e.State = CoreWebView2PermissionState.Deny;
                view.ProcessFailed += OnFailed;
                await view.AddScriptToExecuteOnDocumentCreatedAsync(PageScript());
                if (stopped) return;
                // Even while the window is hidden: a page that thinks nobody can see it never starts its music.
                controller.IsVisible = true;
                view.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
                Fit();
                usedAt = DateTime.UtcNow;
                idle.Start();
                view.Navigate(signingIn ? SignInPage : Home);
            }
            catch (Exception ex)
            {
                Log.Write(ex);
                Release();
                if (ex is WebView2RuntimeNotFoundException) throw new InvalidOperationException("The built-in player needs Microsoft Edge WebView2, which is missing on this PC. Install it from Microsoft, then try again.");
                throw new InvalidOperationException("The built-in player could not start.");
            }
        }

        static string PageScript()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ytmusic.js"))
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }

        void Release()
        {
            idle.Stop();
            rest.Stop();
            loaded.TrySetException(new InvalidOperationException("The built-in player was closed."));
            var c = controller;
            controller = null;
            view = null;
            starting = null;
            if (c != null) try { c.Close(); } catch (Exception ex) { Log.Write(ex); } // its process is already gone
            var w = window;
            window = null;
            bool was = stopped;
            stopped = true; // lets the window really close
            if (w != null) w.Close();
            stopped = was;
            NotReady();
        }

        public void Stop()
        {
            if (stopped) return;
            Log.Info("Stopping the built-in player");
            stopped = true;
            NetworkChange.NetworkAvailabilityChanged -= OnNetwork;
            Release();
        }

        void OnFailed(object sender, CoreWebView2ProcessFailedEventArgs e)
        {
            Log.Info("The built-in player had a problem: " + e.ProcessFailedKind);
            // Its helper processes restart by themselves; these two do not.
            bool browser = e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited;
            if (!browser && e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited) return;
            bool was = Playing;
            Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() =>
            {
                if (stopped || view != sender) return;
                if (browser) Release(); // starts again when next used
                else { NotReady(); view.Reload(); }
                var c = Crashed;
                if (was && c != null) c();
            }));
        }

        async void OnNavigated(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (Ready || view != sender) return;
            if (!e.IsSuccess)
            {
                if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return; // another page took over
                Log.Info("The built-in player could not load its page: " + e.WebErrorStatus + " " + e.HttpStatusCode);
                loaded.TrySetException(new InvalidOperationException("Could not reach YouTube Music. Check your internet connection."));
                failed = true;
                return;
            }
            // Google sometimes asks something first, such as cookie consent. Pages that only pass through are gone in a moment.
            string at = view.Source;
            if (at.StartsWith(Home, StringComparison.Ordinal)) return;
            await Task.Delay(3000);
            if (Ready || view != sender || view.Source != at) return;
            loaded.TrySetException(new TimeoutException("YouTube Music wants to ask you something first."));
            failed = true;
        }

        void NotReady()
        {
            Ready = Playing = false;
            if (loaded.Task.IsCompleted) loaded = new TaskCompletionSource<bool>();
            var l = Lost;
            if (l != null) l();
        }

        // ---- Messages ------------------------------------------------------------------------------

        // plays: this may start music, which a page that thinks nobody can see it never does.
        // A page that is still loading has nothing to control, so pressing a button only starts it.
        public void Post(string json, bool plays)
        {
            usedAt = DateTime.UtcNow;
            if (!Ready) { Begin(); return; }
            Wake(plays);
            view.PostWebMessageAsJson(json);
        }

        void OnMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            // Only our own script in YouTube Music's page may talk to us.
            Uri from;
            if (!Uri.TryCreate(e.Source, UriKind.Absolute, out from) || from.Scheme != "https" || from.Host != "music.youtube.com") return;
            string text;
            try { text = e.TryGetWebMessageAsString(); }
            catch (ArgumentException) { return; } // not text, so not ours
            bool first = !Ready;
            Ready = true;
            var r = Received;
            if (r != null) r(text);
            if (view == null) return;
            if (Playing) rest.Start();
            if (signingIn && SignedIn) HideWindow(); // the page may only know a moment after it loads
            if (!first) return;
            Log.Info("The built-in player is ready");
            loaded.TrySetResult(true);
            if (failed) { failed = false; var back = Recovered; if (back != null) back(); }
            rest.Start();
        }

        // A paused player nobody has used for a while gives most of its memory back until it is needed.
        async void SleepIfIdle()
        {
            if (Playing) usedAt = DateTime.UtcNow;
            if (!Ready || Playing || view.IsSuspended || window.IsVisible || DateTime.UtcNow - usedAt < SleepAfter) return;
            var sleeper = view;
            var since = usedAt;
            controller.IsVisible = false; // required before it may sleep
            try { Log.Info(await sleeper.TrySuspendAsync() ? "The built-in player went to sleep" : "The built-in player could not sleep yet"); }
            catch (Exception ex) { Log.Write(ex); }
            if (view == sleeper && usedAt != since) Wake(true); // used while it was falling asleep
        }

        // Drawing a page nobody sees costs more than playing its music, so stop once the music really runs.
        // A page at rest can fail to start its next song; seeing it again gets it going. While the sound is off
        // it may not rest: the browser pauses silent videos nobody sees.
        async void RestIfHidden()
        {
            if (!Ready || window.IsVisible || !Playing && !controller.IsVisible) { rest.Stop(); return; }
            if (Playing)
            {
                var asked = view;
                string runs;
                try { runs = await asked.ExecuteScriptAsync("(() => { const v = document.querySelector('#movie_player video'); return !!v && !v.paused && v.currentTime > 1 && v.readyState > 2 && !v.muted && v.volume > 0; })()"); }
                catch (Exception ex) { Log.Write(ex); return; } // it closed meanwhile
                if (view != asked || !Playing || window.IsVisible) return;
                if (runs != "true") { controller.IsVisible = true; return; }
            }
            else if (DateTime.UtcNow - usedAt < TimeSpan.FromSeconds(30)) return;
            rest.Stop();
            controller.IsVisible = false;
        }

        void Wake(bool seen)
        {
            if (view.IsSuspended) view.Resume();
            if (!seen) return;
            controller.IsVisible = true;
            rest.Stop(); // counts from the latest use
            rest.Start();
        }

        // ---- The window ----------------------------------------------------------------------------

        public void SignIn() { signingIn = true; ShowWindow(SignInPage); }
        public void Open() { ShowWindow(null); }

        async void ShowWindow(string url)
        {
            bool running = view != null;
            try { await Start(); }
            catch (InvalidOperationException) { return; }
            if (view == null) return;
            Wake(true);
            if (url != null && running) view.Navigate(url);
            view.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
            Fit();
            controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
        }

        void HideWindow()
        {
            signingIn = false;
            window.Hide();
            if (view == null) return;
            view.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            usedAt = DateTime.UtcNow;
            rest.Start();
            if (!view.Source.StartsWith(Home, StringComparison.Ordinal)) view.Navigate(Home); // sign-in was left halfway
        }

        void Fit()
        {
            if (controller == null || window.WindowState == WindowState.Minimized) return;
            var size = Native.ClientSize(new WindowInteropHelper(window).Handle);
            if (size.Width < 1 || size.Height < 1) return;
            controller.Bounds = new System.Drawing.Rectangle(0, 0, (int)size.Width, (int)size.Height);
        }

        // Google's own pages stay here, because signing in may need them. Other links open in your browser.
        void OnNewWindow(object sender, CoreWebView2NewWindowRequestedEventArgs e)
        {
            e.Handled = true;
            Uri to;
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out to) || to.Scheme != "https" && to.Scheme != "http") return;
            bool google = to.Host.EndsWith(".google.com", StringComparison.Ordinal) || to.Host.EndsWith(".youtube.com", StringComparison.Ordinal);
            if (to.Host == "accounts.google.com" || to.Host == "music.youtube.com" || google && (signingIn || view.Source.StartsWith("https://accounts.google.", StringComparison.Ordinal))) { view.Navigate(e.Uri); return; }
            try { using (Process.Start(to.AbsoluteUri)) { } }
            catch (Exception ex) { Log.Write(ex); }
        }
    }
}
