using System.Text;
using FluentAssertions;
using WinContainers.Core;
using WinContainers.Runtime;
using WinContainers.Tests.Unit.Ai;

namespace WinContainers.Tests.Unit.ImageBuild;

public sealed class ImageBuildServiceTests : IDisposable
{
    private readonly TempWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public async Task BuildAsync_ShouldRejectStdinContextWithoutCallingDriver()
    {
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var act = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = "-"
        });

        var exception = await act.Should().ThrowAsync<ImageBuildValidationException>();
        exception.Which.Message.Should().Contain("Build Context");
        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BuildAsync_ShouldRequireTag(string tag)
    {
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var act = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = tag,
            ContextPath = _workspace.Root
        });

        await act.Should().ThrowAsync<ImageBuildValidationException>()
            .WithMessage("*tag*");
        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("bad tag")]
    [InlineData("-bad")]
    [InlineData("bad\ttag")]
    public async Task BuildAsync_ShouldRejectInvalidTagBeforeCallingDriver(string tag)
    {
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var act = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = tag,
            ContextPath = _workspace.Root
        });

        await act.Should().ThrowAsync<ImageBuildValidationException>()
            .WithMessage("*Image name or id*");
        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("bad target")]
    [InlineData("-target")]
    public async Task BuildAsync_ShouldRejectInvalidTargetBeforeCallingDriver(string target)
    {
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var act = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = _workspace.Root,
            Target = target
        });

        await act.Should().ThrowAsync<ImageBuildValidationException>()
            .WithMessage("*Image build target*");
        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task BuildAsync_ShouldRejectNullBuildArgumentAndLabelValuesWithoutLeaking()
    {
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var buildArgAct = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = _workspace.Root,
            BuildArgs = new Dictionary<string, string> { ["TOKEN"] = null! }
        });
        var buildArgException = await buildArgAct.Should().ThrowAsync<ImageBuildValidationException>();
        buildArgException.Which.Message.Should().Be("Build Argument values cannot be null.");

        var labelAct = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = _workspace.Root,
            Labels = new Dictionary<string, string> { ["org.example.secret"] = null! }
        });
        var labelException = await labelAct.Should().ThrowAsync<ImageBuildValidationException>();
        labelException.Which.Message.Should().Be("Label values cannot be null.");
        labelException.Which.Message.Should().NotContain("org.example.secret");

        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-")]
    [InlineData(" - ")]
    [InlineData(@"relative\context")]
    [InlineData("C:relative")]
    [InlineData(@"\rooted-but-not-fully-qualified")]
    [InlineData(@"\\?\C:\temp")]
    [InlineData(@"\\.\C:\temp")]
    [InlineData("//?/C:/temp")]
    [InlineData("//./C:/temp")]
    public async Task BuildAsync_ShouldRejectInvalidContextPaths(string contextPath)
    {
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var act = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = contextPath
        });

        await act.Should().ThrowAsync<ImageBuildValidationException>()
            .WithMessage("*Build Context*");
        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task BuildAsync_ShouldValidateBuildArgumentNamesWithGlossaryTerms()
    {
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var blankAct = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = _workspace.Root,
            BuildArgs = new Dictionary<string, string> { [" "] = "secret-value" }
        });
        var blankException = await blankAct.Should().ThrowAsync<ImageBuildValidationException>();
        blankException.Which.Message.Should().Be("Build Argument names must not be blank.");
        blankException.Which.Message.Should().NotContain("secret-value");

        var equalsAct = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = _workspace.Root,
            BuildArgs = new Dictionary<string, string> { ["A=B"] = "secret-value" }
        });
        var equalsException = await equalsAct.Should().ThrowAsync<ImageBuildValidationException>();
        equalsException.Which.Message.Should().Be("Build Argument names must not contain '='.");
        equalsException.Which.Message.Should().NotContain("secret-value");

        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("\0")]
    [InlineData("\n")]
    [InlineData("\t")]
    public async Task BuildAsync_ShouldRejectControlCharactersInContext(string control)
    {
        var context = _workspace.CreateDirectory("control-context") + control;
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var act = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context
        });

        await act.Should().ThrowAsync<ImageBuildValidationException>()
            .WithMessage("*control*");
        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task BuildAsync_ShouldRejectMissingContextDirectory()
    {
        var missing = Path.Combine(_workspace.Root, "missing-context");
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var act = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = missing
        });

        await act.Should().ThrowAsync<ImageBuildValidationException>()
            .WithMessage("*existing directory*");
        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task BuildAsync_ShouldRejectFileAsContext()
    {
        var file = _workspace.WriteFile("not-a-directory.txt", "content");
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var act = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = file
        });

        await act.Should().ThrowAsync<ImageBuildValidationException>()
            .WithMessage("*existing directory*");
        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("-")]
    [InlineData(" - ")]
    [InlineData(@"\\?\C:\temp\Dockerfile")]
    [InlineData(@"\\.\C:\temp\Dockerfile")]
    [InlineData("bad\nDockerfile")]
    [InlineData("missing.Dockerfile")]
    public async Task BuildAsync_ShouldRejectInvalidDockerfilePaths(string dockerfile)
    {
        var context = _workspace.CreateDirectory("dockerfile-context");
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var act = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context,
            Dockerfile = dockerfile
        });

        await act.Should().ThrowAsync<ImageBuildValidationException>();
        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task BuildAsync_ShouldRejectDirectoryAsDockerfile()
    {
        var context = _workspace.CreateDirectory("dockerfile-dir-context");
        Directory.CreateDirectory(Path.Combine(context, "Dockerfile"));
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var act = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context,
            Dockerfile = "Dockerfile"
        });

        await act.Should().ThrowAsync<ImageBuildValidationException>()
            .WithMessage("*existing file*");
        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task BuildAsync_ShouldResolveRelativeDockerfileAgainstContext()
    {
        var context = _workspace.CreateDirectory("context");
        var dockerfile = _workspace.WriteFile(Path.Combine("context", "docker", "Dockerfile.dev"), "FROM scratch");
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var result = await service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context + Path.DirectorySeparatorChar,
            Dockerfile = Path.Combine("docker", "Dockerfile.dev")
        });

        result.Success.Should().BeTrue();
        var sent = driver.ImageBuildRequests.Should().ContainSingle().Subject;
        sent.ContextPath.Should().Be(Path.GetFullPath(context));
        sent.Dockerfile.Should().Be(Path.GetFullPath(dockerfile));
    }

    [Fact]
    public async Task BuildAsync_ShouldAllowParentRelativeDockerfileOutsideContext()
    {
        var context = _workspace.CreateDirectory(Path.Combine("project", "context"));
        var dockerfile = _workspace.WriteFile(Path.Combine("project", "shared", "Dockerfile.other"), "FROM scratch");
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var result = await service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context,
            Dockerfile = Path.Combine("..", "shared", "Dockerfile.other")
        });

        result.Success.Should().BeTrue();
        driver.ImageBuildRequests.Should().ContainSingle()
            .Which.Dockerfile.Should().Be(Path.GetFullPath(dockerfile));
    }

    [Fact]
    public async Task BuildAsync_ShouldAllowAbsoluteDockerfileOutsideContext()
    {
        var context = _workspace.CreateDirectory(Path.Combine("project", "context"));
        var dockerfile = _workspace.WriteFile(Path.Combine("elsewhere", "Dockerfile.prod"), "FROM scratch");
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var result = await service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context,
            Dockerfile = dockerfile
        });

        result.Success.Should().BeTrue();
        driver.ImageBuildRequests.Should().ContainSingle()
            .Which.Dockerfile.Should().Be(Path.GetFullPath(dockerfile));
    }

    [Fact]
    public async Task BuildAsync_ShouldPassAllSupportedOptionsToDriver()
    {
        var context = _workspace.CreateDirectory("options-context");
        var dockerfile = _workspace.WriteFile(Path.Combine("options-context", "Dockerfile.custom"), "FROM scratch");
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);
        var buildArgs = new Dictionary<string, string> { ["TOKEN"] = "secret-value" };
        var labels = new Dictionary<string, string> { ["org.example.build"] = "yes" };

        var result = await service.BuildAsync(new ImageBuildRequest
        {
            Tag = "registry.local/app:1.2",
            ContextPath = context,
            Dockerfile = "Dockerfile.custom",
            BuildArgs = buildArgs,
            Target = "runtime",
            Labels = labels,
            NoCache = true,
            Pull = true
        });

        result.Tag.Should().Be("registry.local/app:1.2");
        var sent = driver.ImageBuildRequests.Should().ContainSingle().Subject;
        sent.Tag.Should().Be("registry.local/app:1.2");
        sent.ContextPath.Should().Be(Path.GetFullPath(context));
        sent.Dockerfile.Should().Be(Path.GetFullPath(dockerfile));
        sent.BuildArgs.Should().BeEquivalentTo(buildArgs);
        sent.Target.Should().Be("runtime");
        sent.Labels.Should().BeEquivalentTo(labels);
        sent.NoCache.Should().BeTrue();
        sent.Pull.Should().BeTrue();
    }

    [Fact]
    public async Task BuildAsync_ShouldReturnSuccessWithRedactedCombinedOutput()
    {
        var context = _workspace.CreateDirectory("success-context");
        var driver = new FakeDriver
        {
            OnBuildImage = (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                0,
                "value=supersecret123 key=TOKEN",
                "warning: secret and supersecret123",
                TimedOut: false))
        };
        var service = new ImageBuildService(driver);

        var result = await service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context,
            BuildArgs = new Dictionary<string, string>
            {
                ["TOKEN"] = "supersecret123",
                ["OTHER"] = "secret"
            }
        });

        result.Success.Should().BeTrue();
        result.Tag.Should().Be("app:latest");
        result.Output.Should().Be("value=*** key=TOKEN\nwarning: *** and ***");
        result.Truncated.Should().BeFalse();
        result.ExitCode.Should().Be(0);
        result.FailureKind.Should().BeNull();
        result.Output.Should().NotContain("supersecret123");
        result.Output.Should().NotContain("secret");
    }

    [Fact]
    public async Task BuildAsync_ShouldReturnActionableRedactedOutputOnBuildFailure()
    {
        var context = _workspace.CreateDirectory("failure-context");
        var driver = new FakeDriver
        {
            OnBuildImage = (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                1,
                "Step 1/2 : RUN echo secret-value",
                "ERROR: dockerfile failed using secret-value",
                TimedOut: false))
        };
        var service = new ImageBuildService(driver);

        var result = await service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context,
            BuildArgs = new Dictionary<string, string> { ["TOKEN"] = "secret-value" }
        });

        result.Success.Should().BeFalse();
        result.ExitCode.Should().Be(1);
        result.FailureKind.Should().Be(ImageBuildFailureKinds.BuildFailed);
        result.Output.Should().Contain("Step 1/2");
        result.Output.Should().Contain("ERROR: dockerfile failed");
        result.Output.Should().NotContain("secret-value");
        result.Output.Should().Contain("***");
        result.Truncated.Should().BeFalse();
    }

    [Fact]
    public async Task BuildAsync_ShouldProvideFallbackOutputWhenBuildFailureIsSilent()
    {
        var context = _workspace.CreateDirectory("silent-failure-context");
        var driver = new FakeDriver
        {
            OnBuildImage = (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                7,
                string.Empty,
                "   ",
                TimedOut: false))
        };
        var service = new ImageBuildService(driver);

        var result = await service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context
        });

        result.Success.Should().BeFalse();
        result.ExitCode.Should().Be(7);
        result.FailureKind.Should().Be(ImageBuildFailureKinds.BuildFailed);
        result.Output.Should().Contain("exit code 7");
    }

    [Theory]
    [InlineData("WSLC_E_REGISTRY_BLOCKED_BY_POLICY")]
    [InlineData("denied by policy")]
    [InlineData("blocked by policy")]
    [InlineData("could not resolve image due to policy")]
    public async Task BuildAsync_ShouldClassifyPolicyDenialsWithGuidance(string marker)
    {
        var context = _workspace.CreateDirectory("policy-context");
        var driver = new FakeDriver
        {
            OnBuildImage = (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                1,
                string.Empty,
                $"failed: {marker} while using secret-value",
                TimedOut: false))
        };
        var service = new ImageBuildService(driver);

        var result = await service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context,
            BuildArgs = new Dictionary<string, string> { ["TOKEN"] = "secret-value" }
        });

        result.Success.Should().BeFalse();
        result.ExitCode.Should().Be(1);
        result.FailureKind.Should().Be(ImageBuildFailureKinds.PolicyBlocked);
        result.Output.Should().Contain("WSLContainerRegistryAllowlist");
        result.Output.Should().Contain("allowlisted base image");
        result.Output.Should().Contain(marker);
        result.Output.Should().NotContain("secret-value");
        result.Output.Should().Contain("***");
    }

    [Fact]
    public async Task BuildAsync_ShouldTruncateOutputToBoundedTail()
    {
        var context = _workspace.CreateDirectory("truncate-context");
        var longOutput = "START-MARKER" + new string('a', 300_000) + "TAIL-MARKER";
        var driver = new FakeDriver
        {
            OnBuildImage = (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                0,
                longOutput,
                string.Empty,
                TimedOut: false))
        };
        var service = new ImageBuildService(driver);

        var result = await service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context
        });

        result.Success.Should().BeTrue();
        result.Truncated.Should().BeTrue();
        result.Output.Should().EndWith("TAIL-MARKER");
        Encoding.UTF8.GetByteCount(result.Output).Should().Be(ImageBuildService.MaxOutputBytes);
        result.Output.Should().NotContain("START-MARKER");
    }

    [Fact]
    public async Task BuildAsync_ShouldTruncateUnicodeOutputOnCharacterBoundary()
    {
        var context = _workspace.CreateDirectory("truncate-unicode-context");
        var longOutput = string.Concat(Enumerable.Repeat("\U0001F600", 100_000));
        var driver = new FakeDriver
        {
            OnBuildImage = (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                0,
                longOutput,
                string.Empty,
                TimedOut: false))
        };
        var service = new ImageBuildService(driver);

        var result = await service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context
        });

        result.Truncated.Should().BeTrue();
        Encoding.UTF8.GetByteCount(result.Output).Should().Be(ImageBuildService.MaxOutputBytes);
        result.Output.Should().EndWith("😀");
        result.Output.EnumerateRunes().Should().OnlyContain(rune => rune.Value == 0x1F600);
    }

    [Fact]
    public async Task BuildAsync_ShouldRejectBlankBuildArgumentName()
    {
        var context = _workspace.CreateDirectory("blank-build-arg-context");
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);

        var act = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context,
            BuildArgs = new Dictionary<string, string> { [" "] = "secret-value" }
        });

        var exception = await act.Should().ThrowAsync<ImageBuildValidationException>();
        exception.Which.Message.Should().NotContain("secret-value");
        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task BuildAsync_ShouldRedactBeforeTruncatingTail()
    {
        var context = _workspace.CreateDirectory("truncate-redaction-context");
        const string secret = "SECRET-VALUE-1234567890";
        var longOutput = new string('a', 300_000) + secret + "TAIL";
        var driver = new FakeDriver
        {
            OnBuildImage = (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                0,
                longOutput,
                string.Empty,
                TimedOut: false))
        };
        var service = new ImageBuildService(driver);

        var result = await service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context,
            BuildArgs = new Dictionary<string, string> { ["TOKEN"] = secret }
        });

        result.Truncated.Should().BeTrue();
        result.Output.Should().NotContain(secret);
        result.Output.Should().Contain("***TAIL");
        Encoding.UTF8.GetByteCount(result.Output).Should().BeLessThanOrEqualTo(ImageBuildService.MaxOutputBytes);
    }

    [Fact]
    public async Task BuildAsync_ShouldPreservePolicyGuidanceWhenOutputIsTruncated()
    {
        var context = _workspace.CreateDirectory("truncate-policy-context");
        var longOutput = new string('a', 300_000) + "WSLC_E_REGISTRY_BLOCKED_BY_POLICY";
        var driver = new FakeDriver
        {
            OnBuildImage = (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                1,
                longOutput,
                string.Empty,
                TimedOut: false))
        };
        var service = new ImageBuildService(driver);

        var result = await service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context
        });

        result.FailureKind.Should().Be(ImageBuildFailureKinds.PolicyBlocked);
        result.Truncated.Should().BeTrue();
        result.Output.Should().Contain("WSLContainerRegistryAllowlist");
        Encoding.UTF8.GetByteCount(result.Output).Should().BeLessThanOrEqualTo(ImageBuildService.MaxOutputBytes);
    }

    [Fact]
    public async Task BuildAsync_ShouldReportTimeoutWithRedactedPartialOutput()
    {
        var context = _workspace.CreateDirectory("timeout-context");
        var driver = new FakeDriver
        {
            OnBuildImage = (_, _) => Task.FromResult(new ImageBuildExecutionResult(
                -1,
                "partial output with secret-value",
                "killed",
                TimedOut: true))
        };
        var service = new ImageBuildService(driver);

        var result = await service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context,
            BuildArgs = new Dictionary<string, string> { ["TOKEN"] = "secret-value" }
        });

        result.Success.Should().BeFalse();
        result.ExitCode.Should().Be(-1);
        result.FailureKind.Should().Be(ImageBuildFailureKinds.Timeout);
        result.Output.Should().Contain(
            $"timed out after {ImageBuildFailureGuidance.TimeoutMinutes} minutes");
        result.Output.Should().Contain("partial output with ***");
        result.Output.Should().NotContain("secret-value");
    }

    [Fact]
    public async Task BuildAsync_ShouldHonorCancellationAndPropagateWithoutCallingDriverWhenAlreadyCanceled()
    {
        var context = _workspace.CreateDirectory("cancel-pre-context");
        var driver = new FakeDriver();
        var service = new ImageBuildService(driver);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var act = () => service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context
        }, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        driver.ImageBuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task BuildAsync_ShouldCancelInFlightBuildAndPropagateCancellation()
    {
        var context = _workspace.CreateDirectory("cancel-inflight-context");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var driver = new FakeDriver
        {
            OnBuildImage = async (_, ct) =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new ImageBuildExecutionResult(0, string.Empty, string.Empty, false);
            }
        };
        var service = new ImageBuildService(driver);
        using var cts = new CancellationTokenSource();
        var buildTask = service.BuildAsync(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context
        }, cts.Token);

        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();

        await FluentActions.Awaiting(() => buildTask)
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("-")]
    [InlineData(" - ")]
    public void ResolveBuildPaths_ShouldKeepStdinDockerfileUnresolvedAndReportStdinIssue(string rawDockerfile)
    {
        var context = _workspace.CreateDirectory("stdin-dockerfile-context");
        _workspace.WriteFile(Path.Combine("stdin-dockerfile-context", "-"), "FROM scratch");

        var validation = ImageBuildService.ResolveBuildPaths(context, rawDockerfile);

        validation.ContextPath.Should().Be(Path.GetFullPath(context));
        validation.Dockerfile.Should().Be(rawDockerfile);
        validation.IsValid.Should().BeFalse();
        validation.Issues.Should().ContainSingle(issue =>
            issue.Setting == "build.dockerfile"
            && issue.Message.Contains("stdin", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(".")]
    [InlineData("./app")]
    public void ResolveBuildPaths_ShouldLeaveDockerfileUnresolvedWhenRelativeContextHasNoProjectDirectory(
        string rawContext)
    {
        var validation = ImageBuildService.ResolveBuildPaths(rawContext, Path.Combine("docker", "Dockerfile"));

        validation.ContextPath.Should().Be(rawContext);
        validation.Dockerfile.Should().Be(Path.Combine("docker", "Dockerfile"));
        validation.IsValid.Should().BeFalse();
        validation.Issues.Should().ContainSingle(issue =>
            issue.Setting == "build.context"
            && issue.Message.Contains("no Compose project directory", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ResolveBuildPaths_ShouldKeepExistingPathResolutionForAbsoluteContext()
    {
        var context = _workspace.CreateDirectory("resolved-context");
        var existing = _workspace.WriteFile(Path.Combine("resolved-context", "docker", "Dockerfile.dev"), "FROM scratch");

        var valid = ImageBuildService.ResolveBuildPaths(context, Path.Combine("docker", "Dockerfile.dev"));
        valid.IsValid.Should().BeTrue();
        valid.ContextPath.Should().Be(Path.GetFullPath(context));
        valid.Dockerfile.Should().Be(Path.GetFullPath(existing));

        var missing = ImageBuildService.ResolveBuildPaths(context, "missing.Dockerfile");
        missing.IsValid.Should().BeFalse();
        missing.Dockerfile.Should().Be(Path.GetFullPath(Path.Combine(context, "missing.Dockerfile")));
        missing.Issues.Should().ContainSingle(issue =>
            issue.Setting == "build.dockerfile"
            && issue.Message.Contains("existing file", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveBuildPaths_ShouldReportMissingContextPath(string rawContext)
    {
        var validation = ImageBuildService.ResolveBuildPaths(rawContext);

        validation.IsValid.Should().BeFalse();
        validation.ContextPath.Should().Be(rawContext);
        validation.Issues.Should().ContainSingle(issue =>
            issue.Setting == "build.context"
            && issue.Message == "A Build Context path is required.");
    }

    [Theory]
    [InlineData("-", "stdin")]
    [InlineData(" - ", "stdin")]
    [InlineData(@"\\?\C:\temp", "device namespace")]
    [InlineData(@"\\.\C:\temp", "device namespace")]
    [InlineData("//?/C:/temp", "device namespace")]
    [InlineData("//./C:/temp", "device namespace")]
    public void ResolveBuildPaths_ShouldReportRejectedContextWithSameMessageAsValidation(
        string rawContext,
        string expectedFragment)
    {
        var validation = ImageBuildService.ResolveBuildPaths(rawContext);
        var exception = FluentActions.Invoking(() => ImageBuildService.ValidateAndNormalize(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = rawContext
        })).Should().Throw<ImageBuildValidationException>().Which;

        validation.IsValid.Should().BeFalse();
        validation.ContextPath.Should().Be(rawContext);
        var issue = validation.Issues.Should().ContainSingle(issue =>
            issue.Setting == "build.context"
            && issue.Message.Contains(expectedFragment, StringComparison.OrdinalIgnoreCase)).Subject;
        issue.Message.Should().Be(exception.Message);
    }

    [Fact]
    public void ResolveBuildPaths_ShouldReportControlCharactersInContextWithSameMessageAsValidation()
    {
        var rawContext = _workspace.Root + "\n";
        var validation = ImageBuildService.ResolveBuildPaths(rawContext);
        var exception = FluentActions.Invoking(() => ImageBuildService.ValidateAndNormalize(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = rawContext
        })).Should().Throw<ImageBuildValidationException>().Which;

        validation.IsValid.Should().BeFalse();
        validation.ContextPath.Should().Be(rawContext);
        var issue = validation.Issues.Should().ContainSingle(issue => issue.Setting == "build.context").Subject;
        issue.Message.Should().Contain("control characters");
        issue.Message.Should().Be(exception.Message);
    }

    [Fact]
    public void ResolveBuildPaths_ShouldReportMissingAndFileContextsWithSameMessagesAsValidation()
    {
        var missing = Path.Combine(_workspace.Root, "missing-context");
        var missingValidation = ImageBuildService.ResolveBuildPaths(missing);
        var missingException = FluentActions.Invoking(() => ImageBuildService.ValidateAndNormalize(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = missing
        })).Should().Throw<ImageBuildValidationException>().Which;

        missingValidation.IsValid.Should().BeFalse();
        missingValidation.ContextPath.Should().Be(missing);
        var missingIssue = missingValidation.Issues.Should().ContainSingle(issue =>
            issue.Setting == "build.context").Subject;
        missingIssue.Message.Should().Contain("existing directory");
        missingIssue.Message.Should().Be(missingException.Message);

        var file = _workspace.WriteFile("not-a-directory.txt", "content");
        var fileValidation = ImageBuildService.ResolveBuildPaths(file);
        var fileException = FluentActions.Invoking(() => ImageBuildService.ValidateAndNormalize(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = file
        })).Should().Throw<ImageBuildValidationException>().Which;

        fileValidation.IsValid.Should().BeFalse();
        fileValidation.ContextPath.Should().Be(file);
        var fileIssue = fileValidation.Issues.Should().ContainSingle(issue =>
            issue.Setting == "build.context").Subject;
        fileIssue.Message.Should().Contain("existing directory");
        fileIssue.Message.Should().Be(fileException.Message);
    }

    [Fact]
    public void ResolveBuildPaths_ShouldResolveRelativeContextAgainstProjectDirectory()
    {
        var projectDirectory = _workspace.CreateDirectory("relative-project");
        var contextDirectory = _workspace.CreateDirectory(Path.Combine("relative-project", "context"));
        var dockerfile = _workspace.WriteFile(
            Path.Combine("relative-project", "context", "Dockerfile"),
            "FROM scratch");

        var validation = ImageBuildService.ResolveBuildPaths("context", "Dockerfile", projectDirectory);

        validation.IsValid.Should().BeTrue();
        validation.ContextPath.Should().Be(Path.GetFullPath(contextDirectory));
        validation.Dockerfile.Should().Be(Path.GetFullPath(dockerfile));
        validation.Issues.Should().BeEmpty();
    }

    [Fact]
    public void ResolveBuildPaths_ShouldKeepResolvedCandidateWhenRelativeContextIsMissing()
    {
        var projectDirectory = _workspace.CreateDirectory("relative-missing-project");

        var validation = ImageBuildService.ResolveBuildPaths("missing-context", "Dockerfile", projectDirectory);

        validation.IsValid.Should().BeFalse();
        validation.ContextPath.Should().Be(Path.GetFullPath(Path.Combine(projectDirectory, "missing-context")));
        validation.Dockerfile.Should().Be(Path.GetFullPath("Dockerfile", validation.ContextPath));
        validation.Issues.Should().ContainSingle(issue =>
            issue.Setting == "build.context"
            && issue.Message.Contains("existing directory", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ResolveBuildPaths_ShouldUseSameDockerfileValidationMessagesAsThrowingPath()
    {
        var context = _workspace.CreateDirectory("dockerfile-message-context");
        Directory.CreateDirectory(Path.Combine(context, "dir-as-dockerfile"));

        var cases = new (string Dockerfile, string Fragment)[]
        {
            ("-", "stdin"),
            (" - ", "stdin"),
            (@"\\?\C:\temp\Dockerfile", "device namespace"),
            (@"\\.\C:\temp\Dockerfile", "device namespace"),
            ("bad\nDockerfile", "control characters"),
            ("missing.Dockerfile", "existing file"),
            ("dir-as-dockerfile", "existing file")
        };

        foreach (var (dockerfile, fragment) in cases)
        {
            var validation = ImageBuildService.ResolveBuildPaths(context, dockerfile);
            var exception = FluentActions.Invoking(() => ImageBuildService.ValidateAndNormalize(new ImageBuildRequest
            {
                Tag = "app:latest",
                ContextPath = context,
                Dockerfile = dockerfile
            })).Should().Throw<ImageBuildValidationException>().Which;

            validation.IsValid.Should().BeFalse();
            var issue = validation.Issues.Should().ContainSingle(issue =>
                issue.Setting == "build.dockerfile").Subject;
            issue.Message.Should().Contain(fragment);
            issue.Message.Should().Be(exception.Message);
        }
    }

    [Fact]
    public void ResolveBuildPaths_ShouldResolveDockerfileVariantsLikeDirectValidation()
    {
        var context = _workspace.CreateDirectory(Path.Combine("variants", "context"));
        var relative = _workspace.WriteFile(Path.Combine("variants", "context", "docker", "Dockerfile.dev"), "FROM scratch");
        var parent = _workspace.WriteFile(Path.Combine("variants", "shared", "Dockerfile.parent"), "FROM scratch");
        var absolute = _workspace.WriteFile(Path.Combine("elsewhere", "Dockerfile.absolute"), "FROM scratch");

        var relativeDockerfile = Path.Combine("docker", "Dockerfile.dev");
        var relativeValidation = ImageBuildService.ResolveBuildPaths(context, relativeDockerfile);
        relativeValidation.IsValid.Should().BeTrue();
        relativeValidation.Dockerfile.Should().Be(Path.GetFullPath(relative));

        var parentDockerfile = Path.Combine("..", "shared", "Dockerfile.parent");
        var parentValidation = ImageBuildService.ResolveBuildPaths(context, parentDockerfile);
        parentValidation.IsValid.Should().BeTrue();
        parentValidation.Dockerfile.Should().Be(Path.GetFullPath(parent));

        var absoluteValidation = ImageBuildService.ResolveBuildPaths(context, absolute);
        absoluteValidation.IsValid.Should().BeTrue();
        absoluteValidation.Dockerfile.Should().Be(Path.GetFullPath(absolute));

        var normalized = ImageBuildService.ValidateAndNormalize(new ImageBuildRequest
        {
            Tag = "app:latest",
            ContextPath = context,
            Dockerfile = relativeDockerfile
        });
        normalized.ContextPath.Should().Be(relativeValidation.ContextPath);
        normalized.Dockerfile.Should().Be(relativeValidation.Dockerfile);
    }

    [Fact]
    public void ImageBuildRuntimeSources_ShouldNotLogCommandsOrArguments()
    {
        var servicePath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../src/WinContainers.Runtime/ImageBuildService.cs"));
        var serviceSource = File.ReadAllText(servicePath);
        serviceSource.Should().NotContain("Console.");
        serviceSource.Should().NotContain("Trace.");
        serviceSource.Should().NotContain("ILogger");
        serviceSource.Should().NotContain("Debug.");
    }

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "wincontainer-image-build-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string CreateDirectory(string relativePath)
        {
            var path = Path.IsPathRooted(relativePath) ? relativePath : Path.Combine(Root, relativePath);
            Directory.CreateDirectory(path);
            return path;
        }

        public string WriteFile(string relativePath, string content)
        {
            var path = Path.IsPathRooted(relativePath) ? relativePath : Path.Combine(Root, relativePath);
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.WriteAllText(path, content);
            return path;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
