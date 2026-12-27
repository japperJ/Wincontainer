using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using WinContainers.Core;
using WinContainers.Core.Models;
using WinContainers.Runtime;
using WinContainers.Service.Host;
using WinContainers.Service.Mcp;

namespace WinContainers.Tests.Integration;

[Collection(ServiceHostCollection.Name)]
public sealed class ImageBuildRestTests : ServiceHostTestBase
{
    private const string SecretValue = "image-build-secret-do-not-leak";

    [Fact]
    public async Task PostBuild_ShouldReturnRedactedSuccessContract()
    {
        using var workspace = new TempWorkspace();
        var context = workspace.CreateDirectory("context");
        workspace.WriteFile(Path.Combine("context", "Dockerfile"), "FROM scratch");
        var driver = new ImageBuildRestDriver
        {
            OnBuild = request => new ImageBuildExecutionResult(
                0,
                $"built {request.Tag} with TOKEN={SecretValue}",
                $"warning: {SecretValue}",
                TimedOut: false)
        };
        var logger = new RecordingRequestLogger();

        await WithHostAsync(driver, logger, async client =>
        {
            using var response = await client.PostAsJsonAsync("/api/images/build", new
            {
                tag = "app:latest",
                contextPath = context,
                dockerfile = "Dockerfile",
                buildArgs = new Dictionary<string, string> { ["TOKEN"] = SecretValue },
                target = "runtime",
                labels = new Dictionary<string, string> { ["org.example.build"] = "yes" },
                noCache = true,
                pull = true
            });

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var body = await response.Content.ReadAsStringAsync();
            body.Should().NotContain(SecretValue);
            body.Should().Contain("TOKEN");
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            root.GetProperty("success").GetBoolean().Should().BeTrue();
            root.GetProperty("tag").GetString().Should().Be("app:latest");
            root.GetProperty("output").GetString().Should().Contain("***");
            root.GetProperty("output").GetString().Should().Contain("TOKEN");
            root.GetProperty("output").GetString().Should().NotContain(SecretValue);
            root.GetProperty("truncated").GetBoolean().Should().BeFalse();
            root.GetProperty("exitCode").GetInt32().Should().Be(0);
            root.TryGetProperty("failureKind", out _).Should().BeFalse();

            var sent = driver.BuildRequests.Should().ContainSingle().Subject;
            sent.ContextPath.Should().Be(Path.GetFullPath(context));
            sent.Dockerfile.Should().Be(Path.GetFullPath(Path.Combine(context, "Dockerfile")));
            sent.BuildArgs!["TOKEN"].Should().Be(SecretValue);
            sent.Target.Should().Be("runtime");
            sent.Labels!["org.example.build"].Should().Be("yes");
            sent.NoCache.Should().BeTrue();
            sent.Pull.Should().BeTrue();

            foreach (var logged in logger.Logs)
            {
                logged.Should().NotContain(SecretValue);
                logged.Should().NotContain("--build-arg");
            }
        });
    }

    [Fact]
    public async Task PostBuild_ShouldReturnExecutedFailureWithRedactedBoundedOutput()
    {
        using var workspace = new TempWorkspace();
        var context = workspace.CreateDirectory("failure-context");
        var driver = new ImageBuildRestDriver
        {
            OnBuild = _ => new ImageBuildExecutionResult(
                1,
                "Step 1/2 : RUN echo " + SecretValue,
                "ERROR: dockerfile build failed using " + SecretValue,
                TimedOut: false)
        };

        await WithHostAsync(driver, null, async client =>
        {
            using var response = await client.PostAsJsonAsync("/api/images/build", new
            {
                tag = "app:latest",
                contextPath = context,
                buildArgs = new Dictionary<string, string> { ["TOKEN"] = SecretValue }
            });

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            var body = await response.Content.ReadAsStringAsync();
            body.Should().NotContain(SecretValue);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            root.GetProperty("success").GetBoolean().Should().BeFalse();
            root.GetProperty("failureKind").GetString().Should().Be("build_failed");
            root.GetProperty("output").GetString().Should().Contain("ERROR: dockerfile build failed");
            root.GetProperty("output").GetString().Should().NotContain(SecretValue);
            root.GetProperty("truncated").GetBoolean().Should().BeFalse();
            root.GetProperty("exitCode").GetInt32().Should().Be(1);
        });
    }

