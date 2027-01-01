using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Configurations;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Agent;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.BanFiles;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Broadcasts;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.ChatCommands;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Cod4xCommands;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Cod4xPlugin;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Cod4xPower;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Events;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.FileTransport;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Moderation;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Rcon;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Screenshots;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.ServerList;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.SiegeMode;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Voice;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.VpnProtection;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.WelcomeMessages;
using XtremeIdiots.Portal.Web.ViewModels;
using RepositoryFileTransportType = XtremeIdiots.Portal.Repository.Abstractions.Constants.V1.FileTransportType;

namespace XtremeIdiots.Portal.Web.Services.Settings;

public sealed class NamespaceSettingsParser : INamespaceSettingsParser
{
    private readonly static System.Text.Json.JsonSerializerOptions serializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    internal readonly static System.Text.Json.JsonSerializerOptions LegacyBooleanSerializerOptions = new(serializerOptions)
    {
        Converters = { new BooleanStringConverter() }
    };

    public bool TryParseTeamSpeakQuerySettings(
        ConfigurationDto config, out TeamSpeakQuerySettingsDocument? settings, out IReadOnlyList<string> errors)
    {
        settings = null;
        errors = [];
        if (!string.Equals(config.Namespace, TeamSpeakQuerySettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase))
        {
            errors = ["The TeamSpeak query configuration namespace is required."];
            return false;
        }

        TeamSpeakQuerySettingsDocument? document;
        try
        {
            document = System.Text.Json.JsonSerializer.Deserialize<TeamSpeakQuerySettingsDocument>(config.Configuration,
                new System.Text.Json.JsonSerializerOptions(serializerOptions)
                {
                    UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
                });
        }
        catch (System.Text.Json.JsonException)
        {
            errors = ["Saved TeamSpeak query settings are invalid JSON."];
            return false;
        }

        errors = new TeamSpeakQuerySettingsValidator().Validate(document).Errors;
        if (errors.Count != 0)
            return false;

        settings = document;
        return true;
    }

    public bool TryParseWelcomeRulesSettings(
        ConfigurationDto config, out WelcomeRulesSettingsDocument? settings, out IReadOnlyList<string> errors)
    {
        return TryParseServerSettings(config, WelcomeRulesSettingsConstants.Namespace,
            static document => new WelcomeRulesSettingsValidator().Validate(document).Errors,
            out settings, out errors, LegacyBooleanSerializerOptions);
    }

    public bool TryParseWelcomeRulesServerSettings(
        ConfigurationDto config, out WelcomeRulesServerSettingsDocument? settings, out IReadOnlyList<string> errors)
    {
        return TryParseServerSettings(config, WelcomeRulesSettingsConstants.Namespace,
            static document => new WelcomeRulesSettingsValidator().ValidateServerOverride(document).Errors,
            out settings, out errors, LegacyBooleanSerializerOptions);
    }

    public bool TryParseVpnProtectionSettings(
        ConfigurationDto config,
        out VpnProtectionSettingsDocument? settings,
        out IReadOnlyList<string> errors)
    {
        settings = null;
        errors = [];
        if (!string.Equals(config.Namespace, VpnProtectionSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase))
        {
            errors = [$"Configuration namespace must be '{VpnProtectionSettingsConstants.Namespace}'."];
            return false;
        }

        VpnProtectionSettingsDocument? parsed;
        try
        {
            parsed = System.Text.Json.JsonSerializer.Deserialize<VpnProtectionSettingsDocument>(config.Configuration, LegacyBooleanSerializerOptions);
        }
        catch (System.Text.Json.JsonException ex)
        {
            errors = [$"VPN Protection configuration is invalid JSON: {ex.Message}"];
            return false;
        }

        if (parsed is null)
        {
            errors = ["VPN Protection configuration did not contain a settings document."];
            return false;
        }

        var validation = new VpnProtectionSettingsValidator().Validate(parsed);
        if (!validation.IsValid)
        {
            errors = validation.Errors;
            return false;
        }

        settings = parsed;
        return true;
    }

    public bool TryParseVpnProtectionServerSettings(
        ConfigurationDto config,
        out VpnProtectionServerSettingsDocument? settings,
        out IReadOnlyList<string> errors)
    {
        return TryParseServerSettings(config, VpnProtectionSettingsConstants.Namespace,
            static document => new VpnProtectionSettingsValidator().ValidateServerOverride(document).Errors,
            out settings, out errors);
    }

    public bool TryParseSiegeModeServerSettings(
        ConfigurationDto config,
        out SiegeModeServerSettingsOverrideDocument? settings,
        out IReadOnlyList<string> errors)
    {
        return TryParseServerSettings(config, SiegeModeSettingsConstants.Namespace,
            static document => new SiegeModeSettingsValidator().ValidateServerOverride(document).Errors,
            out settings, out errors);
    }

    private static bool TryParseServerSettings<T>(
        ConfigurationDto config,
        string expectedNamespace,
        Func<T, IReadOnlyList<string>> validate,
        out T? settings,
        out IReadOnlyList<string> errors,
        System.Text.Json.JsonSerializerOptions? options = null) where T : class
    {
        settings = null;
        if (!string.Equals(config.Namespace, expectedNamespace, StringComparison.OrdinalIgnoreCase))
        {
            errors = [$"Configuration namespace must be '{expectedNamespace}'."];
            return false;
        }

        try
        {
            settings = System.Text.Json.JsonSerializer.Deserialize<T>(config.Configuration, options ?? serializerOptions);
        }
        catch (System.Text.Json.JsonException ex)
        {
            errors = [$"{expectedNamespace} configuration is invalid JSON: {ex.Message}"];
            return false;
        }

        if (settings is null)
        {
            errors = [$"{expectedNamespace} configuration did not contain a settings document."];
            return false;
        }

        errors = validate(settings);
        return errors.Count == 0;
    }

