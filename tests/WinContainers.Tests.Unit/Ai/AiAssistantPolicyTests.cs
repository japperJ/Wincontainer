using FluentAssertions;
using WinContainers.AI;

namespace WinContainers.Tests.Unit.Ai;

public class AiAssistantPolicyTests
{
    private static readonly AiProviderConfig DefaultProvider = new();

    [Fact]
    public void ResolveEnabled_ShouldDefaultToOff_WhenStoredValueIsAbsentAndThereIsNoEvidence()
    {
        var evidence = Evidence();

        AiAssistantPolicy.ResolveEnabled(null, evidence).Should().BeFalse();
    }

    public static TheoryData<AiProviderConfig> ConfiguredProviders => new()
    {
        new AiProviderConfig { ApiKey = "sk-test" },
        new AiProviderConfig { Endpoint = "http://localhost:8080/v1" },
        new AiProviderConfig { Model = "llama3" },
        new AiProviderConfig { Kind = AiProviderKind.Ollama },
    };

    [Theory]
    [MemberData(nameof(ConfiguredProviders))]
    public void ResolveEnabled_ShouldDefaultToOn_WhenStoredValueIsAbsentAndTheProviderIsConfigured(
        AiProviderConfig provider)
    {
        var evidence = Evidence(provider);

        AiAssistantPolicy.ResolveEnabled(null, evidence).Should().BeTrue();
    }

    [Fact]
    public void ResolveEnabled_ShouldDefaultToOn_WhenStoredValueIsAbsentAndChatHistoryExists()
    {
        var evidence = Evidence(hasChatHistory: true);

        AiAssistantPolicy.ResolveEnabled(null, evidence).Should().BeTrue();
    }

    [Fact]
    public void ResolveEnabled_ShouldDefaultToOn_WhenStoredValueIsAbsentAndThePanelWasOpen()
    {
        var evidence = Evidence(panelWasOpen: true);

        AiAssistantPolicy.ResolveEnabled(null, evidence).Should().BeTrue();
    }

    [Fact]
    public void ResolveEnabled_ShouldKeepAnExplicitOff_EvenWhenThereIsPriorUse()
    {
        var evidence = Evidence(
            new AiProviderConfig { ApiKey = "sk-test", Endpoint = "http://localhost:8080/v1", Model = "llama3" },
            hasChatHistory: true,
            panelWasOpen: true);

        AiAssistantPolicy.ResolveEnabled(false, evidence).Should().BeFalse();
    }

    [Fact]
    public void ResolveEnabled_ShouldKeepAnExplicitOn_WithoutPriorUse()
    {
        AiAssistantPolicy.ResolveEnabled(true, Evidence()).Should().BeTrue();
    }

    [Fact]
    public void Decide_ShouldRequireProviderSetup_ForTheDefaultProviderWithoutAKey()
    {
        var decision = AiAssistantPolicy.Decide(true, Evidence());

        decision.Enabled.Should().BeTrue();
        decision.EntryPointAvailable.Should().BeTrue();
        decision.ProviderSetupRequired.Should().BeTrue();
    }

    public static TheoryData<AiProviderConfig> ProvidersReadyForUse => new()
    {
        new AiProviderConfig { ApiKey = "sk-test" },
        new AiProviderConfig { Endpoint = "http://localhost:8080/v1" },
        new AiProviderConfig { Model = "llama3" },
        new AiProviderConfig { Kind = AiProviderKind.Ollama },
    };

    [Theory]
    [MemberData(nameof(ProvidersReadyForUse))]
    public void Decide_ShouldNotRequireProviderSetup_WhenTheProviderIsConfigured(AiProviderConfig provider)
    {
        var decision = AiAssistantPolicy.Decide(true, Evidence(provider));

        decision.ProviderSetupRequired.Should().BeFalse();
    }

    [Theory]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void Decide_ShouldRestoreThePanel_OnlyWhenEnabledAndSavedOpen(
        bool? storedValue,
        bool panelWasOpen,
        bool expectedRestore)
    {
        var evidence = Evidence(new AiProviderConfig { ApiKey = "sk-test" }, panelWasOpen: panelWasOpen);

        var decision = AiAssistantPolicy.Decide(storedValue, evidence);

        decision.ShouldRestorePanel.Should().Be(expectedRestore);
    }

    [Theory]
    [InlineData(null, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    public void Decide_ShouldExposeTheEntryPoint_ExactlyWhenEnabled(
        bool? storedValue,
        bool providerConfigured,
        bool expectedAvailable)
    {
        var evidence = Evidence(providerConfigured ? new AiProviderConfig { ApiKey = "sk-test" } : null);

        var decision = AiAssistantPolicy.Decide(storedValue, evidence);

        decision.Enabled.Should().Be(expectedAvailable);
        decision.EntryPointAvailable.Should().Be(expectedAvailable);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(AiAssistantPolicy.DefaultEndpoint, false)]
    [InlineData(AiAssistantPolicy.DefaultEndpoint + " ", false)]
    [InlineData(AiAssistantPolicy.DefaultEndpoint + "/", false)]
    [InlineData("http://localhost:11434/v1", true)]
    public void IsProviderConfigured_ShouldCompareTheEndpointToTheDefault(string endpoint, bool expected)
    {
        var provider = new AiProviderConfig { Endpoint = endpoint };

        AiAssistantPolicy.IsProviderConfigured(provider).Should().Be(expected);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData(AiAssistantPolicy.DefaultModel, false)]
    [InlineData(" " + AiAssistantPolicy.DefaultModel + " ", false)]
    [InlineData("qwen2.5:3b", true)]
    public void IsProviderConfigured_ShouldCompareTheModelToTheDefault(string model, bool expected)
    {
        var provider = new AiProviderConfig { Model = model };

        AiAssistantPolicy.IsProviderConfigured(provider).Should().Be(expected);
    }

    private static AiAssistantEvidence Evidence(
        AiProviderConfig? provider = null,
        bool hasChatHistory = false,
        bool panelWasOpen = false) =>
        new(provider ?? DefaultProvider, hasChatHistory, panelWasOpen);
}