    [Fact]
    public async Task PostBuild_ShouldReturn403PolicyBlockedWithGuidanceAndRedactedError()
    {
        using var workspace = new TempWorkspace();
        var context = workspace.CreateDirectory("policy-context");
        var driver = new ImageBuildRestDriver
        {
            OnBuild = _ => new ImageBuildExecutionResult(
                1,
                string.Empty,
                $"WSLC_E_REGISTRY_BLOCKED_BY_POLICY response for secret {SecretValue}",
                TimedOut: false)
        };

        await WithHostAsync(driver, null, async client =>
        {
            using var response = await client.PostAsJsonAsync("/api/images/build", new
            {
                tag = "app:latest",
                contextPath = context,
                buildArgs = new Dictionary<string, string> { ["TOKEN"] = SecretValue }
            });

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var body = await response.Content.ReadAsStringAsync();
            body.Should().NotContain(SecretValue);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            root.GetProperty("failureKind").GetString().Should().Be("policy_blocked");
            var error = root.GetProperty("error").GetString()!;
            error.Should().Contain("WSLContainerRegistryAllowlist");
            error.Should().Contain("allowlisted base image");
            error.Should().Contain("***");
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("relative\\context")]
    public async Task PostBuild_ShouldReturn400ForInvalidContextAndNotInvokeDriver(string contextPath)
    {
        var driver = new ImageBuildRestDriver();
        await WithHostAsync(driver, null, async client =>
        {
            using var response = await client.PostAsJsonAsync("/api/images/build", new
            {
                tag = "app:latest",
                contextPath
            });

            response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("error").GetString().Should().Contain("Build Context");
        });
        driver.BuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task PostBuild_ShouldReturn400ForMissingTagAndDockerfile()
    {
        using var workspace = new TempWorkspace();
        var context = workspace.CreateDirectory("validation-context");
        var driver = new ImageBuildRestDriver();
        await WithHostAsync(driver, null, async client =>
        {
            using var missingTag = await client.PostAsJsonAsync("/api/images/build", new
            {
                contextPath = context
            });
            missingTag.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using (var doc = JsonDocument.Parse(await missingTag.Content.ReadAsStringAsync()))
            {
                doc.RootElement.GetProperty("error").GetString().Should().Contain("tag");
            }

            using var missingDockerfile = await client.PostAsJsonAsync("/api/images/build", new
            {
                tag = "app:latest",
                contextPath = context,
                dockerfile = "missing.Dockerfile"
            });
            missingDockerfile.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using (var doc = JsonDocument.Parse(await missingDockerfile.Content.ReadAsStringAsync()))
            {
                doc.RootElement.GetProperty("error").GetString().Should().Contain("Dockerfile");
            }
        });
        driver.BuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task PostBuild_ShouldReturn400ForInvalidTagTargetAndNullValues()
    {
        using var workspace = new TempWorkspace();
        var context = workspace.CreateDirectory("identity-validation-context");
        var driver = new ImageBuildRestDriver();
        await WithHostAsync(driver, null, async client =>
        {
            using var invalidTag = await client.PostAsJsonAsync("/api/images/build", new
            {
                tag = "bad tag",
                contextPath = context
            });
            invalidTag.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using (var doc = JsonDocument.Parse(await invalidTag.Content.ReadAsStringAsync()))
            {
                doc.RootElement.GetProperty("error").GetString().Should().Contain("Image name or id");
            }

            using var invalidTarget = await client.PostAsJsonAsync("/api/images/build", new
            {
                tag = "app:latest",
                contextPath = context,
                target = "bad target"
            });
            invalidTarget.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using (var doc = JsonDocument.Parse(await invalidTarget.Content.ReadAsStringAsync()))
            {
                doc.RootElement.GetProperty("error").GetString().Should().Contain("Image build target");
            }

            using var nullBuildArg = await client.PostAsJsonAsync("/api/images/build", new
            {
                tag = "app:latest",
                contextPath = context,
                buildArgs = new Dictionary<string, string?> { ["TOKEN"] = null }
            });
            nullBuildArg.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using (var doc = JsonDocument.Parse(await nullBuildArg.Content.ReadAsStringAsync()))
            {
                doc.RootElement.GetProperty("error").GetString().Should().Contain("Build Argument values cannot be null");
            }

            using var nullLabel = await client.PostAsJsonAsync("/api/images/build", new
            {
                tag = "app:latest",
                contextPath = context,
                labels = new Dictionary<string, string?> { ["org.example.secret"] = null }
            });
            nullLabel.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var nullLabelBody = await nullLabel.Content.ReadAsStringAsync();
            using (var doc = JsonDocument.Parse(nullLabelBody))
            {
                doc.RootElement.GetProperty("error").GetString().Should().Contain("Label values cannot be null");
            }
            nullLabelBody.Should().NotContain("org.example.secret");
        });
        driver.BuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task PostBuild_ShouldReturn400ForInvalidRequestBody()
    {
        var driver = new ImageBuildRestDriver();
        await WithHostAsync(driver, null, async client =>
        {
            using var invalidJson = await client.PostAsync(
                "/api/images/build",
                new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"));
            invalidJson.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using (var doc = JsonDocument.Parse(await invalidJson.Content.ReadAsStringAsync()))
            {
                doc.RootElement.GetProperty("error").GetString().Should().NotBeNullOrWhiteSpace();
            }

            using var wrongContentType = await client.PostAsync(
                "/api/images/build",
                new StringContent("tag=app", System.Text.Encoding.UTF8, "text/plain"));
            wrongContentType.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            using (var doc = JsonDocument.Parse(await wrongContentType.Content.ReadAsStringAsync()))
            {
                doc.RootElement.GetProperty("error").GetString().Should().NotBeNullOrWhiteSpace();
            }
        });
        driver.BuildRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task McpBuildImage_ShouldRegisterCanonicalSchemaAndExecuteWithoutElicitation()
    {
        using var workspace = new TempWorkspace();
        var context = workspace.CreateDirectory("mcp-context");
        workspace.WriteFile(Path.Combine("mcp-context", "Dockerfile"), "FROM scratch");
        var driver = new ImageBuildRestDriver
        {
            OnBuild = request => new ImageBuildExecutionResult(
                0,
                $"built {request.Tag} TOKEN={SecretValue}",
                $"warning {SecretValue}",
                TimedOut: false)
        };
        var logger = new RecordingRequestLogger { McpLoggingEnabled = true };
        var originalPolicy = McpDestructiveConfirmationPolicy.Enabled;
        McpDestructiveConfirmationPolicy.SetEnabled(true);

        try
        {
            await WithHostAsync(driver, logger, async client =>
            {
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                await InitializeMcpAsync(client);

                using var toolsResponse = await client.PostAsync("/mcp", CreateMcpToolsListRequest());
                toolsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
                using var toolsDoc = ParseMcpEnvelope(await toolsResponse.Content.ReadAsStringAsync());
                var tools = toolsDoc.RootElement.GetProperty("result").GetProperty("tools");
                var buildTool = tools.EnumerateArray()
                    .Single(tool => tool.GetProperty("name").GetString() == "build_image");
                var schema = buildTool.GetProperty("inputSchema");
                var properties = schema.GetProperty("properties");
                properties.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(
                [
                    "tag", "contextPath", "dockerfile", "buildArgs", "target", "labels", "noCache", "pull"
                ]);
                SchemaTypeIncludes(properties.GetProperty("tag"), "string");
                SchemaTypeIncludes(properties.GetProperty("contextPath"), "string");
                SchemaTypeIncludes(properties.GetProperty("dockerfile"), "string");
                SchemaTypeIncludes(properties.GetProperty("buildArgs"), "object");
                SchemaTypeIncludes(properties.GetProperty("target"), "string");
                SchemaTypeIncludes(properties.GetProperty("labels"), "object");
                SchemaTypeIncludes(properties.GetProperty("noCache"), "boolean");
                SchemaTypeIncludes(properties.GetProperty("pull"), "boolean");
                schema.GetProperty("required").EnumerateArray()
                    .Select(value => value.GetString())
                    .Should().BeEquivalentTo(["tag", "contextPath"]);
                buildTool.GetProperty("description").GetString().Should()
                    .Contain("Build Context").And.Contain("Build Arguments");
                buildTool.GetProperty("description").GetString().Should().NotContain("build context");
                properties.GetProperty("contextPath").GetProperty("description").GetString().Should().Contain("Build Context");
                properties.GetProperty("dockerfile").GetProperty("description").GetString().Should().Contain("Build Context");
                properties.GetProperty("buildArgs").GetProperty("description").GetString().Should().Contain("Build Arguments");

                using var callResponse = await client.PostAsync(
                    "/mcp",
                    CreateMcpToolCallRequest("build_image", new
                    {
                        tag = "app:latest",
                        contextPath = context,
                        dockerfile = "Dockerfile",
                        buildArgs = new Dictionary<string, string> { ["TOKEN"] = SecretValue },
                        target = "runtime",
                        labels = new Dictionary<string, string> { ["org.example.build"] = "yes" },
                        noCache = true,
                        pull = true
                    }));
                callResponse.StatusCode.Should().Be(HttpStatusCode.OK);
                var callBody = await callResponse.Content.ReadAsStringAsync();
                callBody.Should().NotContain(SecretValue);
                callBody.Should().NotContain("elicitation");
                var text = ExtractMcpText(callBody);
                text.Should().NotContain(SecretValue);
                using var resultDoc = JsonDocument.Parse(text);
                var root = resultDoc.RootElement;
                root.GetProperty("success").GetBoolean().Should().BeTrue();
                root.GetProperty("tag").GetString().Should().Be("app:latest");
                root.GetProperty("output").GetString().Should().Contain("***");
                root.GetProperty("output").GetString().Should().NotContain(SecretValue);
                root.GetProperty("truncated").GetBoolean().Should().BeFalse();
                root.GetProperty("exitCode").GetInt32().Should().Be(0);
                root.TryGetProperty("failureKind", out _).Should().BeFalse();

                var sent = driver.BuildRequests.Should().ContainSingle().Subject;
                sent.ContextPath.Should().Be(Path.GetFullPath(context));
                sent.Dockerfile.Should().Be(Path.GetFullPath(Path.Combine(context, "Dockerfile")));
                sent.BuildArgs!["TOKEN"].Should().Be(SecretValue);
                sent.Target.Should().Be("runtime");
                sent.Labels!["org.example.build"].Should().Be("yes");
                sent.NoCache.Should().BeTrue();
                sent.Pull.Should().BeTrue();
            });
        }
        finally
        {
            McpDestructiveConfirmationPolicy.SetEnabled(originalPolicy);
        }

        logger.Logs.Should().NotBeEmpty();
        logger.Logs.Should().Contain(log => log.Contains("/mcp [tools/call build_image]", StringComparison.Ordinal));
        logger.Logs.Should().Contain(log => log.EndsWith(" ok", StringComparison.Ordinal));
        foreach (var log in logger.Logs)
        {
            log.Should().NotContain(SecretValue);
            log.Should().NotContain("--build-arg");
        }
    }

    [Fact]
    public async Task McpBuildImage_ShouldReturnToolErrorForValidationWithoutInvokingDriver()
    {
        using var workspace = new TempWorkspace();
        workspace.CreateDirectory("mcp-validation-context");
        var driver = new ImageBuildRestDriver();
        var logger = new RecordingRequestLogger { McpLoggingEnabled = true };
        var originalPolicy = McpDestructiveConfirmationPolicy.Enabled;
        McpDestructiveConfirmationPolicy.SetEnabled(true);

        try
        {
            await WithHostAsync(driver, logger, async client =>
            {
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                await InitializeMcpAsync(client);

                using var response = await client.PostAsync(
                    "/mcp",
                    CreateMcpToolCallRequest("build_image", new
                    {
                        tag = "app:latest",
                        contextPath = "-",
                        buildArgs = new Dictionary<string, string> { ["TOKEN"] = SecretValue }
                    }));
                response.StatusCode.Should().Be(HttpStatusCode.OK);
                var body = await response.Content.ReadAsStringAsync();
                body.Should().NotContain(SecretValue);
                using var envelope = ParseMcpEnvelope(body);
                envelope.RootElement.GetProperty("result").GetProperty("isError").GetBoolean().Should().BeTrue();
                ExtractMcpText(body).Should().Contain("Build Context");
            });
        }
        finally
        {
            McpDestructiveConfirmationPolicy.SetEnabled(originalPolicy);
        }

        driver.BuildRequests.Should().BeEmpty();
        logger.Logs.Should().NotBeEmpty();
        foreach (var log in logger.Logs)
        {
            log.Should().NotContain(SecretValue);
            log.Should().NotContain("--build-arg");
        }
    }

    [Fact]
    public async Task McpBuildImage_ShouldRedactExecutedFailureOutputAndLogs()
    {
        using var workspace = new TempWorkspace();
        var context = workspace.CreateDirectory("mcp-failure-context");
        var driver = new ImageBuildRestDriver
        {
            OnBuild = _ => new ImageBuildExecutionResult(
                1,
                $"Step 1/2 : RUN echo {SecretValue}",
                $"ERROR: dockerfile build failed using {SecretValue}",
                TimedOut: false)
        };
        var logger = new RecordingRequestLogger { McpLoggingEnabled = true };
        var originalPolicy = McpDestructiveConfirmationPolicy.Enabled;
        McpDestructiveConfirmationPolicy.SetEnabled(true);

        try
        {
            await WithHostAsync(driver, logger, async client =>
            {
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                await InitializeMcpAsync(client);

                using var response = await client.PostAsync(
                    "/mcp",
                    CreateMcpToolCallRequest("build_image", new
                    {
                        tag = "app:latest",
                        contextPath = context,
                        buildArgs = new Dictionary<string, string> { ["TOKEN"] = SecretValue }
                    }));
                response.StatusCode.Should().Be(HttpStatusCode.OK);
                var body = await response.Content.ReadAsStringAsync();
                body.Should().NotContain(SecretValue);
                var text = ExtractMcpText(body);
                text.Should().NotContain(SecretValue);
                using var resultDoc = JsonDocument.Parse(text);
                var root = resultDoc.RootElement;
                root.GetProperty("success").GetBoolean().Should().BeFalse();
                root.GetProperty("tag").GetString().Should().Be("app:latest");
                root.GetProperty("failureKind").GetString().Should().Be("build_failed");
                var output = root.GetProperty("output").GetString()!;
                output.Should().Contain("ERROR: dockerfile build failed");
                output.Should().Contain("***");
                output.Should().NotContain(SecretValue);
                root.GetProperty("truncated").GetBoolean().Should().BeFalse();
                root.GetProperty("exitCode").GetInt32().Should().Be(1);
            });
        }
        finally
        {
            McpDestructiveConfirmationPolicy.SetEnabled(originalPolicy);
        }

        driver.BuildRequests.Should().ContainSingle();
        logger.Logs.Should().NotBeEmpty();
        foreach (var log in logger.Logs)
        {
            log.Should().NotContain(SecretValue);
            log.Should().NotContain("--build-arg");
        }
    }

    [Fact]
    public async Task McpBuildImage_ShouldClassifyPolicyDenialWithoutLeakingArguments()
    {
        using var workspace = new TempWorkspace();
        var context = workspace.CreateDirectory("mcp-policy-context");
        var driver = new ImageBuildRestDriver
        {
            OnBuild = _ => new ImageBuildExecutionResult(
                1,
                string.Empty,
                $"WSLC_E_REGISTRY_BLOCKED_BY_POLICY response for secret {SecretValue}",
                TimedOut: false)
        };
        var logger = new RecordingRequestLogger { McpLoggingEnabled = true };
        var originalPolicy = McpDestructiveConfirmationPolicy.Enabled;
        McpDestructiveConfirmationPolicy.SetEnabled(true);

        try
        {
            await WithHostAsync(driver, logger, async client =>
            {
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                await InitializeMcpAsync(client);

                using var response = await client.PostAsync(
                    "/mcp",
                    CreateMcpToolCallRequest("build_image", new
                    {
                        tag = "app:latest",
                        contextPath = context,
                        buildArgs = new Dictionary<string, string> { ["TOKEN"] = SecretValue }
                    }));
                response.StatusCode.Should().Be(HttpStatusCode.OK);
                var body = await response.Content.ReadAsStringAsync();
                body.Should().NotContain(SecretValue);
                var text = ExtractMcpText(body);
                text.Should().NotContain(SecretValue);
                using var resultDoc = JsonDocument.Parse(text);
                var root = resultDoc.RootElement;
                root.GetProperty("success").GetBoolean().Should().BeFalse();
                root.GetProperty("failureKind").GetString().Should().Be("policy_blocked");
                var output = root.GetProperty("output").GetString()!;
                output.Should().Contain("***");
                output.Should().Contain("WSLContainerRegistryAllowlist");
                output.Should().Contain("allowlisted base image");
                output.Should().NotContain(SecretValue);
            });
        }
        finally
        {
            McpDestructiveConfirmationPolicy.SetEnabled(originalPolicy);
        }

        logger.Logs.Should().NotBeEmpty();
        foreach (var log in logger.Logs)
        {
            log.Should().NotContain(SecretValue);
            log.Should().NotContain("--build-arg");
        }
    }

    [Fact]
    public async Task PostBuild_ShouldPropagateRequestAbortCancellationToDriverTokenizer()
    {
        using var workspace = new TempWorkspace();
        var context = workspace.CreateDirectory("cancel-context");
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var driver = new ImageBuildRestDriver
        {
            OnBuildAsync = async (_, ct) =>
            {
                started.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                }
                catch (OperationCanceledException)
                {
                    cancelled.TrySetResult(true);
                    throw;
                }

                return new ImageBuildExecutionResult(0, "completed", string.Empty, false);
            }
        };

        await WithHostAsync(driver, null, async client =>
        {
            using var requestCts = new CancellationTokenSource();
            var requestTask = client.PostAsJsonAsync(
                "/api/images/build",
                new
                {
                    tag = "app:latest",
                    contextPath = context,
                    buildArgs = new Dictionary<string, string> { ["TOKEN"] = SecretValue }
                },
                requestCts.Token);

            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            requestCts.Cancel();

            await FluentActions.Awaiting(() => requestTask)
                .Should().ThrowAsync<OperationCanceledException>();
            await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
        });
    }

    private static void SchemaTypeIncludes(JsonElement property, string expectedType)
    {
        var type = property.GetProperty("type");
        if (type.ValueKind == JsonValueKind.String)
        {
            type.GetString().Should().Be(expectedType);
            return;
        }

        type.EnumerateArray().Select(value => value.GetString()).Should().Contain(expectedType);
    }

    private static JsonDocument ParseMcpEnvelope(string body)
    {
        var dataLine = body
            .Split('\n')
            .Select(line => line.Trim())
            .First(line => line.StartsWith("data: ", StringComparison.Ordinal));
        return JsonDocument.Parse(dataLine["data: ".Length..]);
    }

    [Fact]
    public async Task RealWslc_ShouldBuildMinimalScratchImageWhenAvailable()
    {
        var driver = new WslcDriver();
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));

        if (!await driver.IsAvailableAsync(cts.Token))
            return;

        var capabilities = await driver.ProbeCapabilitiesAsync(cts.Token);
        if (!capabilities.Supports(WslcCapabilityNames.ImageBuild))
            return;

        using var workspace = new TempWorkspace();
        var context = workspace.CreateDirectory("real-build-context");
        workspace.WriteFile(
            Path.Combine("real-build-context", "Dockerfile"),
            """
            FROM scratch
            ARG GREETING=default
            COPY hello.txt /hello.txt
            """);
        workspace.WriteFile(Path.Combine("real-build-context", "hello.txt"), "hello from wincontainer build test");

        var tag = $"wincontainer-build-it-{Guid.NewGuid():N}:latest";
        var service = new ImageBuildService(driver);

        try
        {
            var result = await service.BuildAsync(new ImageBuildRequest
            {
                Tag = tag,
                ContextPath = context,
                BuildArgs = new Dictionary<string, string> { ["GREETING"] = "integration" }
            }, cts.Token);

            result.Success.Should().BeTrue(result.Output);
            result.Tag.Should().Be(tag);
            result.ExitCode.Should().Be(0);
            result.FailureKind.Should().BeNull();

            var identity = await driver.GetImageIdentityAsync(tag, cts.Token);
            identity.HasError.Should().BeFalse();
            identity.StableIdentity.Should().NotBeNullOrWhiteSpace();
        }
        finally
        {
            try
            {
                await driver.RemoveImageAsync(tag, CancellationToken.None);
            }
            catch
            {
                // Best-effort cleanup of the unique test image.
            }
        }
    }

    private static async Task WithHostAsync(
        IWslcDriver driver,
        IApiRequestLogger? requestLogger,
        Func<HttpClient, Task> test)
    {
        var originalPort = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT");
        var originalToken = Environment.GetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", "0");
        Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", string.Empty);

        var app = ServiceHost.Build([], requestLogger, driver);
        try
        {
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = CreateLoopbackUri(app.Urls.First()) };
            await test(client);
        }
        finally
        {
            await app.StopAsync();
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_PORT", originalPort);
            Environment.SetEnvironmentVariable("WINCONTAINERS_SERVICE_TOKEN", originalToken);
        }
    }

    private sealed class RecordingRequestLogger : IApiRequestLogger
    {
        public List<string> Logs { get; } = [];
        public bool McpEnabled { get; set; } = true;
        public bool AllowRemoteApiAccess { get; set; } = true;
        public bool McpLoggingEnabled { get; set; }

        public void LogRequest(string method, string path, string remoteIp, bool isRemote) =>
            Logs.Add($"{method} {path} {remoteIp} {isRemote}");

        public void LogMcpRequest(string methodInfo, string remoteIp, bool isRemote, string? outcome) =>
            Logs.Add($"{methodInfo} {remoteIp} {isRemote} {outcome}");
    }

    private sealed class TempWorkspace : IDisposable
    {
        public TempWorkspace()
        {
            Root = Path.Combine(
                Path.GetTempPath(),
                "wincontainer-image-build-integration",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string CreateDirectory(string relativePath)
        {
            var path = Path.Combine(Root, relativePath);
            Directory.CreateDirectory(path);
            return path;
        }

        public string WriteFile(string relativePath, string content)
        {
            var path = Path.Combine(Root, relativePath);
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

    private sealed class ImageBuildRestDriver : IWslcDriver
    {
        public Func<ImageBuildRequest, ImageBuildExecutionResult>? OnBuild { get; set; }
        public Func<ImageBuildRequest, CancellationToken, Task<ImageBuildExecutionResult>>? OnBuildAsync { get; set; }
        public List<ImageBuildRequest> BuildRequests { get; } = [];

        public Task<ImageBuildExecutionResult> BuildImageAsync(ImageBuildRequest request, CancellationToken ct)
        {
            BuildRequests.Add(request);
            if (OnBuildAsync is not null)
                return OnBuildAsync(request, ct);
            return Task.FromResult(OnBuild?.Invoke(request)
                ?? new ImageBuildExecutionResult(0, "build output", string.Empty, false));
        }

        public Task<bool> IsAvailableAsync(CancellationToken ct) => Task.FromResult(true);
        public Task<string> GetVersionAsync(CancellationToken ct) => Task.FromResult("wslc 3.0.5.0");
        public Task<WslcCapabilities> ProbeCapabilitiesAsync(CancellationToken ct) => Task.FromResult(WslcCapabilities.AllSupported());
        public Task<string> GetContainersAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> StartContainerAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> StopContainerAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> StopContainerAsync(string id, string? signal, int? timeoutSeconds, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RestartContainerAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RenameContainerAsync(string id, string name, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveContainerAsync(string id, bool force = false, CancellationToken ct = default) => Task.FromResult("ok");
        public Task<string> InspectContainerAsync(string id, CancellationToken ct) => Task.FromResult("{}");
        public Task<string> GetContainerLogsAsync(string id, int tail, CancellationToken ct) => Task.FromResult(string.Empty);
        public Task<string> GetImagesAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> PullImageAsync(string image, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> LoadImageAsync(string? tarPath, string? tarData, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveImageAsync(string id, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> InspectImageAsync(string id, CancellationToken ct) => Task.FromResult("{}");
        public Task<ImageIdentityEvidence> GetImageIdentityAsync(string image, CancellationToken ct) =>
            Task.FromResult(new ImageIdentityEvidence(image, ImageId: $"sha256:{image}"));
        public Task<string> GetVolumesAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> CreateVolumeAsync(string name, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> CreateVolumeAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveVolumeAsync(string name, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> InspectVolumeAsync(string name, CancellationToken ct) => Task.FromResult("{}");
        public Task<string> GetNetworksAsync(CancellationToken ct) => Task.FromResult("[]");
        public Task<string> InspectNetworkAsync(string name, CancellationToken ct) => Task.FromResult("[]");
        public Task<string> CreateNetworkAsync(string name, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> CreateNetworkAsync(string name, IReadOnlyDictionary<string, string> labels, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> ConnectNetworkAsync(string network, string container, IReadOnlyList<string>? aliases, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> RemoveNetworkAsync(string name, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> AddHostEntryAsync(string container, string hostname, string ip, CancellationToken ct) => Task.FromResult("ok");
        public Task<string> ExecCommandAsync(string id, string command, CancellationToken ct = default) => Task.FromResult(string.Empty);
        public Task<string> ExecShellAsync(string id, string shellCommand, string? shell = null, CancellationToken ct = default) => Task.FromResult(string.Empty);
        public Task<string> RunContainerAsync(string image, string? name = null, IEnumerable<string>? ports = null, IEnumerable<string>? volumes = null, IEnumerable<string>? env = null, CancellationToken ct = default, string? network = null, string? entrypoint = null, string? command = null) => Task.FromResult("ok");
        public Task<string> RunContainerAsync(ContainerRunSpec spec, CancellationToken ct) => Task.FromResult("ok");
    }
}
