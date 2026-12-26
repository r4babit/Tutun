using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Tutun.Core;

namespace Tutun.App;

public sealed record UpdateInfo(string Version, string Notes, string PageUrl, string ZipUrl, string? ShaUrl, string SignatureUrl, bool Revoked);

/// Обновления из выпусков GitHub — та же схема, что на маке.
/// Файлы Windows в выпуске: Tutun-Windows-x64.zip и Tutun-Windows-x64.zip.sha256.
public static class Updater
{
    public const string Repo = "r4babit/Tutun";
    public const string RepoPage = "https://github.com/" + Repo;
    public const string ReleasesPage = RepoPage + "/releases";
    const string Api = "https://api.github.com/repos/" + Repo + "/releases/latest";
    const string ZipName = "Tutun-Windows-x64.zip";
    public const string UpdateNote = "При обновлении VPN может ненадолго отключиться. Tutun восстановит подключение автоматически.";

    public static string CurrentVersion
    {
        get
        {
            var v = typeof(Updater).Assembly.GetName().Version ?? new Version(0, 0, 0);
            return $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    /// «1.0.10» > «1.0.9»; «v» в начале убирается; недостающие части = 0.
    public static int Compare(string a, string b)
    {
        static int[] Parts(string s) => s.Trim().TrimStart('v', 'V').Split('.').Select(p => int.TryParse(new string(p.TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 0).ToArray();
        var x = Parts(a); var y = Parts(b);
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var d = (i < x.Length ? x[i] : 0).CompareTo(i < y.Length ? y[i] : 0);
            if (d != 0) return d;
        }
        return 0;
    }

    static HttpClient Http(TimeSpan timeout)
    {
        var h = new HttpClient { Timeout = timeout, MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        h.DefaultRequestHeaders.UserAgent.ParseAdd($"Tutun/{CurrentVersion}");
        return h;
    }

    /// null — новее нет (в том числе: выпусков ещё нет, или в выпуске нет файла для Windows).
    public static async Task<UpdateInfo?> CheckAsync()
    {
        using var http = Http(TimeSpan.FromSeconds(20));
        using var req = new HttpRequestMessage(HttpMethod.Get, Api);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var resp = await http.SendAsync(req);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        resp.EnsureSuccessStatusCode();
        var o = Json.ParseObject(await resp.Content.ReadAsStringAsync()) ?? throw new InvalidDataException("пустой ответ GitHub");
        var tag = (o.Str("tag_name") ?? "").TrimStart('v', 'V');
        if (tag.Length == 0 || Compare(tag, CurrentVersion) <= 0) return null;
        string? Asset(string name) => (o.Arr("assets") ?? []).OfType<System.Text.Json.Nodes.JsonObject>()
            .FirstOrDefault(a => a.Str("name") == name)?.Str("browser_download_url");
        var zip = Asset(ZipName);
        if (zip == null) return null;   // выпуск только для других систем
        var manifestUrl = Asset("Tutun-release.json");
        var manifestSig = Asset("Tutun-release.json.sig");
        if (manifestUrl == null || manifestSig == null || Asset(ZipName + ".sig") is not { } archiveSig)
            throw new InvalidDataException("В выпуске отсутствует подписанный манифест или подпись архива");
        var data = await http.GetByteArrayAsync(manifestUrl);
        VerifyReleaseSignature(data, await http.GetStringAsync(manifestSig));
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(data)?.AsObject() ?? throw new InvalidDataException("Неверный манифест");
        var sequence = manifest["sequence"]?.GetValue<int>() ?? 0;
        if (manifest.Str("version") != tag || sequence < UiPrefs.Current.HighestReleaseSequence)
            throw new InvalidDataException("Манифест устарел или версия не совпадает");
        bool Revoked(string version) => manifest["minimumVersion"] is { } min && Compare(version, min.ToString()) < 0
            || (manifest.Arr("blocked") ?? []).Any(v => v != null && Compare(version, v.ToString()) == 0);
        if (Revoked(tag)) throw new InvalidDataException("Предлагаемая версия отозвана");
        UiPrefs.Current.HighestReleaseSequence = sequence;
        UiPrefs.Current.Save();
        return new UpdateInfo(tag, manifest["notes"].Str("windows") ?? "", o.Str("html_url") ?? ReleasesPage, zip, Asset(ZipName + ".sha256"), archiveSig, Revoked(CurrentVersion));
    }

    static void VerifyReleaseSignature(byte[] data, string signature)
    {
        var publicKey = Convert.FromBase64String("jnLRMeUWS4AYxicPiEtfhkaWTwL0Iu1dCcJuJst3dj0=");
        var sig = Convert.FromBase64String(signature.Trim());
        if (sig.Length != 64 || !Org.BouncyCastle.Math.EC.Rfc8032.Ed25519.Verify(sig, 0, publicKey, 0, data, 0, data.Length))
            throw new InvalidDataException("Подпись Ed25519 не прошла проверку");
    }

    // MARK: установка

    /// Подписан ли файл действительной подписью Authenticode; сертификат подписи.
    public static X509Certificate2? Signer(string path)
    {
        if (!Verify(path)) return null;
        try { return new X509Certificate2(X509Certificate.CreateFromSignedFile(path)); } catch { return null; }
    }

    /// Скачать, проверить и передать замену отдельному процессу. Возвращает текст ошибки или null (приложение закроется).
    public static async Task<string?> InstallAsync(UpdateInfo u, IProgress<(string Stage, int? Percent)> progress)
    {
        if (!Installer.InstalledPath(AppContext.BaseDirectory)) return "Запустите установщик Tutun для Windows.";
        if (u.ShaUrl == null) return "В выпуске нет контрольной суммы — установка отменена.";
        var dir = Directory.CreateTempSubdirectory("tutun-update-").FullName;
        try
        {
            using var http = Http(TimeSpan.FromMinutes(10));
            progress.Report(("Загружаю…", null));
            var zipPath = Path.Combine(dir, ZipName);
            using (var response = await http.GetAsync(u.ZipUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                var length = response.Content.Headers.ContentLength;
                await using var input = await response.Content.ReadAsStreamAsync();
                await using var output = File.Create(zipPath);
                var buffer = new byte[131072];
                long received = 0;
                int previous = -1;
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
                int count;
                while ((count = await input.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    if (received + count > 512L * 1024 * 1024)
                        throw new InvalidDataException("Архив обновления превышает 512 МБ");
                    await output.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
                    received += count;
                    if (length is > 0 && (int)Math.Min(100, received * 100 / length.Value) is var percent && percent != previous)
                    {
                        previous = percent;
                        progress.Report(("Загружаю…", percent));
                    }
                }
            }
            progress.Report(("Проверяю…", 100));
            var archive = await File.ReadAllBytesAsync(zipPath);
            var signature = (await http.GetStringAsync(u.SignatureUrl)).Trim();
            VerifyReleaseSignature(archive, signature);

            var expected = (await http.GetStringAsync(u.ShaUrl)).Trim().Split(' ', '\t', '\n')[0].ToLowerInvariant();
            await using (var fs = File.OpenRead(zipPath))
            {
                var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(fs));
                if (actual != expected) return "Контрольная сумма архива не совпала — установка отменена.";
            }
            // Повышаем права один раз для уже установленного Tutun. Временный ZIP
            // заново проверяется в этом процессе до извлечения исполняемых файлов.
            progress.Report(("Устанавливаю…", 100));
            var psi = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                ArgumentList = { "--prepare-update", zipPath, signature, u.Version, Environment.ProcessId.ToString() }
            };
            using var helper = Process.Start(psi)!;
            await helper.WaitForExitAsync();
            return helper.ExitCode == 0 ? null : "Не удалось подготовить обновление Tutun. Повторите попытку.";
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
        { return "Установка отменена: нужны права администратора"; }
        catch (Exception e) { return "Не удалось установить обновление: " + e.Message; }
        finally { TryRemove(dir); }
    }

    static void CheckPackage(string root, string version)
    {
        PackageInstall.Validate(root);
        using var mine = Signer(Path.Combine(Installer.ProgramFilesDir, "Tutun.exe"));
        foreach (var name in new[] { "Tutun.exe", "Tutun.Service.exe" })
        {
            var file = Path.Combine(root, name);
            var fv = FileVersionInfo.GetVersionInfo(file);
            if (Compare($"{fv.FileMajorPart}.{fv.FileMinorPart}.{fv.FileBuildPart}", version) != 0)
                throw new InvalidDataException("Версия в архиве не совпадает с выпуском");
            var trust = VerifyCode(file);
            if (trust != 0 && trust != TRUST_E_NOSIGNATURE)
                throw new InvalidDataException("Подпись новой версии повреждена");
            if (mine != null)
            {
                using var signer = Signer(file);
                if (signer == null || signer.Thumbprint != mine.Thumbprint)
                    throw new InvalidDataException("Изменился издатель Tutun");
            }
        }
    }

    internal static int Prepare(string zip, string signature, string version, int pid)
    {
        if (!Installer.InstalledPath(AppContext.BaseDirectory) || pid <= 0 ||
            Compare(version, CurrentVersion) <= 0 || !Version.TryParse(version, out _)) return 1;
        var stage = Path.Combine(Installer.ProgramFilesDir, ".update-" + Guid.NewGuid().ToString("N"));
        try
        {
            byte[] data;
            using (var stream = File.OpenRead(zip))
            {
                if (stream.Length is 0 or > 512L * 1024 * 1024) throw new InvalidDataException("Размер пакета Tutun");
                data = new byte[stream.Length];
                stream.ReadExactly(data);
            }
            VerifyReleaseSignature(data, signature);
            // Извлекаем именно проверенные байты в защищённый каталог Program Files.
            ZipFile.ExtractToDirectory(new MemoryStream(data, writable: false), stage);
            var root = File.Exists(Path.Combine(stage, "Tutun.exe")) ? stage : Path.Combine(stage, "Tutun");
            CheckPackage(root, version);
            using var child = Process.Start(new ProcessStartInfo(Path.Combine(root, "Tutun.exe"))
            {
                UseShellExecute = false, WorkingDirectory = root,
                ArgumentList = { "--apply-update", root, Installer.ProgramFilesDir, pid.ToString() }
            }) ?? throw new IOException("Не удалось запустить обновление Tutun");
            return 0;
        }
        catch (Exception e) { Installer.LogError(e); TryRemove(stage); return 1; }
    }

    static void TryRemove(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch (Exception e) { Trace.WriteLine(e); }
    }

    // Файлы запущенного установщика освобождаются только после выхода процесса.
    // Принимаем только идентификатор каталога обновления внутри Program Files\Tutun.
    internal static int Finish(string token, string caller)
    {
        if (!Installer.InstalledPath(AppContext.BaseDirectory) || !Guid.TryParseExact(token, "N", out var id)
            || !int.TryParse(caller, out var pid) || pid <= 0 || pid == Environment.ProcessId) return 1;
        var stage = Path.Combine(Installer.ProgramFilesDir, ".update-" + id.ToString("N"));
        try
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                if (!process.WaitForExit(60000)) return 1;
            }
            catch (ArgumentException) { }
            if (!Directory.Exists(stage)) return 0;
            PackageInstall.CheckPath(stage);
            Directory.Delete(stage, true);
            return 0;
        }
        catch (Exception e) { Installer.LogError(e); return 1; }
    }

    static void ScheduleCleanup(string root)
    {
        var stage = new DirectoryInfo(root);
        if (stage.Name.Equals("Tutun", StringComparison.OrdinalIgnoreCase)) stage = stage.Parent!;
        if (stage?.Parent == null || !Installer.InstalledPath(stage.Parent.FullName) ||
            !stage.Name.StartsWith(".update-", StringComparison.Ordinal) || !Guid.TryParseExact(stage.Name[8..], "N", out _)) return;
        Process.Start(new ProcessStartInfo(Path.Combine(Installer.ProgramFilesDir, "Tutun.exe"))
        {
            UseShellExecute = false, WorkingDirectory = Installer.ProgramFilesDir,
            ArgumentList = { "--finish-update", stage.Name[8..], Environment.ProcessId.ToString() }
        })?.Dispose();
    }

    // Четыре аргумента --apply-update сохраняют переход со старых выпусков.
    public static int Apply(string staged, string target, int oldPid, IProgress<int>? progress = null)
    {
        if (!Installer.InstalledPath(target) || oldPid <= 0 || oldPid == Environment.ProcessId ||
            !string.Equals(Path.GetFullPath(staged), Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                StringComparison.OrdinalIgnoreCase) || Installer.InstalledPath(staged)) return 1;
        try
        {
            try
            {
                using var old = Process.GetProcessById(oldPid);
                if (!old.WaitForExit(30000)) throw new TimeoutException("Закройте Tutun перед обновлением");
            }
            catch (ArgumentException) { } // Окно уже закрылось.
            CheckPackage(staged, CurrentVersion);
            Installer.Deploy(staged, progress);
            try { ScheduleCleanup(staged); } catch (Exception e) { Installer.LogError(e); }
            return 0;
        }
        catch (Exception e) { Installer.LogError(e); return 1; }
        finally
        {
            try
            {
                // Возвращаем интерфейс в интерактивный сеанс без повышенных прав.
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                {
                    UseShellExecute = false, ArgumentList = { Path.Combine(Installer.ProgramFilesDir, "Tutun.exe") }
                })?.Dispose();
            }
            catch (Exception e) { Installer.LogError(e); }
        }
    }

    const int TRUST_E_NOSIGNATURE = unchecked((int)0x800B0100);

    static bool Verify(string path) => VerifyCode(path) == 0;

    // WinVerifyTrust: 0 — подпись Authenticode действительна, TRUST_E_NOSIGNATURE — подписи нет, иное — повреждена/недоверена.
    static int VerifyCode(string path)
    {
        var file = new WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = path };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf(file));
        try
        {
            Marshal.StructureToPtr(file, pFile, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(), dwUIChoice = 2 /* WTD_UI_NONE */, fdwRevocationChecks = 0,
                dwUnionChoice = 1 /* WTD_CHOICE_FILE */, pFile = pFile, dwStateAction = 0, dwProvFlags = 0x10 /* WTD_SAFER_FLAG */,
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");   // WINTRUST_ACTION_GENERIC_VERIFY_V2
            return WinVerifyTrust(IntPtr.Zero, ref action, ref data);
        }
        catch { return -1; }
        finally { Marshal.FreeHGlobal(pFile); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WINTRUST_FILE_INFO { public uint cbStruct; public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }

    [StructLayout(LayoutKind.Sequential)]
    struct WINTRUST_DATA
    {
        public uint cbStruct; public IntPtr pPolicyCallbackData; public IntPtr pSIPClientData; public uint dwUIChoice;
        public uint fdwRevocationChecks; public uint dwUnionChoice; public IntPtr pFile; public uint dwStateAction;
        public IntPtr hWVTStateData; public IntPtr pwszURLReference; public uint dwProvFlags; public uint dwUIContext; public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);
}