    public bool TryParseSiegeModeSettings(
        ConfigurationDto config,
        out SiegeModeSettingsDocument? settings,
        out IReadOnlyList<string> errors)
    {
        settings = null;
        errors = [];

        if (!string.Equals(config.Namespace, SiegeModeSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase))
        {
            errors = [$"Configuration namespace must be '{SiegeModeSettingsConstants.Namespace}'."];
            return false;
        }

        if (string.IsNullOrWhiteSpace(config.Configuration))
        {
            errors = ["Siege Mode configuration is empty."];
            return false;
        }

        SiegeModeSettingsDocument? parsed;
        try
        {
            parsed = System.Text.Json.JsonSerializer.Deserialize<SiegeModeSettingsDocument>(config.Configuration, serializerOptions);
        }
        catch (System.Text.Json.JsonException ex)
        {
            errors = [$"Siege Mode configuration is invalid JSON: {ex.Message}"];
            return false;
        }

        if (parsed is null)
        {
            errors = ["Siege Mode configuration did not contain a settings document."];
            return false;
        }

        var validation = new SiegeModeSettingsValidator().Validate(parsed);
        if (!validation.IsValid)
        {
            errors = validation.Errors;
            return false;
        }

        settings = parsed;
        return true;
    }

    public void PopulateGlobalSettingsViewModel(GlobalSettingsViewModel model, ConfigurationDto config, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(config.Configuration))
        {
            return;
        }

