using System;
using System.IO;
using System.Threading;
using System.Windows;

namespace ArcDock
{
    public static class Program
    {
        [STAThread]
        public static void Main()
        {
            using var mutex = new Mutex(true, "ArcDock_SingleInstance", out bool created);
            if (!created) return;

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/ArcDock;component/Theme.xaml")
            });
            app.DispatcherUnhandledException += (s, e) =>
            {
                try
                {
                    Directory.CreateDirectory(AppConfig.Dir);
                    File.AppendAllText(Path.Combine(AppConfig.Dir, "error.log"), DateTime.Now + "\n" + e.Exception + "\n\n");
                }
                catch { }
                e.Handled = true;
            };
            var ctl = new AppController();
            app.Startup += (s, e) => ctl.Start();
            app.Run();
        }
    }
}
