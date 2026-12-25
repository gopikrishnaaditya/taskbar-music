using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: System.Reflection.AssemblyTitle("Taskbar Music")]
[assembly: System.Reflection.AssemblyProduct("Taskbar Music")]
[assembly: System.Reflection.AssemblyVersion("1.12.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.12.0")]

namespace TaskbarMusic
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool first;
            // Opening the app again (Start menu) asks the running copy to show its panel. The names are from before
            // the app was called Taskbar Music, so that an old copy and this one never run together.
            using (var open = new EventWaitHandle(false, EventResetMode.AutoReset, "NowPlayingTaskbarWidget.Open" + AppData.Profile))
            using (new Mutex(true, "NowPlayingTaskbarWidget" + AppData.Profile, out first))
            {
                if (!first)
                {
                    Native.AllowSetForegroundWindow(-1); // let the running copy bring its panel to the front
                    open.Set();
                    return;
                }
                AppData.MoveFromOldName();
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write(e.ExceptionObject as Exception);
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.DispatcherUnhandledException += (s, e) => { Log.Write(e.Exception); e.Handled = true; };
                var host = new Host();
                app.Exit += (s, e) => host.Stop();
                app.Startup += (s, e) => host.Start();
                ThreadPool.RegisterWaitForSingleObject(open, (state, timedOut) => app.Dispatcher.BeginInvoke(new Action(host.OpenPanel)), null, -1, false);
                app.Run();
            }
        }
    }
}
