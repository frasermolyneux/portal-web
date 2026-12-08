using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.Text.Json;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Cod4xCommands;
using XtremeIdiots.Portal.Web.Services.Settings;
using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.Tests.Services.Settings;

public class Cod4xCommandEditorTests
{
    [Fact]
    public void ServerOverrides_PreserveInheritedFieldsAndUnknownEntries()
    {
        const string json = /*lang=json,strict*/ """
            {"schemaVersion":1,"enabled":true,"future":42,"commands":{
              "kickid":{"minPower":55,"futureField":"keep"},
              "custom":{"enabled":false,"minPower":12},
              "rotation":{"minPower":3}
            }}
            """;
        Assert.True(Cod4xCommandEditorCompatibility.TryRead(json, out var saved));
        var commands = Cod4xSettingsViewModelHelpers.CreateDefaultCommands();
        Cod4xSettingsViewModelHelpers.ApplyCommandOverrides(commands, saved!.Commands);
        commands.Single(command => command.Name == "kick").MinPower = 60;

        var result = Cod4xSettingsViewModelHelpers.BuildCommandDictionary(commands, saved.Commands);

        Assert.Equal(60, result["kick"].MinPower);
        Assert.Null(result["kick"].Enabled);
        Assert.Equal("keep", result["kick"].ExtensionData!["futureField"].GetString());
        Assert.False(result["custom"].Enabled);
        Assert.Equal(3, result["rotation"].MinPower);
        Assert.DoesNotContain("map", result.Keys);
        Assert.DoesNotContain("portalpluginhealth", result.Keys);
    }

    [Fact]
    public void ServerEffectivePower_UsesOnlyEnabledScopesAndInheritsEachField()
    {
        var definition = Cod4xCommandCatalogueV1.Find("kick")!;
        var global = new Cod4xCommandViewModel { Name = "kick", MinPower = 20, Enabled = false };
        var server = new Cod4xCommandViewModel { Name = "kick", MinPower = 50 };

        Assert.Equal(35, Cod4xSettingsViewModelHelpers.RequestedPower(definition, global, false, server, false));
        Assert.Equal(100, Cod4xSettingsViewModelHelpers.RequestedPower(definition, global, true, server, true));
        server.Enabled = true;
        Assert.Equal(50, Cod4xSettingsViewModelHelpers.RequestedPower(definition, global, true, server, true));
        server.MinPower = null;
        Assert.Equal(20, Cod4xSettingsViewModelHelpers.RequestedPower(definition, global, true, server, true));
    }

    [Fact]
    public void PluginPower_IsNotManagedUntilExplicitlyConfigured()
    {
        var definition = Cod4xCommandCatalogueV1.Find("portalpluginhealth")!;
        var command = new Cod4xCommandViewModel { Name = definition.Name };
        Assert.Null(Cod4xSettingsViewModelHelpers.RequestedPower(definition, command, true));
        command.MinPower = 70;
        Assert.Equal(70, Cod4xSettingsViewModelHelpers.RequestedPower(definition, command, true));
        Assert.Null(Cod4xSettingsViewModelHelpers.RequestedPower(definition, command, false));
    }

    [Fact]
    public void PluginPower_ReenablingDisabledGlobalEntryInheritsAgentFallback()
    {
        var definition = Cod4xCommandCatalogueV1.Find("portalpluginhealth")!;
        var global = new Cod4xCommandViewModel { Name = definition.Name, Enabled = false };
        var server = new Cod4xCommandViewModel { Name = definition.Name, Enabled = true };

        Assert.Equal(100, Cod4xSettingsViewModelHelpers.RequestedPower(definition, global, true, server, true));
        global.MinPower = 70;
        Assert.Equal(70, Cod4xSettingsViewModelHelpers.RequestedPower(definition, global, true, server, true));
    }

    [Fact]
    public void Ministatus_RequestedPowerExceedingLimitIsNotPresentedAsEnforced()
    {
        var definition = Cod4xCommandCatalogueV1.Find("ministatus")!;
        var command = new Cod4xCommandViewModel { Name = definition.Name, MinPower = 70 };
        Assert.True(Cod4xSettingsViewModelHelpers.RequestedPower(definition, command, true) > definition.MaximumConfigurableMinPower);
        command.Enabled = false;
        Assert.True(Cod4xSettingsViewModelHelpers.RequestedPower(definition, command, true) > definition.MaximumConfigurableMinPower);
    }

    [Fact]
    public void IncompleteSubmissionAndAmbiguousAliases_AreNotEditable()
    {
        var commands = Cod4xSettingsViewModelHelpers.CreateDefaultCommands()
            .Where(command => command.Definition!.Provider != Cod4xCommandProvider.ExternalUnverified).ToList();
        var state = new ModelStateDictionary();
        state.SetModelValue("Cod4xCommandsEnabled", "true", "true");
        Assert.False(Cod4xCommandEditorCompatibility.HasCompleteSubmission(state, commands, server: false));
        Assert.False(Cod4xCommandEditorCompatibility.TryRead(
            /*lang=json,strict*/ """{"commands":{"kick":{"minPower":20},"kickid":{"minPower":30}}}""", out _));
        Assert.False(Cod4xCommandEditorCompatibility.TryRead(
            /*lang=json,strict*/ """{"commands":{"kick":{"minPower":20,"MinPower":30}}}""", out _));
    }

    [Fact]
    public void Serializer_PreservesEnvelopeAndDoesNotMaterializeDefaults()
    {
        Assert.True(Cod4xCommandEditorCompatibility.TryRead(
            /*lang=json,strict*/ """{"schemaVersion":1,"enabled":true,"future":42,"commands":{"kick":{"minPower":20},"custom":{"minPower":12}}}""",
            out var saved));
        var model = new GlobalSettingsViewModel { Cod4xCommandsEnabled = true, SavedCod4xCommands = saved };
        Cod4xSettingsViewModelHelpers.ApplyCommandOverrides(model.Cod4xCommands, saved!.Commands);

        var (_, json) = Assert.Single(new NamespaceSettingsSerializer().BuildGlobalSettingsConfigurations(model),
            item => item.Namespace == Cod4xCommandSettingsConstants.Namespace);
        using var document = JsonDocument.Parse(json);
        Assert.Equal(42, document.RootElement.GetProperty("future").GetInt32());
        var commands = document.RootElement.GetProperty("commands");
        Assert.Equal(20, commands.GetProperty("kick").GetProperty("minPower").GetInt32());
        Assert.Equal(12, commands.GetProperty("custom").GetProperty("minPower").GetInt32());
        Assert.False(commands.TryGetProperty("portalpluginhealth", out _));
        Assert.False(commands.TryGetProperty("map", out _));
    }
}
