using System;
using System.IO;
using System.Linq;
using System.Windows;

namespace Ember
{
    public partial class App : Application
    {
        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            // Ember.exe --self-update-test: download the latest release through the updater, report, quit.
            if (e.Args.FirstOrDefault() == "--self-update-test")
            {
                var log = Path.Combine(AppContext.BaseDirectory, "selfupdate-test.log");
                try
                {
                    var info = await SelfUpdate.Check();
                    File.AppendAllText(log, $"current {SelfUpdate.Current} latest {info?.Tag} newer={(info?.Version > SelfUpdate.Current)} sha={(info?.Sha256 != null)}{Environment.NewLine}");
                    await SelfUpdate.Download(info, null, System.Threading.CancellationToken.None);
                    File.AppendAllText(log, $"staged {SelfUpdate.Staged()}{Environment.NewLine}");
                }
                catch (Exception ex) { File.AppendAllText(log, "FAIL " + ex.Message + Environment.NewLine); }
                Shutdown();
                return;
            }
            bool tool = e.Args.Any(a => a == "--snapshot" || a == "--install" || a == "--uninstall")
                        && Environment.GetEnvironmentVariable("EMBER_UPDATE_TEST") != "1";
            if (!tool)
            {
                SelfUpdate.Cleanup();
                // A newer Ember downloaded earlier: switch to it before any window opens.
                var args = string.Join(" ", e.Args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
                if (SelfUpdate.ApplyStaged(args)) { Shutdown(); return; }
            }
            new MainWindow().Show();
        }
    }
}
