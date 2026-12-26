using Tutun.App;
using Xunit;

namespace Tutun.Tests;

// Работаем только с синтетическими пакетами. Обращений к SCM, UAC и Program Files нет.
public sealed class PackageTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory("tutun-package-");
    readonly FakeRuntime runtime = new();
    readonly string source, target;

    static readonly string[] Payload =
    [
        "Tutun.exe", "Tutun.dll", "Tutun.deps.json", "Tutun.runtimeconfig.json", "Tutun.Core.dll",
        "Tutun.Service.exe", "Tutun.Service.dll", "Tutun.Service.deps.json", "Tutun.Service.runtimeconfig.json",
        "bin/xray.exe", "bin/sing-box.exe", "bin/libcronet.dll", "bin/geoip.dat", "bin/geosite.dat", "l10n/en.tsv"
    ];

    public PackageTests()
    {
        source = root.CreateSubdirectory("ZIP с пробелами").FullName;
        target = root.CreateSubdirectory("Program Files/Tutun").FullName;
        foreach (var name in Payload) Put(name, name);
    }

    void Put(string name, string content)
    {
        var path = Path.Combine(source, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    string Installed(string name) => File.ReadAllText(Path.Combine(target, name));
    void Apply() => PackageInstall.Apply(source, target, runtime);

    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstInstallStartsRuntimeAndKeepsCoresSeparate(bool innoSetup)
    {
        var package = source;
        if (innoSetup)
        {
            package = Path.Combine(target, ".setup-is-test.tmp");
            Directory.Move(source, package);
        }

        PackageInstall.Apply(package, target, runtime);

        Assert.True(runtime.Ready);
        Assert.Equal(1, runtime.Starts);
        Assert.Equal("Tutun.dll", Installed("Tutun.dll"));
        Assert.Equal("Tutun.Service.dll", Installed("service/Tutun.Service.dll"));
        Assert.Equal("l10n/en.tsv", Installed("l10n/en.tsv"));
        foreach (var name in Payload.Where(n => n.StartsWith("bin/")))
        {
            Assert.Equal(name, Installed("cores/" + name[4..]));
            Assert.Equal(name, Installed("service/" + name));
        }
    }

    [Fact]
    public void ReinstallAndUiChangesLeaveHealthyRuntimeRunning()
    {
        Apply();
        Apply();
        Put("Tutun.dll", "new UI");
        Put("l10n/en.tsv", "new translations");

        Apply();

        Assert.Equal("new UI", Installed("Tutun.dll"));
        Assert.Equal("new translations", Installed("l10n/en.tsv"));
        Assert.True(runtime.Ready);
        Assert.Equal(0, runtime.Stops);
        Assert.Equal(1, runtime.Starts);
    }

    [Theory]
    [InlineData("Tutun.Service.dll")]
    [InlineData("Tutun.Core.dll")]
    [InlineData("bin/xray.exe")]
    public void ChangedComponentsRestartOnceAndKeepNewerGeoPair(string name)
    {
        Apply();
        foreach (var db in new[] { "geoip.dat", "geosite.dat" })
        {
            var path = Path.Combine(target, "service", "bin", db);
            File.WriteAllText(path, "downloaded " + db);
            File.SetLastWriteTimeUtc(Path.Combine(source, "bin", db), DateTime.UtcNow.AddDays(-10));
        }
        Put(name, "new component");

        Apply();

        Assert.Equal(1, runtime.Stops);
        Assert.Equal(2, runtime.Starts);
        Assert.True(runtime.Ready);
        Assert.Equal("new component", Installed("service/" + name));
        Assert.Equal("downloaded geoip.dat", Installed("service/bin/geoip.dat"));
        Assert.Equal("downloaded geosite.dat", Installed("service/bin/geosite.dat"));
    }

    [Fact]
    public void RepairUsesInstalledCoresAndLeavesUserInterfaceFilesAlone()
    {
        Apply();
        File.Delete(Path.Combine(target, "service", "bin", "xray.exe"));
        File.WriteAllText(Path.Combine(target, "unins000.exe"), "uninstaller");
        File.WriteAllText(Path.Combine(target, "Tutun.dll.old"), "old application");
        using var lockedApp = File.OpenRead(Path.Combine(target, "Tutun.exe"));

        PackageInstall.Apply(target, target, runtime, repair: true);

        Assert.True(runtime.Ready);
        Assert.Equal("bin/xray.exe", Installed("service/bin/xray.exe"));
        Assert.False(File.Exists(Path.Combine(target, "service", "unins000.exe")));
        Assert.False(File.Exists(Path.Combine(target, "service", "Tutun.dll.old")));
        Assert.Equal("uninstaller", Installed("unins000.exe"));
    }

    [Fact]
    public void LockedTargetRollsBackFilesBeforeStoppingRuntime()
    {
        Apply();
        Put("bin/xray.exe", "new xray");
        Put("Tutun.dll", "new user interface");
        using var locked = File.OpenRead(Path.Combine(target, "Tutun.dll"));

        Assert.ThrowsAny<IOException>(Apply);

        Assert.True(runtime.Ready);
        Assert.Equal(0, runtime.Stops);
        Assert.Equal("bin/xray.exe", Installed("cores/xray.exe"));
        Assert.Equal("Tutun.dll", Installed("Tutun.dll"));
    }

    [Theory]
    [InlineData("bin/xray.exe")]
    [InlineData("Tutun.Service.dll")]
    public void IncompleteUpdateDoesNotStopOrReplaceWorkingApp(string missing)
    {
        Apply();
        Put("Tutun.dll", "new UI");
        File.Delete(Path.Combine(source, missing));

        Assert.Throws<InvalidDataException>(Apply);

        Assert.Equal(0, runtime.Stops);
        Assert.True(runtime.Ready);
        Assert.Equal("Tutun.dll", Installed("Tutun.dll"));
        Assert.Equal(missing, Installed("service/" + missing));
    }

    [Theory]
    [InlineData("register")]
    [InlineData("start")]
    [InlineData("not ready")]
    [InlineData("stop")]
    public void UpgradeFailureRestoresBothVersionsAndRestartsPreviousRuntime(string failure)
    {
        Apply();
        Put("Tutun.dll", "new UI");
        Put("Tutun.Service.dll", "new runtime");
        Put("bin/xray.exe", "new xray");
        Put("l10n/new.tsv", "new file");
        runtime.FailOnce = failure;

        Assert.ThrowsAny<IOException>(Apply);

        Assert.Null(runtime.FailOnce);
        Assert.True(runtime.Ready);
        Assert.True(runtime.Starts > 1);
        Assert.Equal("Tutun.dll", Installed("Tutun.dll"));
        Assert.Equal("Tutun.Service.dll", Installed("Tutun.Service.dll"));
        Assert.Equal("Tutun.Service.dll", Installed("service/Tutun.Service.dll"));
        Assert.Equal("bin/xray.exe", Installed("cores/xray.exe"));
        Assert.Equal("bin/xray.exe", Installed("service/bin/xray.exe"));
        Assert.False(File.Exists(Path.Combine(target, "l10n", "new.tsv")));
    }

    [Theory]
    [InlineData("register")]
    [InlineData("start")]
    [InlineData("not ready")]
    public void InitialFailureDoesNotLeaveRegistrationOrPartialApp(string failure)
    {
        runtime.FailOnce = failure;

        Assert.ThrowsAny<IOException>(Apply);

        Assert.Null(runtime.FailOnce);
        Assert.False(runtime.Exists);
        Assert.False(runtime.Running);
        Assert.False(File.Exists(Path.Combine(target, "Tutun.exe")));
        Assert.False(File.Exists(Path.Combine(target, "service", "Tutun.Service.exe")));
    }

    sealed class FakeRuntime : IRuntime
    {
        public bool Exists { get; private set; }
        public bool Running { get; private set; }
        public bool Ready { get; private set; }
        public int Starts { get; private set; }
        public int Stops { get; private set; }
        public string? FailOnce { get; set; }

        void FailIfRequested(string stage)
        {
            if (FailOnce != stage) return;
            FailOnce = null;
            throw new IOException("Synthetic failure during " + stage);
        }

        public void Register()
        {
            Exists = true;
            FailIfRequested("register");
        }

        public void Start()
        {
            if (!Exists || Running) throw new InvalidOperationException("Unexpected start");
            Starts++;
            Running = true;
            FailIfRequested("start"); // SCM уже видит процесс, но канал ещё не готов.
            if (FailOnce == "not ready") { FailOnce = null; return; }
            Ready = true;
        }

        public void Stop()
        {
            if (Running) Stops++;
            Running = Ready = false;
            FailIfRequested("stop");
        }

        public void Remove()
        {
            if (Running) throw new InvalidOperationException("Removing running runtime");
            Exists = false;
        }
    }
}
