using FluentAssertions;
using WinContainers.Runtime;

namespace WinContainers.Tests.Unit;

public sealed class ContainerConfigProtectionTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        AppContext.BaseDirectory,
        "container-config-tests",
        Guid.NewGuid().ToString("N"));

    private ContainerConfigFileStore CreateStore(IContainerConfigProtector? protector = null) =>
        new(_directory, protector ?? new DpapiContainerConfigProtector());

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void Save_ShouldNotWriteEnvironmentValuesAsPlaintext()
    {
        var store = CreateStore();
        var config = new ContainerRunConfig
        {
            Image = "postgres:16",
            Ports = ["5432:5432/tcp"],
            Volumes = ["dbdata:/var/lib/postgresql/data"],
            Env = ["POSTGRES_PASSWORD=Sup3r-Secret!", "POSTGRES_DB=app"]
        };

        store.Save("db", config);

        var persisted = File.ReadAllText(store.GetFilePath("db"));
        persisted.Should().NotContain("Sup3r-Secret!");
        persisted.Should().NotContain("POSTGRES_PASSWORD");
        persisted.Should().Contain("\"Format\":\"wincontainers.container-config\"");
        persisted.Should().Contain("\"Protection\":\"dpapi-current-user\"");
    }

    [Fact]
    public void Load_ShouldRestoreProtectedEnvironment()
    {
        var store = CreateStore();
        var config = new ContainerRunConfig
        {
            Image = "postgres:16",
            Ports = ["127.0.0.1:5432:5432/tcp"],
            Volumes = ["dbdata:/var/lib/postgresql/data"],
            Env = ["POSTGRES_PASSWORD=Sup3r-Secret!", "POSTGRES_DB=app"],
            Network = "backend",
            Entrypoint = "/docker-entrypoint.sh",
            Command = "postgres",
            AllowLocalNetworkAccess = true
        };

        store.Save("db", config);
        var restored = store.Load("db");

        restored.Should().NotBeNull();
        restored.Should().BeEquivalentTo(config);
    }

    [Fact]
    public void Load_ShouldReadLegacyPlaintextRecordAndNextSaveShouldProtectIt()
    {
        Directory.CreateDirectory(_directory);
        var store = CreateStore();
        var path = store.GetFilePath("legacy");
        File.WriteAllText(path, """
            {"Image":"nginx","Ports":["8080:80/tcp"],"Volumes":["data:/data"],"Env":["API_KEY=legacy-secret"],"AllowLocalNetworkAccess":true}
            """);

        var loaded = store.Load("legacy");

        loaded.Should().NotBeNull();
        loaded!.Image.Should().Be("nginx");
        loaded.Env.Should().Equal("API_KEY=legacy-secret");
        loaded.AllowLocalNetworkAccess.Should().BeTrue();

        store.Save("legacy", loaded);

        var persisted = File.ReadAllText(path);
        persisted.Should().NotContain("legacy-secret");
        store.Load("legacy").Should().BeEquivalentTo(loaded);
    }

    [Fact]
    public void Save_ShouldThrowAndPreservePreviousRecordWhenProtectionFails()
    {
        var store = CreateStore();
        var original = new ContainerRunConfig
        {
            Image = "nginx",
            Env = ["API_TOKEN=old-secret"]
        };
        store.Save("web", original);
        var path = store.GetFilePath("web");
        var before = File.ReadAllText(path);

        var failingStore = CreateStore(new ThrowingProtector());
        var updated = original with { Env = ["API_TOKEN=new-secret"] };

        var act = () => failingStore.Save("web", updated);

        act.Should().Throw<InvalidOperationException>().WithMessage("*protection unavailable*");
        File.ReadAllText(path).Should().Be(before);
        store.Load("web")!.Env.Should().Equal("API_TOKEN=old-secret");
        Directory.GetFiles(_directory).Should().ContainSingle();
    }

    [Fact]
    public void Save_ShouldWriteNothingWhenProtectionFailsForNewRecord()
    {
        var store = CreateStore(new ThrowingProtector());
        var config = new ContainerRunConfig
        {
            Image = "nginx",
            Env = ["API_TOKEN=new-secret"]
        };

        var act = () => store.Save("fresh", config);

        act.Should().Throw<InvalidOperationException>().WithMessage("*protection unavailable*");
        Directory.Exists(_directory).Should().BeFalse();
    }

    [Fact]
    public void Load_ShouldNotTreatCorruptProtectedRecordAsPlaintext()
    {
        Directory.CreateDirectory(_directory);
        var store = CreateStore();
        var path = store.GetFilePath("corrupt");
        File.WriteAllText(path, """
            {"Format":"wincontainers.container-config","Version":1,"Protection":"dpapi-current-user","ProtectedEnv":"bm90LWRwYXBp","Image":"nginx","Env":["API_TOKEN=plaintext-leak"]}
            """);

        store.Load("corrupt").Should().BeNull();
    }

    [Theory]
    [InlineData("wincontainers.container-config", 99, "dpapi-current-user")]
    [InlineData("some-other-format", 1, "dpapi-current-user")]
    [InlineData("wincontainers.container-config", 1, "unknown-scheme")]
    public void Load_ShouldRejectUnsupportedProtectedEnvelope(string format, int version, string protection)
    {
        Directory.CreateDirectory(_directory);
        var store = CreateStore();
        var path = store.GetFilePath("unsupported");
        File.WriteAllText(path, $$"""
            {"Format":"{{format}}","Version":{{version}},"Protection":"{{protection}}","Image":"nginx","Env":["API_TOKEN=plaintext-leak"]}
            """);

        store.Load("unsupported").Should().BeNull();
    }

    private sealed class ThrowingProtector : IContainerConfigProtector
    {
        public string ProtectionScheme => DpapiContainerConfigProtector.SchemeName;

        public string Protect(string plaintext) =>
            throw new InvalidOperationException("protection unavailable");

        public string Unprotect(string protectedValue) =>
            throw new InvalidOperationException("protection unavailable");
    }
}
