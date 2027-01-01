using Microsoft.Extensions.Logging;
using Moq;
using Newtonsoft.Json;
using System.Text.Json;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Configurations;
using XtremeIdiots.Portal.Web.Services.Settings;
using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.Tests.Services.Settings;

public class TeamSpeakQuerySettingsTests
{
    private const string Fingerprint = "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string SavedPassword = "synthetic-saved-query-password";

    [Theory]
    [InlineData(null, SavedPassword)]
    [InlineData("", SavedPassword)]
    [InlineData("synthetic-replacement-password", "synthetic-replacement-password")]
    public void BuildConfiguration_PreservesOrReplacesPasswordWithoutPopulatingTheEditor(string? password, string expected)
    {
        var model = Input(password);
        var service = new GameServerSettingsService(new NamespaceSettingsParser(), new NamespaceSettingsSerializer());

        Assert.True(service.TryBuildTeamSpeakQueryConfiguration(model, Saved(), out var json, out var errors));
        Assert.Empty(errors);
        Assert.Equal(password, model.Password);
        using var document = JsonDocument.Parse(json!);
        Assert.Equal(expected, document.RootElement.GetProperty("password").GetString());
        Assert.Equal(1, document.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(10022, document.RootElement.GetProperty("port").GetInt32());
        Assert.Equal(9987, document.RootElement.GetProperty("voicePort").GetInt32());
    }

    [Theory]
    [InlineData(null, Fingerprint)]
    [InlineData("synthetic-password", "SHA256:unpinned")]
    [InlineData("synthetic-password", "SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB")]
    public void BuildConfiguration_RejectsMissingInitialPasswordAndInvalidPins(string? password, string fingerprint)
    {
        var model = Input(password);
        model.HostKeyFingerprint = fingerprint;
        var service = new GameServerSettingsService(new NamespaceSettingsParser(), new NamespaceSettingsSerializer());

        Assert.False(service.TryBuildTeamSpeakQueryConfiguration(model, null, out var json, out var errors));
        Assert.Null(json);
        Assert.NotEmpty(errors);
        Assert.DoesNotContain(SavedPassword, string.Join(" ", errors), StringComparison.Ordinal);
    }

    [Fact]
    public void PopulateEditor_DoesNotExposeSavedPassword()
    {
        var model = new GameServerEditViewModel { CanEditTeamSpeakQuery = true };
        var parser = new NamespaceSettingsParser();

        parser.PopulateGameServerSettingsViewModel(model, Saved(), Mock.Of<ILogger>());

        Assert.True(model.TeamSpeakQuery.HasPasswordConfigured);
        Assert.Null(model.TeamSpeakQuery.Password);
        Assert.Equal("voice.example.invalid", model.TeamSpeakQuery.Hostname);
    }

    [Theory]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":1,"password":"synthetic-saved-query-password","port":"synthetic-saved-query-password"}""")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":2,"password":"synthetic-saved-query-password"}""")]
    [InlineData(/*lang=json,strict*/ """{"schemaVersion":1,"password":"synthetic-saved-query-password","futureField":true}""")]
    public void UnsupportedSavedSettings_AreNotOverwrittenOrIncludedInDiagnostics(string json)
    {
        var saved = Configuration(json);
        var parser = new NamespaceSettingsParser();
        var serializer = new NamespaceSettingsSerializer();
        var service = new GameServerSettingsService(parser, serializer);
        var logger = new Mock<ILogger>();
        var model = new GameServerEditViewModel { CanEditTeamSpeakQuery = true };

        parser.PopulateGameServerSettingsViewModel(model, saved, logger.Object);
        Assert.True(model.TeamSpeakQuery.ReadOnly);
        Assert.Null(model.TeamSpeakQuery.Password);
        Assert.False(service.TryBuildTeamSpeakQueryConfiguration(Input("synthetic-new-password"), saved, out var output, out var errors));
        Assert.Null(output);
        Assert.DoesNotContain(SavedPassword, string.Join(" ", errors), StringComparison.Ordinal);
        foreach (var invocation in logger.Invocations)
            Assert.DoesNotContain(SavedPassword, string.Join(" ", invocation.Arguments), StringComparison.Ordinal);
    }

    private static TeamSpeakQuerySettingsViewModel Input(string? password) => new()
    {
        Hostname = "voice.example.invalid",
        VirtualServerId = 1,
        Username = "readonly-query",
        Password = password,
        HostKeyFingerprint = Fingerprint,
        PublicHostname = "voice.example.invalid"
    };

    private static ConfigurationDto Saved() => Configuration(JsonConvert.SerializeObject(new
    {
        schemaVersion = 1,
        hostname = "voice.example.invalid",
        port = 10022,
        virtualServerId = 1,
        username = "readonly-query",
        password = SavedPassword,
        hostKeyFingerprint = Fingerprint,
        publicHostname = "voice.example.invalid",
        voicePort = 9987
    }));

    private static ConfigurationDto Configuration(string json) => JsonConvert.DeserializeObject<ConfigurationDto>(
        JsonConvert.SerializeObject(new { Namespace = "teamspeak-query", Configuration = json }))!;
}
