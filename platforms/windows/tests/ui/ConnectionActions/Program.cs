using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Controls;
using Tutun.App;
using Tutun.Core;

class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        var installed = Environment.GetEnvironmentVariable("TUTUN_QA_APP") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tutun");
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(installed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
        if (args.Length == 1 && args[0] == "--preview" && Environment.MachineName == "TUTUN-TEST")
        {
            Preview();
            return;
        }
        CheckInstalledWindow();
        CheckProbeCleanup();
    }

    // VM only. Use production controls without starting a tunnel or loading a real profile.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Preview()
    {
        var app = new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Tutun;component/Theme.xaml", UriKind.Relative) });
        UiPrefs.Current.Language = "ru";
        L.Load();
        var model = AppModel.Shared;
        model.DaemonReachable = true;
        var subscription = new Subscription { Name = "Atlas VPN", Url = "https://example.invalid/test", ListMode = "list", Enabled = true };
        model.Subscriptions.Add(subscription);
        string[] names = { "🇸🇪 Стокгольм", "🇳🇱 Амстердам", "🇩🇪 Франкфурт", "🇬🇧 Лондон", "🇫🇷 Париж", "🇫🇮 Хельсинки", "🇦🇹 Вена", "🇨🇭 Цюрих", "🇯🇵 Токио" };
        int[] latency = { 24, 39, 43, 61, 52, 31, 45, 70, 194 };
        for (int i = 0; i < names.Length; i++)
        {
            var server = new Server { Id = $"fixture{i}", Name = names[i], Proto = "vless", Host = "127.0.0.1",
                Port = 10000 + i, SubscriptionID = subscription.Id, Favorite = i == 0 };
            model.Servers.Add(server);
            model.Pings[server.Id] = latency[i];
        }
        model.Settings.AutoSelect = false;
        model.Settings.SelectedServerID = model.Servers[0].Id;
        model.Applied = model.Settings.Copy();
        app.Run(new MainWindow());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CheckInstalledWindow()
    {
        var app = new Application();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Tutun;component/Theme.xaml", UriKind.Relative) });
        var model = AppModel.Shared;
        model.DaemonReachable = true;
        var window = new MainWindow();
        foreach (var protection in new[] { false, true })
        foreach (var state in Enum.GetValues<TunnelState>())
        {
            model.Status = new DaemonStatus { State = state, Healthy = state == TunnelState.Running,
                EmergencyBlock = protection, Mode = state == TunnelState.Stopped ? null : ConnectionMode.Tun };
            model.NotifyChanged();
            var controls = Buttons(window).ToArray();
            var labels = controls.Select(b => b.Content is TextBlock t ? t.Text : b.Content as string)
                .Where(s => s is "Подключить" or "Отключить" or "Повторить" or "Повторить подключение" or "Подключение…" or "Переподключение…").ToArray();
            var expected = state switch {
                TunnelState.Starting => new[] { "Подключение…", "Отключить" },
                TunnelState.Reconnecting => new[] { "Переподключение…", "Отключить" },
                TunnelState.Failed => new[] { "Повторить подключение", "Отключить" },
                TunnelState.Stopped when !protection => new[] { "Подключить" },
                _ => new[] { "Отключить" }
            };
            if (controls.Any(b => b.Content is string s && (s is "Подключение…" or "Переподключение…") && b.IsEnabled)) throw new Exception("Active progress button");
            if (!labels.SequenceEqual(expected)) throw new Exception($"{state}, protection={protection}: {string.Join(", ", labels)}");
            Console.WriteLine($"PASS {state} protection={protection}");
        }

        foreach (var (reachable, outdated, active) in new[] { (false, false, false), (true, true, false), (true, true, true), (true, false, false) })
        {
            model.DaemonReachable = reachable;
            model.Status = new DaemonStatus {
                Version = outdated ? "previous" : DaemonStatus.DaemonVersion,
                State = active ? TunnelState.Reconnecting : TunnelState.Stopped,
                EmergencyBlock = active
            };
            model.NotifyChanged();
            var labels = Buttons(window).Where(b => b.IsEnabled).Select(b => b.Content is TextBlock t ? t.Text : b.Content as string).ToArray();
            if (labels.Contains("Восстановить Tutun") != (!reachable || outdated)) throw new Exception("Unexpected repair action");
            if (labels.Contains("Отключить") != active) throw new Exception("Unexpected disconnect action");
            if (labels.Any(s => s?.Contains("служб", StringComparison.OrdinalIgnoreCase) == true)) throw new Exception("Service action in main window");
            Console.WriteLine($"PASS recovery reachable={reachable} outdated={outdated} active={active}");
        }

        var settings = new SettingsPanel(window);
        settings.ShowAbout();
        var about = Descendants(settings.View).Select(c => c switch {
            TextBlock t => t.Text, Button b => b.Content as string, _ => null
        }).OfType<string>().ToArray();
        if (about.Any(s => s.Contains("служб", StringComparison.OrdinalIgnoreCase)) ||
            !about.Contains("Проверить обновления") || !about.Contains("Сохранить диагностический отчёт…"))
            throw new Exception("Unexpected About controls");
        Console.WriteLine("PASS About updates and diagnostics");

        window.SetPanel(SidePanel.Add);
        var draft = Descendants(window).OfType<TextBox>().First(t => t.AcceptsReturn);
        draft.Text = "demo-draft";
        window.SetPanel(null);
        if (draft.Text.Length != 0) throw new Exception("Retained cancelled import");
        Console.WriteLine("PASS cancelled import cleared");

        var server = new Server { Id = "demo", Name = "Demo", Host = "localhost", Port = 1080, Proto = "socks" };
        model.Servers.Add(server);
        model.Select(server, connect: false).GetAwaiter().GetResult();
        if (model.Settings.SelectedServerID != server.Id || model.Settings.AutoSelect || model.IsConnected)
            throw new Exception("Selection changed tunnel state");
        Console.WriteLine("PASS offline selection");

        var dropdown = UI.Dropdown(new[] { (1, "First"), (2, "Second") }, 1, _ => {});
        var choices = Buttons(dropdown).ToArray();
        if (choices.Length != 3 || choices.Any(button => button.FocusVisualStyle == null)) throw new Exception("Missing focus indicator");
        Console.WriteLine("PASS dropdown keyboard focus");

        model.DaemonReachable = true;
        model.Status = new DaemonStatus { State = TunnelState.Running, Healthy = true, LatencyMs = 80 };
        model.Pings[server.Id] = 128;
        var tip = StatusText.Tray(model);
        if (!tip.Contains("80 мс") || tip.Contains("128 мс") || !tip.Contains("Подключено"))
            throw new Exception(tip);
        model.Status.State = TunnelState.Stopped;
        if (StatusText.Tray(model).Contains("мс")) throw new Exception("Stale tray latency");
        Console.WriteLine("PASS live tray latency only while connected");

        var warnings = model.Warnings;
        warnings.Update(new[] { ("Happ", 1) });
        model.NotifyChanged();
        var close = Buttons(window).Single(b => b.ToolTip as string == "Закрыть");
        model.NotifyChanged();
        if (!Buttons(window).Contains(close)) throw new Exception("Close button replaced by timer");
        close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (warnings.Visible != "" || warnings.Update(new[] { ("Happ", 1) }))
            throw new Exception("Dismissed warning returned");
        if (!warnings.Update(new[] { ("Happ", 1), ("Outline", 2) }) || warnings.Visible != "Outline")
            throw new Exception("New client suppressed");
        if (!warnings.Update(new[] { ("Happ", 3) }) || warnings.Visible != "Happ")
            throw new Exception("Restart suppressed");
        if (!warnings.Update(Array.Empty<(string, int)>()) || warnings.Visible != "")
            throw new Exception("Stale process warning");
        Console.WriteLine("PASS dismiss, rescan, independent client, restart and exit");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CheckProbeCleanup()
    {
        var dir = Directory.CreateTempSubdirectory("tutun-test-qa-");
        using var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping.exe", "-t 127.0.0.1") {
            UseShellExecute = false, CreateNoWindow = true
        });
        using var observer = System.Diagnostics.Process.GetProcessById(child.Id);
        try
        {
            var constructor = typeof(TestHarness).GetConstructors(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Single();
            var harness = (TestHarness)constructor.Invoke(new object[] {
                new Dictionary<string, int>(), new List<System.Diagnostics.Process> { child }, dir.FullName
            });
            var cleanup = harness.DisposeAsync().AsTask();
            if (!cleanup.Wait(TimeSpan.FromSeconds(5)) || !observer.WaitForExit(1000) || Directory.Exists(dir.FullName))
                throw new Exception("Probe cleanup did not finish");
            Console.WriteLine("PASS live probe cleanup");
        }
        finally
        {
            if (!observer.HasExited) observer.Kill();
            if (Directory.Exists(dir.FullName)) Directory.Delete(dir.FullName, true);
        }
    }

    static IEnumerable<Button> Buttons(DependencyObject parent) => Descendants(parent).OfType<Button>();

    static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var item in Descendants(child)) yield return item;
        }
    }
}
