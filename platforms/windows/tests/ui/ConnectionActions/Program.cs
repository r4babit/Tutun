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
    static void Main()
    {
        var installed = Environment.GetEnvironmentVariable("TUTUN_QA_APP") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tutun");
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(installed, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
        CheckInstalledWindow();
        CheckProbeCleanup();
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
                TunnelState.Starting => new[] { "Подключение…" },
                TunnelState.Reconnecting => new[] { "Переподключение…" },
                TunnelState.Failed => new[] { "Повторить подключение", "Отключить" },
                TunnelState.Stopped when !protection => new[] { "Подключить" },
                _ => new[] { "Отключить" }
            };
            if (controls.Any(b => b.Content is string s && (s is "Подключение…" or "Переподключение…") && b.IsEnabled)) throw new Exception("Active progress button");
            if (!labels.SequenceEqual(expected)) throw new Exception($"{state}, protection={protection}: {string.Join(", ", labels)}");
            Console.WriteLine($"PASS {state} protection={protection}");
        }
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

    static IEnumerable<Button> Buttons(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
        {
            if (child is Button button) yield return button;
            else foreach (var item in Buttons(child)) yield return item;
        }
    }
}
