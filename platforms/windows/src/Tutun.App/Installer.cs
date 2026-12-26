using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using Tutun.Core;

namespace Tutun.App;

public static class Installer
{
    public static string ProgramFilesDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tutun");
    internal static bool InstalledPath(string path) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), ProgramFilesDir, StringComparison.OrdinalIgnoreCase);

    public static async Task<string?> RepairAsync()
    {
        if (!InstalledPath(AppContext.BaseDirectory)) return "Запустите установщик Tutun для Windows.";
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            if (File.Exists(Paths.OwnerFile) && File.ReadAllText(Paths.OwnerFile).Trim() != user.User?.Value)
                return "Tutun установлен для другого пользователя Windows";
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(ProgramFilesDir, "Tutun.exe"), "--repair")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden
            })!;
            await p.WaitForExitAsync();
            return p.ExitCode == 0 ? null : "Не удалось запустить Tutun. Повторите попытку.";
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            return "Установка отменена: нужны права администратора";
        }
        catch (UnauthorizedAccessException) { return "Tutun установлен для другого пользователя Windows"; }
    }

    public static int Run(string[] args)
    {
        try
        {
            var root = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            if (args is ["--setup"] && Path.GetFileName(root).StartsWith(".setup-", StringComparison.OrdinalIgnoreCase)
                && InstalledPath(Path.GetDirectoryName(root)!))
                Deploy(root);
            else if (args is ["--repair"] && InstalledPath(root))
                Deploy(root, repair: true);
            else if (args is ["--uninstall-service"] && InstalledPath(root))
            {
                using var guard = EnterMaintenance();
                Uninstall();
            }
            else throw new ArgumentException("Неверная папка установки Tutun");
            return 0;
        }
        catch (Exception e) { LogError(e); return 1; }
    }

    internal static void LogError(Exception e)
    {
        try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "tutun-install.log"), e.ToString()); }
        catch { Trace.WriteLine(e); }
    }

    static FileStream EnterMaintenance()
    {
        using var id = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException("Для установки Tutun требуется подтверждение Windows");
        PackageInstall.CheckPath(ProgramFilesDir);
        return new FileStream(Path.Combine(ProgramFilesDir, ".maintenance"), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    internal static void Deploy(string source, IProgress<int>? progress = null, bool repair = false)
    {
        using var guard = EnterMaintenance();
        PackageInstall.Validate(source);
        var runtime = new WindowsRuntime();
        var existing = runtime.Exists;
        var owner = ResolveOwner(existing);
        ConfigureData(owner);
        try { PackageInstall.Apply(source, ProgramFilesDir, runtime, progress, repair); }
        catch
        {
            if (!existing && !runtime.Exists) File.Delete(Paths.OwnerFile);
            throw;
        }
    }

    // При вводе пароля другого администратора токен Setup принадлежит администратору,
    // а пользоваться VPN будет человек из исходной интерактивной сессии.
    static SecurityIdentifier ResolveOwner(bool existing)
    {
        if (Directory.Exists(Paths.DataDir)) PackageInstall.CheckPath(Paths.DataDir);
        if (existing && File.Exists(Paths.OwnerFile))
        {
            PackageInstall.CheckPath(Paths.OwnerFile);
            return AccountSid(new SecurityIdentifier(File.ReadAllText(Paths.OwnerFile).Trim()));
        }
        string user = SessionField(5), domain = SessionField(7); // WTSUserName, WTSDomainName
        if (string.IsNullOrEmpty(user)) throw new InvalidOperationException("Войдите в Windows для установки Tutun");
        var account = new NTAccount(domain, user);
        return AccountSid((SecurityIdentifier)account.Translate(typeof(SecurityIdentifier)));
    }

    static SecurityIdentifier AccountSid(SecurityIdentifier sid) =>
        sid.IsAccountSid() ? sid : throw new InvalidOperationException("Неверный владелец Tutun");

    static string SessionField(int field)
    {
        if (!WTSQuerySessionInformationW(IntPtr.Zero, -1, field, out var value, out _))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try { return Marshal.PtrToStringUni(value) ?? ""; }
        finally { WTSFreeMemory(value); }
    }

    [DllImport("wtsapi32.dll", ExactSpelling = true, SetLastError = true)]
    static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int field, out IntPtr value, out int size);
    [DllImport("wtsapi32.dll")]
    static extern void WTSFreeMemory(IntPtr value);

    static void ConfigureData(SecurityIdentifier owner)
    {
        var data = new DirectoryInfo(Paths.DataDir);
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(true, false);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        sec.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        if (!data.Exists) data.Create(sec);
        PackageInstall.CheckPath(data.FullName);
        var dataOwner = data.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
        if (!admins.Equals(dataOwner) && !system.Equals(dataOwner))
            throw new UnauthorizedAccessException("Проверьте владельца папки данных Tutun");
        data.SetAccessControl(sec);
        if (File.Exists(Paths.OwnerFile))
        {
            PackageInstall.CheckPath(Paths.OwnerFile);
            if (File.ReadAllText(Paths.OwnerFile).Trim() == owner.Value) return;
            throw new InvalidOperationException("Tutun установлен для другого пользователя Windows");
        }
        using var file = new FileStream(Paths.OwnerFile, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(file);
        writer.Write(owner.Value);
    }

    static void Uninstall()
    {
        foreach (var p in Process.GetProcessesByName("Tutun"))
            using (p)
            {
                if (p.Id == Environment.ProcessId) continue;
                try
                {
                    if (string.Equals(p.MainModule?.FileName, Path.Combine(ProgramFilesDir, "Tutun.exe"), StringComparison.OrdinalIgnoreCase))
                    {
                        p.Kill();
                        p.WaitForExit(5000);
                    }
                }
                catch (InvalidOperationException) { }
            }
        var runtime = new WindowsRuntime();
        if (runtime.Exists) { runtime.Stop(); runtime.Remove(); }
    }
}
