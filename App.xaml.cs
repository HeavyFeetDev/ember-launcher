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
            // Ember's own errors are written to crash-reports\ (user name removed) instead of vanishing.
            bool told = false;
            DispatcherUnhandledException += (s, ex) =>
            {
                Ember.MainWindow.LogEmberCrash(ex.Exception, "UI thread");
                ex.Handled = true;
                if (!told) { told = true; System.Windows.MessageBox.Show("Ember hit an error and kept running. Details were saved in the crash-reports folder next to Ember.exe.", "Ember"); }
            };
            AppDomain.CurrentDomain.UnhandledException += (s, ex) => { if (ex.ExceptionObject is Exception x) Ember.MainWindow.LogEmberCrash(x, "background"); };
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, ex) => { Ember.MainWindow.LogEmberCrash(ex.Exception, "task"); ex.SetObserved(); };
            // Setup and uninstall: the same program, its own window (EmberSetup.exe, --setup, --uninstall-self).
            if (e.Args.Contains("--uninstall-self")) { new SetupWindow(uninstall: true).Show(); return; }
            if (SetupInfo.IsSetupStart(e.Args)) { new SetupWindow(uninstall: false).Show(); return; }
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
            // Ember.exe --prepare-caches: set up each installed build's cache folder now and report.
            if (e.Args.FirstOrDefault() == "--prepare-caches")
            {
                var log = Path.Combine(AppContext.BaseDirectory, "install.log");
                try
                {
                    foreach (var rec in Store.Installed().Where(r => r.Kind == "larp"))
                    {
                        var p = RunnerPaths.For(rec.Dir);
                        foreach (var exe in Directory.GetFiles(p.Bin, "larp*.exe"))
                        {
                            var dir = BuildCache.Prepare(p, exe, null);
                            File.AppendAllText(log, $"{Path.GetFileName(exe)} -> {Path.GetFileName(dir)} ready={BuildCache.Ready(p, exe)} links={string.Join(",", Directory.GetDirectories(dir).Where(d => (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0).Select(Path.GetFileName))}{Environment.NewLine}");
                        }
                        File.AppendAllText(log, "cache root now: " + string.Join(", ", Directory.GetFileSystemEntries(p.CacheDir).Select(Path.GetFileName)) + Environment.NewLine);
                    }
                }
                catch (Exception ex) { File.AppendAllText(log, "FAIL " + ex.Message + Environment.NewLine); }
                Shutdown();
                return;
            }
            // Ember.exe --catalog-test <dir>: installs, toggles, pauses and removes every automatic catalog mod in a fake version folder.
            if (e.Args.FirstOrDefault() == "--catalog-test" && e.Args.Length > 1)
            {
                var d = e.Args[1]; var log = Path.Combine(d, "catalog-test.log");
                void L(string m) => File.AppendAllText(log, m + Environment.NewLine);
                string Tree() => string.Join(", ", Directory.GetFiles(d, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(d, f)).Where(f => !f.EndsWith(".log") && !f.StartsWith("ember-")).OrderBy(f => f).Take(12));
                try
                {
                    Directory.CreateDirectory(Path.Combine(d, "bin")); File.WriteAllText(Path.Combine(d, "bin", "larp.exe"), "fake");
                    await Catalog.Refresh(); L($"catalog: {Catalog.Source}, {Catalog.Current.Mods.Count} entries");
                    var prof = new Profile { Kind = "larp", RunnerDir = d, ForkId = "iceboerg00/larp-amd" };
                    var list = Catalog.For(prof);
                    L("for larp-amd: " + string.Join(" | ", list.Select(x => $"{x.mod.Name}({x.build.Install})")));
                    L("for VIctory: " + string.Join(" | ", Catalog.For(new Profile { Kind = "exe", RunnerDir = d }).Select(x => x.mod.Name)));
                    foreach (var (mod, b) in list.Where(x => x.build.Install == "auto"))
                    {
                        var (rel, asset) = Catalog.Match(await GitHub.Releases(mod.Repo), b);
                        if (asset == null) { L($"{mod.Name}: no matching download (would be hidden)"); continue; }
                        try
                        {
                            var n = await Catalog.Install(mod, b, rel, asset, d);
                            L($"{mod.Name} {rel.Tag}: installed {n} files -> {string.Join(", ", Catalog.Installed(d)[mod.Id].Files.Take(4))}{(Catalog.Installed(d)[mod.Id].Files.Count > 4 ? " ..." : "")}");
                            Catalog.SetEnabled(mod.Id, d, false); L($"   off -> enabled={Catalog.IsEnabled(d, Catalog.Installed(d)[mod.Id])}");
                            Catalog.SetEnabled(mod.Id, d, true); L($"   on  -> enabled={Catalog.IsEnabled(d, Catalog.Installed(d)[mod.Id])}");
                            var paused = Catalog.PauseLoaders(d); Catalog.ResumeLoaders(d); L($"   paused+resumed loaders: {paused.Count}");
                            if (mod.Id == "kerosene")
                            {
                                var nc = list.First(x => x.mod.Id == "noclip-fpv-drone");
                                var (r2, a2) = Catalog.Match(await GitHub.Releases(nc.mod.Repo), nc.build);
                                try { await Catalog.Install(nc.mod, nc.build, r2, a2, d); L("   noclip over kerosene: INSTALLED (expected a refusal)"); Catalog.Remove(nc.mod.Id, d); }
                                catch (Exception ex2) { L("   noclip over kerosene refused: " + ex2.Message); }
                            }
                            Catalog.Remove(mod.Id, d);
                            L($"   removed -> left: {Tree()}");
                        }
                        catch (Exception ex) { L($"{mod.Name}: FAIL {ex.Message}"); }
                    }
                }
                catch (Exception ex) { L("FAIL " + ex); }
                Shutdown();
                return;
            }
            // Ember.exe --gpu-test <pid>: the dedicated video memory of a process, as the live pill reads it.
            if (e.Args.FirstOrDefault() == "--gpu-test" && e.Args.Length > 1)
            {
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "gpu-test.log"), GpuMemory.Dedicated(int.Parse(e.Args[1])) + Environment.NewLine);
                Shutdown();
                return;
            }
            // Ember.exe --library-test <dir>: exercises saves and mods in a scratch folder, reports, quits.
            if (e.Args.FirstOrDefault() == "--library-test" && e.Args.Length > 1)
            {
                var d = e.Args[1]; var log = Path.Combine(d, "library-test.log");
                void L(string m) => File.AppendAllText(log, m + Environment.NewLine);
                try
                {
                    var data = Path.Combine(d, "data"); var saves = Path.Combine(data, "7952987A", "saves");
                    Directory.CreateDirectory(Path.Combine(saves, "slot1")); File.WriteAllText(Path.Combine(saves, "slot1", "a.sav"), "one"); File.WriteAllText(Path.Combine(saves, "b.sav"), "two");
                    Directory.CreateDirectory(Path.Combine(data, "OTHER", "saves"));
                    L("find ok: " + (Saves.Find(data) == saves));
                    var zip = Saves.Backup(saves, Path.Combine(d, "backups"), "manual", false);
                    L("backup: " + Path.GetFileName(zip));
                    File.WriteAllText(Path.Combine(saves, "b.sav"), "changed"); File.WriteAllText(Path.Combine(saves, "c.sav"), "new");
                    var n = Saves.Restore(zip, saves);
                    L($"restore files={n} b={File.ReadAllText(Path.Combine(saves, "b.sav"))} c-gone={!File.Exists(Path.Combine(saves, "c.sav"))} slot={File.Exists(Path.Combine(saves, "slot1", "a.sav"))}");
                    var bad = Path.Combine(d, "bad.zip"); using (var z = System.IO.Compression.ZipFile.Open(bad, System.IO.Compression.ZipArchiveMode.Create)) z.CreateEntry("saves/../../evil.txt");
                    try { Saves.Restore(bad, saves); L("unsafe zip: NOT REJECTED"); } catch (Exception ex) { L("unsafe zip rejected: " + ex.Message + " saves intact=" + File.Exists(Path.Combine(saves, "b.sav"))); }
                    for (int i = 0; i < 17; i++) { Saves.Backup(saves, Path.Combine(d, "backups"), null, true); System.Threading.Thread.Sleep(1100); }
                    L($"auto pruned to {Saves.List(Path.Combine(d, "backups")).Count(b => b.Auto)} (keep {Saves.KeepAuto}), manual kept={Saves.List(Path.Combine(d, "backups")).Any(b => !b.Auto)}");
                    var packs = await Saves.Packs();
                    L($"packs {packs.Count}: " + string.Join(" | ", packs.Select(p => p.Name)));
                    var pack = packs.OrderBy(p => p.Size).First();
                    var pf = await Saves.Download(pack);
                    L($"pack '{pack.Name}' downloaded {new FileInfo(pf).Length} bytes (listed {pack.Size}), restore files={Saves.Restore(pf, saves)}");
                    var pct = packs.FirstOrDefault(p => p.Name.StartsWith("%"));
                    if (pct != null) { var f2 = await Saves.Download(pct); L($"'%' name pack downloads: {new FileInfo(f2).Length == pct.Size}"); }
                    var mods = Path.Combine(d, "mods"); var ws = Mods.Featured[0];
                    var (rel, asset) = await Mods.Latest(ws);
                    L($"worldsmith latest {rel?.Tag} asset={asset?.Name} sha={(asset?.Sha256 != null)}");
                    await Mods.Install(ws, rel, asset, mods);
                    var m = Mods.List(mods).Single(); L($"installed {m.Name} {m.Size} enabled={m.Enabled} tag={Mods.Tags(mods)["worldsmith.dll"]}");
                    Mods.SetEnabled(m, false); L("disabled -> " + string.Join(",", Directory.GetFiles(mods).Select(Path.GetFileName)));
                    Mods.SetEnabled(Mods.List(mods).Single(), true); L("enabled -> " + string.Join(",", Directory.GetFiles(mods).Select(Path.GetFileName)));
                    Mods.Remove(ws, mods); L("removed -> " + string.Join(",", Directory.GetFiles(mods).Select(Path.GetFileName)));
                }
                catch (Exception ex) { L("FAIL " + ex); }
                Shutdown();
                return;
            }
            bool tool = e.Args.Any(a => a == "--snapshot" || a == "--install" || a == "--achievements-update" || a == "--achievements-test" || a == "--uninstall" || a == "--launch-plan" || a == "--fire-bench")
                        && Environment.GetEnvironmentVariable("EMBER_UPDATE_TEST") != "1";
            if (!tool)
            {
                // Another Ember is open: give it our arguments (a taskbar or desktop "Play" shortcut) and quit.
                if (SingleInstance.Forward(e.Args)) { Shutdown(); return; }
                SelfUpdate.Cleanup();
                // A newer Ember downloaded earlier: switch to it before any window opens.
                var args = string.Join(" ", e.Args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
                if (SelfUpdate.ApplyStaged(args)) { Shutdown(); return; }
            }
            if (!tool) SetupInfo.RefreshVersion();
            new MainWindow().Show();
        }
    }
}
