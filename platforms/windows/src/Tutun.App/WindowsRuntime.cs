using System.Diagnostics;
using System.ServiceProcess;
using Microsoft.Win32;
using Tutun.Core;

namespace Tutun.App;

internal sealed class WindowsRuntime : IRuntime
{
    static string DirectoryPath => Path.Combine(Installer.ProgramFilesDir, "service");
    static string Executable => Path.Combine(DirectoryPath, "Tutun.Service.exe");

    public bool Exists
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + Paths.ServiceName);
            return key != null;
        }
    }

    public bool Running
    {
        get
        {
            using var sc = new ServiceController(Paths.ServiceName);
            return sc.Status == ServiceControllerStatus.Running;
        }
    }

    // SCM может сообщить Running до инициализации IPC. Повышенный процесс может быть
    // запущен от имени другого администратора, которому канал владельца недоступен.
    public bool Ready
    {
        get
        {
            try
            {
                if (!Running || !File.Exists(Paths.ReadyFile)) return false;
                var marker = File.ReadAllLines(Paths.ReadyFile);
                if (marker.Length != 2 || marker[0] != DaemonStatus.DaemonVersion || !int.TryParse(marker[1], out var pid)) return false;
                using var process = Process.GetProcessById(pid);
                return process.SessionId == 0 && string.Equals(process.MainModule?.FileName, Executable, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { return false; }
        }
    }

    public void Register()
    {
        if (Exists)
            Sc("config", Paths.ServiceName, "binPath=", $"\"{Executable}\"", "start=", "auto");
        else
            Sc("create", Paths.ServiceName, "binPath=", $"\"{Executable}\"", "start=", "auto", "DisplayName=", "Tutun VPN");
        Sc("description", Paths.ServiceName, "Держит VPN-подключение Tutun независимо от окна программы.");
        Sc("failure", Paths.ServiceName, "reset=", "86400", "actions=", "restart/2000/restart/5000/restart/10000");
    }

    public void Remove() => Sc("delete", Paths.ServiceName);

    public void Start()
    {
        using var sc = new ServiceController(Paths.ServiceName);
        if (sc.Status == ServiceControllerStatus.Running) return;
        File.Delete(Paths.ReadyFile);
        sc.Start();
        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(45));
        // При откате прежняя версия не знает о файле готовности.
        var wait = Stopwatch.StartNew();
        while (!File.Exists(Paths.ReadyFile) && wait.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (!Running) throw new IOException("Tutun остановился во время запуска");
            Thread.Sleep(150);
        }
    }

    public void Stop()
    {
        if (!Exists) return;
        using var sc = new ServiceController(Paths.ServiceName);
        if (sc.Status == ServiceControllerStatus.StartPending)
            sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(45));
        if (sc.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending)) sc.Stop();
        sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(35));
        // Дожидаемся освобождения приватных файлов после остановки SCM.
        foreach (var exe in new[] { Executable, Path.Combine(DirectoryPath, "bin", "xray.exe"), Path.Combine(DirectoryPath, "bin", "sing-box.exe") })
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
                using (p)
                {
                    try
                    {
                        if (p.HasExited || p.SessionId != 0 || !string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) continue;
                        if (!p.WaitForExit(10000)) throw new IOException("Tutun не успел завершить работу");
                    }
                    catch (InvalidOperationException) when (p.HasExited) { }
                }
    }

    static void Sc(params string[] args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"sc {args[0]} ({p.ExitCode}) {output.Trim()}");
    }
}
