using System.Security.Cryptography;
using Tutun.Core;

namespace Tutun.App;

internal interface IRuntime
{
    bool Exists { get; }
    bool Running { get; }
    bool Ready { get; }
    void Stop();
    void Register();
    void Start();
    void Remove();
}

/// Один порядок установки для Setup, встроенного обновления и восстановления.
/// Все операции с SCM вынесены за границу файловой транзакции для тестирования.
internal static class PackageInstall
{
    static readonly string[] Required = [
        "Tutun.exe", "Tutun.dll", "Tutun.deps.json", "Tutun.runtimeconfig.json",
        "Tutun.Service.exe", "Tutun.Service.dll", "Tutun.Service.deps.json", "Tutun.Service.runtimeconfig.json",
        "Tutun.Core.dll"
    ];
    static readonly string[] Cores = ["xray.exe", "sing-box.exe", "libcronet.dll", "geoip.dat", "geosite.dat"];
    static readonly string[] Geo = ["geoip.dat", "geosite.dat"];

    static bool Same(string a, string b)
    {
        if (!File.Exists(b) || new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var left = File.OpenRead(a);
        using var right = File.OpenRead(b);
        return SHA256.HashData(left).AsSpan().SequenceEqual(SHA256.HashData(right));
    }

    internal static void CheckPath(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Недопустимая ссылка в папке установки Tutun");
    }

    internal static void Validate(string root)
    {
        var bin = Paths.AppCores(root);
        CheckPath(root);
        CheckPath(bin);
        foreach (var file in Required.Select(n => Path.Combine(root, n)).Concat(Cores.Select(n => Path.Combine(bin, n))))
        {
            if (!File.Exists(file) || new FileInfo(file).Length == 0)
                throw new InvalidDataException("В пакете Tutun нет файла " + Path.GetFileName(file));
            CheckPath(file);
        }
    }

    static IEnumerable<string> Files(string dir)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(dir))
        {
            CheckPath(path);
            if (Directory.Exists(path))
            {
                foreach (var nested in Files(path)) yield return nested;
            }
            else yield return path;
        }
    }

    static bool IsRuntimeFile(string name) =>
        name is not ("Tutun.exe" or "Tutun.dll" or "Tutun.deps.json" or "Tutun.runtimeconfig.json")
        && !name.StartsWith(@"l10n\", StringComparison.OrdinalIgnoreCase)
        && !name.StartsWith(@"licenses\", StringComparison.OrdinalIgnoreCase);

    // Для восстановления читаем установленную копию. Старые бэкапы, деинсталлятор,
    // посторонние файлы и рабочий каталог службы никогда не входят в пакет.
    static IEnumerable<(string source, string rel)> Payload(string root, bool repair)
    {
        var bin = Paths.AppCores(root);
        foreach (var f in Cores) yield return (Path.Combine(bin, f), Path.Combine("cores", f));
        foreach (var entry in Directory.EnumerateFileSystemEntries(root))
        {
            var name = Path.GetFileName(entry);
            if (name.Equals("cores", StringComparison.OrdinalIgnoreCase) || name.Equals("bin", StringComparison.OrdinalIgnoreCase)) continue;
            if (name.StartsWith('.') || name.StartsWith("unins", StringComparison.OrdinalIgnoreCase)
                || name.Split('.')[0].Equals("service", StringComparison.OrdinalIgnoreCase))
            {
                if (repair) continue;
                throw new InvalidDataException("Недопустимый путь в пакете Tutun");
            }
            CheckPath(entry);
            if (Directory.Exists(entry))
            {
                foreach (var f in Files(entry))
                    if (!f.EndsWith(".old", StringComparison.OrdinalIgnoreCase)) yield return (f, Path.GetRelativePath(root, f));
            }
            else if (!name.EndsWith(".old", StringComparison.OrdinalIgnoreCase)) yield return (entry, name);
        }
    }

    static string RuntimeName(string rel) => rel.StartsWith(@"cores\", StringComparison.OrdinalIgnoreCase)
        ? Path.Combine("bin", Path.GetFileName(rel)) : rel;

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to);
    }

    static bool KeepGeo(string oldBin, string newBin) =>
        Geo.All(name => File.Exists(Path.Combine(oldBin, name)) && new FileInfo(Path.Combine(oldBin, name)).Length > 0)
        && Geo.All(name => File.GetLastWriteTimeUtc(Path.Combine(oldBin, name)) > File.GetLastWriteTimeUtc(Path.Combine(newBin, name)));

    public static void Apply(string source, string target, IRuntime runtime, IProgress<int>? progress = null, bool repair = false)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        Validate(source);
        Directory.CreateDirectory(target);
        CheckPath(target);
        var service = Path.Combine(target, "service");
        var oldBin = Path.Combine(service, "bin");
        if (Directory.Exists(service)) CheckPath(service);
        if (Directory.Exists(oldBin)) CheckPath(oldBin);
        var files = Payload(source, repair).ToArray();
        var installed = runtime.Exists;
        var running = installed && runtime.Running;
        var keepGeo = KeepGeo(oldBin, Paths.AppCores(source));
        var replace = repair || !running || !runtime.Ready || files.Any(f =>
            IsRuntimeFile(f.rel) && !(keepGeo && Geo.Contains(Path.GetFileName(f.rel))) &&
            !Same(f.source, Path.Combine(service, RuntimeName(f.rel))));
        var work = Path.Combine(target, ".install-" + Guid.NewGuid().ToString("N"));
        var next = Path.Combine(work, "next");
        var previous = Path.Combine(work, "previous");
        var changed = new Stack<(string file, string? backup)>();
        bool stopped = false, oldMoved = false, newMoved = false, registered = false, clean = true;
        try
        {
            // Основное копирование заканчивается до остановки VPN.
            if (replace)
                foreach (var (src, rel) in files)
                    if (IsRuntimeFile(rel)) Copy(src, Path.Combine(next, RuntimeName(rel)));
            progress?.Report(30);
            if (!repair)
            {
                int count = 0;
                foreach (var (src, rel) in files)
                {
                    var dest = Path.Combine(target, rel);
                    var parent = Path.GetDirectoryName(dest)!;
                    for (var dir = parent; !string.Equals(dir, target, StringComparison.OrdinalIgnoreCase); dir = Path.GetDirectoryName(dir) ?? throw new IOException("Недопустимый путь"))
                        if (Directory.Exists(dir)) CheckPath(dir);
                    Directory.CreateDirectory(parent);
                    string? backup = null;
                    if (File.Exists(dest))
                    {
                        CheckPath(dest);
                        backup = Path.Combine(work, "app", rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                        File.Move(dest, backup);
                    }
                    changed.Push((dest, backup));
                    File.Copy(src, dest);
                    progress?.Report(30 + ++count * 50 / files.Length);
                }
            }
            if (replace)
            {
                if (installed) { stopped = true; runtime.Stop(); }
                // Берём обе базы одного поколения после остановки фоновой загрузки.
                if (KeepGeo(oldBin, Path.Combine(next, "bin")))
                    foreach (var name in Geo)
                    {
                        CheckPath(Path.Combine(oldBin, name));
                        File.Copy(Path.Combine(oldBin, name), Path.Combine(next, "bin", name), true);
                    }
                if (Directory.Exists(service)) { Directory.Move(service, previous); oldMoved = true; }
                Directory.Move(next, service);
                newMoved = true;
                progress?.Report(85);
                runtime.Register();
                registered = true;
                runtime.Start();
                if (!runtime.Ready) throw new IOException("Tutun не ответил после запуска");
            }
            progress?.Report(100);
        }
        catch (Exception error)
        {
            var errors = new List<Exception>();
            void Restore(Action action) { try { action(); } catch (Exception e) { errors.Add(e); } }
            if (newMoved && (registered || runtime.Exists)) Restore(runtime.Stop);
            if (!installed && newMoved && runtime.Exists) Restore(runtime.Remove);
            if (newMoved) Restore(() => Directory.Move(service, next));
            if (oldMoved) Restore(() => Directory.Move(previous, service));
            foreach (var (file, backup) in changed)
                Restore(() => { if (backup == null) File.Delete(file); else File.Move(backup, file, true); });
            if (stopped && running && !Directory.Exists(previous))
                Restore(() => { if (!runtime.Running) runtime.Start(); });
            if (errors.Count != 0)
            {
                clean = false;
                throw new AggregateException("Не удалось полностью отменить обновление. Копии сохранены в " + work, errors.Prepend(error));
            }
            throw;
        }
        finally
        {
            if (clean && Directory.Exists(work))
                try { Directory.Delete(work, true); } catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); }
        }
    }
}