        switch (config.Namespace)
        {
            case AgentSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out AgentSettingsDocument? agentDocument) && agentDocument is not null)
                {
                    model.AgentPollIntervalMs = agentDocument.PollIntervalMs ?? model.AgentPollIntervalMs;
                    model.AgentStatusPublishIntervalSeconds = agentDocument.StatusPublishIntervalSeconds ?? model.AgentStatusPublishIntervalSeconds;
                    model.AgentRconSyncIntervalSeconds = agentDocument.RconSyncIntervalSeconds ?? model.AgentRconSyncIntervalSeconds;
                    model.AgentOffsetSaveIntervalSeconds = agentDocument.OffsetSaveIntervalSeconds ?? model.AgentOffsetSaveIntervalSeconds;
                    model.AgentName = NormalizeAgentName(agentDocument.AgentName);
                }

                break;
            case BanFileSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out BanFileSettingsDocument? banFileDocument) && banFileDocument?.CheckIntervalSeconds is int checkIntervalSeconds)
                {
                    model.BanFileSyncCheckIntervalSeconds = checkIntervalSeconds;
                }

                break;
            case var ns when string.Equals(ns, ModerationSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase):
                if (TryDeserialize(config, logger, out ModerationSettingsDocument? moderationDocument) && moderationDocument is not null)
                {
                    var legacyThreshold = moderationDocument.ContentSafetySeverityThreshold;
                    model.ModerationHateSeverityThreshold = moderationDocument.ContentSafetyHateSeverityThreshold ?? legacyThreshold ?? model.ModerationHateSeverityThreshold;
                    model.ModerationViolenceSeverityThreshold = moderationDocument.ContentSafetyViolenceSeverityThreshold ?? legacyThreshold ?? model.ModerationViolenceSeverityThreshold;
                    model.ModerationSexualSeverityThreshold = moderationDocument.ContentSafetySexualSeverityThreshold ?? legacyThreshold ?? model.ModerationSexualSeverityThreshold;
                    model.ModerationSelfHarmSeverityThreshold = moderationDocument.ContentSafetySelfHarmSeverityThreshold ?? legacyThreshold ?? model.ModerationSelfHarmSeverityThreshold;
                    model.ModerationMinMessageLength = moderationDocument.MinMessageLength ?? model.ModerationMinMessageLength;
                }

                break;
            case EventSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out EventSettingsDocument? eventDocument) && eventDocument is not null)
                {
                    model.EventsStaleThresholdSeconds = eventDocument.StaleThresholdSeconds ?? model.EventsStaleThresholdSeconds;
                    model.EventsPlayerCacheExpirationSeconds = eventDocument.PlayerCacheExpirationSeconds ?? model.EventsPlayerCacheExpirationSeconds;
                }

                break;
            case ChatCommandSettingsConstants.Namespace:
                if (TryDeserializeChatCommands(config, logger, out var chatCommandsDocument) && chatCommandsDocument is not null)
                {
                    ChatCommandSettingsJsonMapper.PopulateGlobal(model.ChatCommands, chatCommandsDocument);
                }

                break;
            case WelcomeRulesSettingsConstants.Namespace:
                if (TryParseWelcomeRulesSettings(config, out var welcomeRules, out var welcomeErrors) && welcomeRules is not null)
                    WelcomeRulesSettingsMapper.PopulateGlobal(model.WelcomeRules, welcomeRules);
                else
                    logger.LogWarning("Failed to parse global welcome rules: {Errors}", string.Join("; ", welcomeErrors));
                break;
            case VpnProtectionSettingsConstants.Namespace:
                if (TryParseVpnProtectionSettings(config, out var vpnProtectionDocument, out var vpnErrors) && vpnProtectionDocument is not null)
                {
                    VpnProtectionSettingsJsonMapper.PopulateGlobal(model.VpnProtection, vpnProtectionDocument);
                }
                else
                {
                    logger.LogWarning("Failed to parse global VPN Protection configuration: {Errors}", string.Join("; ", vpnErrors));
                }

                break;
            case SiegeModeSettingsConstants.Namespace:
                if (TryParseSiegeModeSettings(config, out var siegeModeDocument, out var siegeModeErrors)
                    && siegeModeDocument is not null)
                {
                    SiegeModeSettingsViewModelMapper.Populate(model.SiegeMode, siegeModeDocument);
                }
                else
                {
                    logger.LogWarning(
                        "Failed to parse global Siege Mode configuration: {Errors}",
                        string.Join("; ", siegeModeErrors));
                }

                break;
            case var broadcastNamespace when string.Equals(broadcastNamespace, BroadcastSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase):
                if (TryDeserializeBroadcast(config, logger, out var broadcastDocument) && broadcastDocument is not null)
                {
                    model.SavedBroadcastSettings = broadcastDocument;
                    model.BroadcastsEnabled = broadcastDocument.Enabled ?? false;
                    model.BroadcastsIntervalSeconds = broadcastDocument.IntervalSeconds ?? GameServerEditViewModel.DefaultBroadcastIntervalSeconds;
                    model.BroadcastMessages =
                    [
                        .. (broadcastDocument.Messages ?? [])
                            .Where(message => message is not null)
                            .Select(message => new BroadcastMessageViewModel
                            {
                                Id = message?.Id,
                                Message = message?.Message ?? string.Empty,
                                Enabled = message?.Enabled ?? true
                            })
                    ];
                }

                break;
            case ServerListSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out ServerListSettingsDocument? serverListDocument) && serverListDocument is not null)
                {
                    model.ServerListHtmlBanner = serverListDocument.HtmlBanner;
                }

                break;
            case Cod4xPluginSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out Cod4xPluginSettingsDocument? cod4xPluginDocument) && cod4xPluginDocument is not null)
                {
                    model.Cod4xPluginEnabled = cod4xPluginDocument.Enabled ?? model.Cod4xPluginEnabled;
                    model.Cod4xPluginVpnProtectionEnabled = cod4xPluginDocument.VpnProtectionEnabled ?? model.Cod4xPluginVpnProtectionEnabled;
                    model.Cod4xPluginRootDirectory = cod4xPluginDocument.PluginRootDirectory;
                }

                break;
            case Cod4xPowerSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out Cod4xPowerSettingsDocument? cod4xPowerDocument) && cod4xPowerDocument is not null)
                {
                    model.Cod4xPowerEnabled = cod4xPowerDocument.Enabled ?? model.Cod4xPowerEnabled;
                    model.Cod4xPowerDefaultPower = cod4xPowerDocument.DefaultPower ?? model.Cod4xPowerDefaultPower;
                    model.Cod4xPowerTagMappingsJson = Cod4xSettingsViewModelHelpers.SerializePowerMappingsJson(cod4xPowerDocument.TagMappings);
                    model.Cod4xPowerTagMappings = [];
                    model.SyncCod4xPowerTagMappings();
                }

                break;
            case Cod4xCommandSettingsConstants.Namespace:
                if (Cod4xCommandEditorCompatibility.TryRead(config.Configuration, out var cod4xCommandDocument) && cod4xCommandDocument is not null)
                {
                    model.SavedCod4xCommands = cod4xCommandDocument;
                    model.Cod4xCommandsEnabled = cod4xCommandDocument.Enabled ?? model.Cod4xCommandsEnabled;
                    model.Cod4xCommands = Cod4xSettingsViewModelHelpers.CreateDefaultCommands();
                    Cod4xSettingsViewModelHelpers.ApplyCommandOverrides(model.Cod4xCommands, cod4xCommandDocument.Commands);
                }
                else
                {
                    logger.LogWarning("Cannot safely edit global CoD4x command settings");
                    model.Cod4xCommandsReadOnly = true;
                }

                break;
            default:
                logger.LogDebug("Unknown global configuration namespace '{Namespace}'", config.Namespace);
                break;
        }
    }

    public void PopulateGameServerSettingsViewModel(GameServerEditViewModel model, ConfigurationDto config, ILogger logger)
    {
        if (string.Equals(config.Namespace, TeamSpeakQuerySettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase))
        {
            if (!model.CanEditTeamSpeakQuery)
                return;

            if (!TryParseTeamSpeakQuerySettings(config, out var query, out _) || query is null)
            {
                model.TeamSpeakQuery.ReadOnly = true;
                logger.LogWarning("Saved TeamSpeak query settings are unreadable or unsupported for server {GameServerId}", model.GameServer.GameServerId);
                return;
            }

            model.TeamSpeakQuery = new TeamSpeakQuerySettingsViewModel
            {
                Hostname = query.Hostname,
                Port = query.Port,
                VirtualServerId = query.VirtualServerId,
                Username = query.Username,
                HostKeyFingerprint = query.HostKeyFingerprint,
                PublicHostname = query.PublicHostname,
                VoicePort = query.VoicePort,
                HasPasswordConfigured = !string.IsNullOrWhiteSpace(query.Password)
            };
            return;
        }

        if (string.IsNullOrWhiteSpace(config.Configuration))
        {
            return;
        }

        switch (config.Namespace)
        {
            case FtpSettingsConstants.Namespace:
            case SftpSettingsConstants.Namespace:
                var expectedNamespace = GameServerEditViewModel.GetFileTransportNamespace(model.GameServer.FileTransportType);
                if (!string.Equals(config.Namespace, expectedNamespace, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                if (string.Equals(config.Namespace, SftpSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase)
                    && TryDeserialize(config, logger, out SftpSettingsDocument? sftpDocument)
                    && sftpDocument is not null)
                {
                    model.FileTransportConfigHostname = sftpDocument.Hostname;
                    model.FileTransportConfigPort = sftpDocument.Port ?? GameServerEditViewModel.GetDefaultPort(model.GameServer.FileTransportType);
                    model.FileTransportConfigUsername = sftpDocument.Username;
                    model.FileTransportConfigSftpAuthenticationType = sftpDocument.AuthenticationType;
                    model.FileTransportConfigPassword = sftpDocument.Password;
                    model.FileTransportConfigPrivateKey = sftpDocument.PrivateKey;
                    model.FileTransportConfigPrivateKeyPassphrase = sftpDocument.PrivateKeyPassphrase;
                    model.FileTransportConfigHostKeyFingerprint = sftpDocument.HostKeyFingerprint;
                    model.FileTransportConfigMapsRootPath = sftpDocument.MapsRootPath;
                }
                else if (string.Equals(config.Namespace, FtpSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase)
                         && TryDeserialize(config, logger, out FtpSettingsDocument? ftpDocument)
                         && ftpDocument is not null)
                {
                    model.FileTransportConfigHostname = ftpDocument.Hostname;
                    model.FileTransportConfigPort = ftpDocument.Port ?? GameServerEditViewModel.GetDefaultPort(model.GameServer.FileTransportType);
                    model.FileTransportConfigUsername = ftpDocument.Username;
                    model.FileTransportConfigPassword = ftpDocument.Password;
                    model.FileTransportConfigSftpAuthenticationType = SftpAuthenticationType.Password;
                    model.FileTransportConfigMapsRootPath = ftpDocument.MapsRootPath;
                    model.FileTransportConfigHostKeyFingerprint = null;
                }

                break;
            case RconSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out RconSettingsDocument? rconDocument) && rconDocument is not null)
                {
                    model.RconConfigPassword = rconDocument.Password;
                }

                break;
            case AgentSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out AgentSettingsDocument? agentDocument) && agentDocument is not null)
                {
                    model.AgentConfigLogFilePath = agentDocument.LogFilePath;
                    model.AgentConfigRconSyncEnabled = agentDocument.RconSyncEnabled ?? true;
                    model.AgentConfigName = agentDocument.AgentName;
                }

                break;
            case ScreenshotSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out ScreenshotSettingsDocument? screenshotDocument) && screenshotDocument is not null)
                {
                    model.ScreenshotConfigEnabled = screenshotDocument.Enabled ?? false;
                    model.ScreenshotConfigDirectoryPath = screenshotDocument.DirectoryPath;
                    model.ScreenshotConfigFilePattern = screenshotDocument.FilePattern ?? GameServerEditViewModel.DefaultScreenshotFilePattern;
                    model.ScreenshotConfigPollIntervalSeconds = screenshotDocument.PollIntervalSeconds ?? GameServerEditViewModel.DefaultScreenshotPollIntervalSeconds;
                }

                break;
            case BanFileSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out BanFileSettingsDocument? banFileDocument) && banFileDocument?.CheckIntervalSeconds is int checkIntervalSeconds)
                {
                    model.BanFileSyncConfigCheckIntervalSeconds = checkIntervalSeconds;
                }

                break;
            case ServerListSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out ServerListSettingsDocument? serverListDocument) && serverListDocument is not null)
                {
                    model.ServerListConfigHtmlBanner = serverListDocument.HtmlBanner;
                }

                break;
            case var ns when string.Equals(ns, ModerationSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase):
                if (TryDeserialize(config, logger, out ModerationSettingsDocument? moderationDocument) && moderationDocument is not null)
                {
                    var legacyThreshold = moderationDocument.ContentSafetySeverityThreshold;
                    model.ModerationProtectedNameEnforcementEnabled = moderationDocument.ProtectedNameEnforcementEnabled ?? true;
                    model.ModerationHateSeverityThreshold = moderationDocument.ContentSafetyHateSeverityThreshold ?? legacyThreshold;
                    model.ModerationViolenceSeverityThreshold = moderationDocument.ContentSafetyViolenceSeverityThreshold ?? legacyThreshold;
                    model.ModerationSexualSeverityThreshold = moderationDocument.ContentSafetySexualSeverityThreshold ?? legacyThreshold;
                    model.ModerationSelfHarmSeverityThreshold = moderationDocument.ContentSafetySelfHarmSeverityThreshold ?? legacyThreshold;
                    model.ModerationMinMessageLength = moderationDocument.MinMessageLength;
                }

                break;
            case EventSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out EventSettingsDocument? eventDocument) && eventDocument is not null)
                {
                    model.EventsStaleThresholdSeconds = eventDocument.StaleThresholdSeconds;
                    model.EventsPlayerCacheExpirationSeconds = eventDocument.PlayerCacheExpirationSeconds;
                }

                break;
            case ChatCommandSettingsConstants.Namespace:
                if (TryDeserializeChatCommands(config, logger, out var chatCommandDocument) && chatCommandDocument is not null)
                {
                    ChatCommandSettingsJsonMapper.PopulateServer(model.ChatCommands, chatCommandDocument);
                }

                break;
            case WelcomeRulesSettingsConstants.Namespace:
                if (TryParseWelcomeRulesServerSettings(config, out var welcomeRules, out var welcomeErrors) && welcomeRules is not null)
                    WelcomeRulesSettingsMapper.PopulateServer(model.WelcomeRules, welcomeRules);
                else
                    logger.LogWarning("Failed to parse server welcome rules: {Errors}", string.Join("; ", welcomeErrors));
                break;
            case VpnProtectionSettingsConstants.Namespace:
                if (TryParseVpnProtectionServerSettings(config, out var vpnProtectionDocument, out var vpnErrors) && vpnProtectionDocument is not null)
                {
                    VpnProtectionSettingsJsonMapper.PopulateServer(model.VpnProtection, vpnProtectionDocument);
                }
                else
                {
                    logger.LogWarning("Failed to parse server VPN Protection configuration: {Errors}", string.Join("; ", vpnErrors));
                }

                break;
            case SiegeModeSettingsConstants.Namespace:
                if (TryParseSiegeModeServerSettings(config, out var siegeDocument, out var siegeErrors) && siegeDocument is not null)
                {
                    SiegeModeServerSettingsMapper.Populate(model.SiegeMode, siegeDocument);
                }
                else
                {
                    logger.LogWarning("Failed to parse server Siege Mode configuration: {Errors}", string.Join("; ", siegeErrors));
                }

                break;
            case var broadcastNamespace when string.Equals(broadcastNamespace, BroadcastSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase):
                if (TryDeserializeBroadcast(config, logger, out var broadcastDocument) && broadcastDocument is not null)
                {
                    model.SavedBroadcastSettings = broadcastDocument;
                    model.BroadcastsEnabled = broadcastDocument.Enabled;
                    model.BroadcastsIntervalSeconds = broadcastDocument.IntervalSeconds;
                    model.BroadcastsMessagesMode = broadcastDocument.MessagesMode ?? BroadcastMessagesMode.Replace;
                    model.BroadcastMessages =
                    [
                        .. (broadcastDocument.Messages ?? [])
                            .Where(message => message is not null)
                            .Select(message => new BroadcastMessageViewModel
                            {
                                Id = message?.Id,
                                Message = message?.Message ?? string.Empty,
                                Enabled = message?.Enabled ?? true
                            })
                    ];
                }

                break;
            case Cod4xPluginSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out Cod4xPluginSettingsDocument? cod4xPluginDocument) && cod4xPluginDocument is not null)
                {
                    var hasPluginOverrides = cod4xPluginDocument.Enabled.HasValue
                        || cod4xPluginDocument.VpnProtectionEnabled.HasValue
                        || !string.IsNullOrWhiteSpace(cod4xPluginDocument.PluginRootDirectory);

                    model.Cod4xInheritPluginSettings = !hasPluginOverrides;
                    model.Cod4xPluginEnabled = cod4xPluginDocument.Enabled ?? false;
                    model.Cod4xPluginVpnProtectionEnabled = cod4xPluginDocument.VpnProtectionEnabled ?? false;
                    model.Cod4xPluginRootDirectory = cod4xPluginDocument.PluginRootDirectory;
                    ApplyCod4xRuntimeState(model, cod4xPluginDocument.RuntimeState);
                    ApplyCod4xOperationRequest(model, cod4xPluginDocument.OperationRequest);
                }

                break;
            case Cod4xPowerSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out Cod4xPowerSettingsDocument? cod4xPowerDocument) && cod4xPowerDocument is not null)
                {
                    model.Cod4xInheritPowerSettings = false;
                    model.Cod4xPowerEnabled = cod4xPowerDocument.Enabled ?? false;
                    model.Cod4xPowerDefaultPower = cod4xPowerDocument.DefaultPower ?? model.Cod4xPowerDefaultPower;
                    model.Cod4xPowerTagMappingsJson = Cod4xSettingsViewModelHelpers.SerializePowerMappingsJson(cod4xPowerDocument.TagMappings);
                    model.Cod4xPowerTagMappings = [];
                    model.SyncCod4xPowerTagMappings();
                }

                break;
            case Cod4xCommandSettingsConstants.Namespace:
                if (Cod4xCommandEditorCompatibility.TryRead(config.Configuration, out var cod4xCommandDocument) && cod4xCommandDocument is not null)
                {
                    model.SavedCod4xCommands = cod4xCommandDocument;
                    model.Cod4xInheritCommandSettings = false;
                    model.Cod4xCommandsEnabled = cod4xCommandDocument.Enabled ?? false;
                    model.Cod4xCommands = Cod4xSettingsViewModelHelpers.CreateDefaultCommands();
                    Cod4xSettingsViewModelHelpers.ApplyCommandOverrides(model.Cod4xCommands, cod4xCommandDocument.Commands);
                }
                else
                {
                    logger.LogWarning("Cannot safely edit server CoD4x command settings");
                    model.Cod4xCommandsReadOnly = true;
                }

                break;
            default:
                logger.LogDebug("Unknown configuration namespace '{Namespace}' for game server", config.Namespace);
                break;
        }
    }

    public void PopulateGameServerGlobalDefaults(GameServerEditViewModel model, ConfigurationDto config, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(config.Configuration))
        {
            return;
        }

        switch (config.Namespace)
        {
            case AgentSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out AgentSettingsDocument? agentDocument) && agentDocument is not null)
                {
                    model.GlobalAgentName = NormalizeAgentName(agentDocument.AgentName);
                }

                break;
            case var ns when string.Equals(ns, ModerationSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase):
                if (TryDeserialize(config, logger, out ModerationSettingsDocument? moderationDocument) && moderationDocument is not null)
                {
                    var legacyThreshold = moderationDocument.ContentSafetySeverityThreshold;
                    model.GlobalModerationHateSeverityThreshold = moderationDocument.ContentSafetyHateSeverityThreshold ?? legacyThreshold ?? model.GlobalModerationHateSeverityThreshold;
                    model.GlobalModerationViolenceSeverityThreshold = moderationDocument.ContentSafetyViolenceSeverityThreshold ?? legacyThreshold ?? model.GlobalModerationViolenceSeverityThreshold;
                    model.GlobalModerationSexualSeverityThreshold = moderationDocument.ContentSafetySexualSeverityThreshold ?? legacyThreshold ?? model.GlobalModerationSexualSeverityThreshold;
                    model.GlobalModerationSelfHarmSeverityThreshold = moderationDocument.ContentSafetySelfHarmSeverityThreshold ?? legacyThreshold ?? model.GlobalModerationSelfHarmSeverityThreshold;
                    model.GlobalModerationMinMessageLength = moderationDocument.MinMessageLength ?? model.GlobalModerationMinMessageLength;
                }

                break;
            case EventSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out EventSettingsDocument? eventDocument) && eventDocument is not null)
                {
                    model.GlobalEventsStaleThresholdSeconds = eventDocument.StaleThresholdSeconds ?? model.GlobalEventsStaleThresholdSeconds;
                    model.GlobalEventsPlayerCacheExpirationSeconds = eventDocument.PlayerCacheExpirationSeconds ?? model.GlobalEventsPlayerCacheExpirationSeconds;
                }

                break;
            case ChatCommandSettingsConstants.Namespace:
                if (TryDeserializeChatCommands(config, logger, out var chatCommandsDocument) && chatCommandsDocument is not null)
                {
                    ChatCommandSettingsJsonMapper.PopulateGlobal(model.GlobalChatCommands, chatCommandsDocument);
                }

                break;
            case WelcomeRulesSettingsConstants.Namespace:
                if (TryParseWelcomeRulesSettings(config, out var welcomeRules, out var welcomeErrors) && welcomeRules is not null)
                    WelcomeRulesSettingsMapper.PopulateGlobal(model.GlobalWelcomeRules, welcomeRules);
                else
                    logger.LogWarning("Failed to parse global welcome rules: {Errors}", string.Join("; ", welcomeErrors));
                break;
            case VpnProtectionSettingsConstants.Namespace:
                if (TryParseVpnProtectionSettings(config, out var vpnProtectionDocument, out var vpnErrors) && vpnProtectionDocument is not null)
                {
                    VpnProtectionSettingsJsonMapper.PopulateGlobal(model.GlobalVpnProtection, vpnProtectionDocument);
                }
                else
                {
                    logger.LogWarning("Failed to parse global VPN Protection configuration: {Errors}", string.Join("; ", vpnErrors));
                }

                break;
            case SiegeModeSettingsConstants.Namespace:
                if (TryParseSiegeModeSettings(config, out var siegeDocument, out var siegeErrors) && siegeDocument is not null)
                {
                    SiegeModeSettingsViewModelMapper.Populate(model.GlobalSiegeMode, siegeDocument);
                }
                else
                {
                    logger.LogWarning("Failed to parse global Siege Mode configuration: {Errors}", string.Join("; ", siegeErrors));
                }

                break;
            case var broadcastNamespace when string.Equals(broadcastNamespace, BroadcastSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase):
                model.GlobalBroadcastsReadOnly |= BroadcastEditorCompatibility.RequiresReadOnly(config.Configuration, global: true);
                if (TryDeserializeBroadcast(config, logger, out var broadcastDocument) && broadcastDocument is not null)
                {
                    model.GlobalBroadcastSettings = broadcastDocument;
                    model.GlobalBroadcastsEnabled = broadcastDocument.Enabled ?? false;
                    model.GlobalBroadcastsIntervalSeconds = broadcastDocument.IntervalSeconds ?? model.GlobalBroadcastsIntervalSeconds;
                    model.GlobalBroadcastMessages =
                    [
                        .. (broadcastDocument.Messages ?? [])
                            .Where(message => message is not null)
                            .Select(message => new BroadcastMessageViewModel
                            {
                                Id = message?.Id,
                                Message = message?.Message ?? string.Empty,
                                Enabled = message?.Enabled ?? true
                            })
                    ];
                }

                break;
            case ServerListSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out ServerListSettingsDocument? serverListDocument) && serverListDocument is not null)
                {
                    model.GlobalServerListHtmlBanner = serverListDocument.HtmlBanner;
                }

                break;
            case Cod4xPluginSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out Cod4xPluginSettingsDocument? cod4xPluginDocument) && cod4xPluginDocument is not null)
                {
                    model.GlobalCod4xPluginEnabled = cod4xPluginDocument.Enabled ?? model.GlobalCod4xPluginEnabled;
                    model.GlobalCod4xPluginVpnProtectionEnabled = cod4xPluginDocument.VpnProtectionEnabled ?? model.GlobalCod4xPluginVpnProtectionEnabled;
                    model.GlobalCod4xPluginRootDirectory = cod4xPluginDocument.PluginRootDirectory;
                }

                break;
            case Cod4xPowerSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out Cod4xPowerSettingsDocument? cod4xPowerDocument) && cod4xPowerDocument is not null)
                {
                    model.GlobalCod4xPowerEnabled = cod4xPowerDocument.Enabled ?? model.GlobalCod4xPowerEnabled;
                    model.GlobalCod4xPowerDefaultPower = cod4xPowerDocument.DefaultPower ?? model.GlobalCod4xPowerDefaultPower;
                }

                break;
            case Cod4xCommandSettingsConstants.Namespace:
                if (Cod4xCommandEditorCompatibility.TryRead(config.Configuration, out var cod4xCommandDocument) && cod4xCommandDocument is not null)
                {
                    model.GlobalCod4xCommandsEnabled = cod4xCommandDocument.Enabled ?? model.GlobalCod4xCommandsEnabled;
                    model.GlobalCod4xCommands = Cod4xSettingsViewModelHelpers.CreateDefaultCommands();
                    Cod4xSettingsViewModelHelpers.ApplyCommandOverrides(model.GlobalCod4xCommands, cod4xCommandDocument.Commands);
                }
                else
                {
                    logger.LogWarning("Cannot safely resolve global CoD4x command settings");
                    model.Cod4xCommandsReadOnly = true;
                }

                break;
            default:
                break;
        }
    }

    public void PopulateGameServerDetails(IDictionary<string, object?> viewData, RepositoryFileTransportType fileTransportType, ConfigurationDto config, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(config.Configuration))
        {
            return;
        }

        switch (config.Namespace)
        {
            case FtpSettingsConstants.Namespace:
            case SftpSettingsConstants.Namespace:
                var expectedNamespace = fileTransportType == RepositoryFileTransportType.Sftp ? SftpSettingsConstants.Namespace : FtpSettingsConstants.Namespace;
                if (!string.Equals(config.Namespace, expectedNamespace, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                if (string.Equals(config.Namespace, SftpSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase)
                    && TryDeserialize(config, logger, out SftpSettingsDocument? sftpDocument)
                    && sftpDocument is not null)
                {
                    viewData["FtpHostname"] = sftpDocument.Hostname;
                    viewData["FtpPort"] = sftpDocument.Port ?? 22;
                    viewData["FtpUsername"] = sftpDocument.Username;
                    viewData["FtpPassword"] = sftpDocument.Password;
                    viewData["SftpAuthenticationType"] = sftpDocument.AuthenticationType;
                    viewData["SftpPrivateKey"] = sftpDocument.PrivateKey;
                    viewData["SftpPrivateKeyPassphrase"] = sftpDocument.PrivateKeyPassphrase;
                    viewData["FileTransportType"] = fileTransportType;
                }
                else if (string.Equals(config.Namespace, FtpSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase)
                         && TryDeserialize(config, logger, out FtpSettingsDocument? ftpDocument)
                         && ftpDocument is not null)
                {
                    viewData["FtpHostname"] = ftpDocument.Hostname;
                    viewData["FtpPort"] = ftpDocument.Port ?? 21;
                    viewData["FtpUsername"] = ftpDocument.Username;
                    viewData["FtpPassword"] = ftpDocument.Password;
                    viewData["FileTransportType"] = fileTransportType;
                }

                break;
            case RconSettingsConstants.Namespace:
                if (TryDeserialize(config, logger, out RconSettingsDocument? rconDocument) && rconDocument is not null)
                {
                    viewData["RconPassword"] = rconDocument.Password;
                }

                break;
            case ServerListSettingsConstants.Namespace:
                break;
            default:
                break;
        }
    }

    public void PopulateExistingCredentials(
        GameServerEditViewModel model,
        string activeTransportNamespace,
        ConfigurationDto config,
        CredentialPreservationOptions options,
        ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(config.Configuration))
        {
            return;
        }

        if ((options.FileTransportPassword
                || options.FileTransportPrivateKey
                || options.FileTransportPrivateKeyPassphrase
                || options.FileTransportHostKeyFingerprint)
            && string.Equals(config.Namespace, activeTransportNamespace, StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(activeTransportNamespace, SftpSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase)
                && TryDeserialize(config, logger, out SftpSettingsDocument? sftpDocument)
                && sftpDocument is not null)
            {
                if (options.FileTransportPassword)
                {
                    model.FileTransportConfigPassword = sftpDocument.Password;
                }

                if (options.FileTransportPrivateKey)
                {
                    model.FileTransportConfigPrivateKey = sftpDocument.PrivateKey;
                }

                if (options.FileTransportPrivateKeyPassphrase)
                {
                    model.FileTransportConfigPrivateKeyPassphrase = sftpDocument.PrivateKeyPassphrase;
                }

                if (string.IsNullOrWhiteSpace(model.FileTransportConfigHostKeyFingerprint))
                {
                    model.FileTransportConfigHostKeyFingerprint = sftpDocument.HostKeyFingerprint;
                }
            }

            if (string.Equals(activeTransportNamespace, FtpSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase)
                && TryDeserialize(config, logger, out FtpSettingsDocument? ftpDocument)
                && ftpDocument is not null
                && options.FileTransportPassword)
            {
                model.FileTransportConfigPassword = ftpDocument.Password;
            }
        }
        else if (options.RconPassword && string.Equals(config.Namespace, RconSettingsConstants.Namespace, StringComparison.OrdinalIgnoreCase))
        {
            if (TryDeserialize(config, logger, out RconSettingsDocument? rconDocument) && rconDocument is not null)
            {
                model.RconConfigPassword = rconDocument.Password;
            }
        }
    }

    private sealed class BooleanStringConverter : System.Text.Json.Serialization.JsonConverter<bool>
    {
        public override bool Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
        {
            if (reader.TokenType is System.Text.Json.JsonTokenType.True or System.Text.Json.JsonTokenType.False)
                return reader.GetBoolean();
            if (reader.TokenType == System.Text.Json.JsonTokenType.String && bool.TryParse(reader.GetString(), out var value))
                return value;
            throw new System.Text.Json.JsonException("Expected a boolean value.");
        }

        public override void Write(System.Text.Json.Utf8JsonWriter writer, bool value, System.Text.Json.JsonSerializerOptions options)
            => writer.WriteBooleanValue(value);
    }

    private static bool TryDeserializeBroadcast(ConfigurationDto config, ILogger logger, out BroadcastSettingsDocument? document)
    {
        try
        {
            document = BroadcastEditorCompatibility.Deserialize(config.Configuration);
            return document is not null;
        }
        catch (System.Text.Json.JsonException ex)
        {
            logger.LogWarning(ex, "Failed to parse broadcast configuration");
            document = null;
            return false;
        }
    }

    private static bool TryDeserializeChatCommands(ConfigurationDto config, ILogger logger, out ChatCommandSettingsDocument? document)
    {
        try
        {
            document = ChatCommandEditorCompatibility.Deserialize(config.Configuration);
            return document is not null;
        }
        catch (System.Text.Json.JsonException ex)
        {
            logger.LogWarning(ex, "Failed to parse chat command configuration");
            document = null;
            return false;
        }
    }

    private static bool TryDeserialize<T>(ConfigurationDto config, ILogger logger, out T? document)
    {
        document = default;

        try
        {
            document = System.Text.Json.JsonSerializer.Deserialize<T>(config.Configuration, serializerOptions);
            return document is not null;
        }
        catch (System.Text.Json.JsonException ex)
        {
            try
            {
                var normalizedJson = NormalizeBooleanStrings(config.Configuration);
                document = System.Text.Json.JsonSerializer.Deserialize<T>(normalizedJson, serializerOptions);
                return document is not null;
            }
            catch (System.Text.Json.JsonException)
            {
                logger.LogWarning(ex, "Failed to parse configuration for namespace '{Namespace}'", config.Namespace);
                return false;
            }
        }
    }

    private static string NormalizeBooleanStrings(string json)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(json);
        if (node is null)
        {
            return json;
        }

        NormalizeBooleanNodes(node);
        return node.ToJsonString();
    }

    private static void NormalizeBooleanNodes(System.Text.Json.Nodes.JsonNode node)
    {
        if (node is System.Text.Json.Nodes.JsonObject jsonObject)
        {
            var keys = jsonObject.Select(kvp => kvp.Key).ToArray();
            foreach (var key in keys)
            {
                var child = jsonObject[key];
                if (child is null)
                {
                    continue;
                }

                if (child is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var stringValue) && bool.TryParse(stringValue, out var parsedBool))
                {
                    jsonObject[key] = parsedBool;
                    continue;
                }

                NormalizeBooleanNodes(child);
            }

            return;
        }

        if (node is System.Text.Json.Nodes.JsonArray jsonArray)
        {
            for (var i = 0; i < jsonArray.Count; i++)
            {
                var child = jsonArray[i];
                if (child is null)
                {
                    continue;
                }

                if (child is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var stringValue) && bool.TryParse(stringValue, out var parsedBool))
                {
                    jsonArray[i] = parsedBool;
                    continue;
                }

                NormalizeBooleanNodes(child);
            }
        }
    }

    private static string NormalizeAgentName(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? GlobalSettingsViewModel.DefaultAgentName
            : value;
    }

    private static void ApplyCod4xRuntimeState(GameServerEditViewModel model, Cod4xPluginRuntimeState? runtimeState)
    {
        model.Cod4xRuntimeCurrentVersion = runtimeState?.CurrentVersion;
        model.Cod4xRuntimePreviousKnownGoodVersion = runtimeState?.PreviousKnownGoodVersion;
        model.Cod4xRuntimeLastOperationId = runtimeState?.LastOperationId;
        model.Cod4xRuntimeLastOperationStatus = runtimeState?.LastOperationStatus ?? Cod4xPluginOperationStatus.Unknown;
        model.Cod4xRuntimeLastOperationUtc = runtimeState?.LastOperationUtc;
        model.Cod4xRuntimeLastError = runtimeState?.LastError;
    }

    private static void ApplyCod4xOperationRequest(GameServerEditViewModel model, Cod4xPluginOperationRequest? operationRequest)
    {
        model.Cod4xOperationRequestOperationId = operationRequest?.OperationId;
        model.Cod4xOperationRequestAction = operationRequest?.Action ?? Cod4xPluginOperationAction.Unknown;
        model.Cod4xOperationRequestTargetVersion = operationRequest?.TargetVersion;
        model.Cod4xOperationRequestRequestedAtUtc = operationRequest?.RequestedAtUtc;
        model.Cod4xOperationRequestRequestedBy = operationRequest?.RequestedBy;
    }
}
