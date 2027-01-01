using System.Text.Json;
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

namespace XtremeIdiots.Portal.Web.Services.Settings;

public sealed class NamespaceSettingsSerializer : INamespaceSettingsSerializer
{
    private readonly static JsonSerializerOptions configJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public HashSet<string> DeletedNamespaces { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    IReadOnlyCollection<string> INamespaceSettingsSerializer.DeletedNamespaces => DeletedNamespaces;

    public bool TryBuildTeamSpeakQueryConfiguration(
        TeamSpeakQuerySettingsViewModel model, string? existingPassword, out string? configuration, out IReadOnlyList<string> errors)
    {
        configuration = null;
        var document = new TeamSpeakQuerySettingsDocument
        {
            SchemaVersion = TeamSpeakQuerySettingsConstants.SchemaVersion,
            Hostname = model.Hostname?.Trim(),
            Port = model.Port,
            VirtualServerId = model.VirtualServerId,
            Username = model.Username?.Trim(),
            Password = string.IsNullOrWhiteSpace(model.Password) ? existingPassword : model.Password,
            HostKeyFingerprint = model.HostKeyFingerprint?.Trim(),
            PublicHostname = model.PublicHostname?.Trim(),
            VoicePort = model.VoicePort
        };
        errors = new TeamSpeakQuerySettingsValidator().Validate(document).Errors;
        if (errors.Count != 0)
            return false;

        configuration = JsonSerializer.Serialize(document, configJsonOptions);
        return true;
    }

    public IReadOnlyList<(string Namespace, string Configuration)> BuildGlobalSettingsConfigurations(GlobalSettingsViewModel model)
    {
        ResetDeletedNamespaces();

        List<(string Namespace, string Configuration)> configurations =
        [
            (
                AgentSettingsConstants.Namespace,
                JsonSerializer.Serialize(new AgentSettingsDocument
                {
                    PollIntervalMs = model.AgentPollIntervalMs,
                    StatusPublishIntervalSeconds = model.AgentStatusPublishIntervalSeconds,
                    RconSyncIntervalSeconds = model.AgentRconSyncIntervalSeconds,
                    OffsetSaveIntervalSeconds = model.AgentOffsetSaveIntervalSeconds,
                    AgentName = NormalizeAgentName(model.AgentName)
                }, configJsonOptions)
            ),
            (
                BanFileSettingsConstants.Namespace,
                JsonSerializer.Serialize(new BanFileSettingsDocument
                {
                    CheckIntervalSeconds = model.BanFileSyncCheckIntervalSeconds
                }, configJsonOptions)
            ),
            (
                EventSettingsConstants.Namespace,
                JsonSerializer.Serialize(new EventSettingsDocument
                {
                    StaleThresholdSeconds = model.EventsStaleThresholdSeconds,
                    PlayerCacheExpirationSeconds = model.EventsPlayerCacheExpirationSeconds
                }, configJsonOptions)
            )
        ];

        if (!model.ModerationReadOnly)
        {
            configurations.Add((
                ModerationSettingsConstants.Namespace,
                JsonSerializer.Serialize(new ModerationSettingsDocument
                {
                    ContentSafetyHateSeverityThreshold = model.ModerationHateSeverityThreshold,
                    ContentSafetyViolenceSeverityThreshold = model.ModerationViolenceSeverityThreshold,
                    ContentSafetySexualSeverityThreshold = model.ModerationSexualSeverityThreshold,
                    ContentSafetySelfHarmSeverityThreshold = model.ModerationSelfHarmSeverityThreshold,
                    MinMessageLength = model.ModerationMinMessageLength
                }, configJsonOptions)));
        }

        if (!model.ChatCommandsReadOnly)
        {
            // Keep the namespace when defaults are disabled so command payloads are not dropped.
            configurations.Add((
                ChatCommandSettingsConstants.Namespace,
                ChatCommandSettingsJsonMapper.BuildGlobalConfigurationJson(model.ChatCommands)));
        }

        configurations.Add((
            VpnProtectionSettingsConstants.Namespace,
            VpnProtectionSettingsJsonMapper.BuildGlobalConfigurationJson(model.VpnProtection)));

        configurations.Add((
            WelcomeRulesSettingsConstants.Namespace,
            JsonSerializer.Serialize(WelcomeRulesSettingsMapper.ToDocument(model.WelcomeRules), configJsonOptions)));

        configurations.Add((
            SiegeModeSettingsConstants.Namespace,
            JsonSerializer.Serialize(SiegeModeSettingsViewModelMapper.ToDocument(model.SiegeMode), configJsonOptions)));

        if (!model.BroadcastsReadOnly)
        {
            configurations.Add((
                BroadcastSettingsConstants.Namespace,
                JsonSerializer.Serialize(new BroadcastSettingsDocument
                {
                    Enabled = model.SavedBroadcastSettings is { Enabled: null } && !model.BroadcastsEnabled
                        ? null
                        : model.BroadcastsEnabled,
                    IntervalSeconds = model.SavedBroadcastSettings is { IntervalSeconds: null }
                        && model.BroadcastsIntervalSeconds == BroadcastSettingsConstants.DefaultIntervalSeconds
                        ? null
                        : model.BroadcastsIntervalSeconds,
                    MessagesMode = model.SavedBroadcastSettings?.MessagesMode,
                    Messages =
                    [
                        .. (model.BroadcastMessages ?? []).Select(message => (BroadcastSettingsMessage?)new BroadcastSettingsMessage
                        {
                            Id = message.Id,
                            Message = message.Message,
                            Enabled = message.Enabled
                        })
                    ]
                }, configJsonOptions)));
        }

        configurations.Add((
            ServerListSettingsConstants.Namespace,
            JsonSerializer.Serialize(new ServerListSettingsDocument
            {
                HtmlBanner = string.IsNullOrWhiteSpace(model.ServerListHtmlBanner)
                    ? null
                    : model.ServerListHtmlBanner
            }, configJsonOptions)));

        configurations.Add((
            Cod4xPluginSettingsConstants.Namespace,
            JsonSerializer.Serialize(new Cod4xPluginSettingsDocument
            {
                Enabled = model.Cod4xPluginEnabled,
                VpnProtectionEnabled = model.Cod4xPluginVpnProtectionEnabled,
                PluginRootDirectory = string.IsNullOrWhiteSpace(model.Cod4xPluginRootDirectory)
                    ? null
                    : model.Cod4xPluginRootDirectory.Trim()
            }, configJsonOptions)));

        var globalCod4xPowerTagMappings = Cod4xSettingsViewModelHelpers.BuildPowerTagMappingsForPersistence(
            model.Cod4xPowerTagMappings,
            model.Cod4xPowerTagMappingsJson);

        configurations.Add((
            Cod4xPowerSettingsConstants.Namespace,
            JsonSerializer.Serialize(new Cod4xPowerSettingsDocument
            {
                Enabled = model.Cod4xPowerEnabled,
                DefaultPower = model.Cod4xPowerDefaultPower,
                TagMappings = globalCod4xPowerTagMappings
            }, configJsonOptions)));

        if (!model.Cod4xCommandsReadOnly)
            configurations.Add((
                Cod4xCommandSettingsConstants.Namespace,
                JsonSerializer.Serialize(new Cod4xCommandSettingsDocument
                {
                    SchemaVersion = model.SavedCod4xCommands?.SchemaVersion ?? Cod4xCommandSettingsConstants.SchemaVersion,
                    Enabled = model.Cod4xCommandsEnabled,
                    Commands = Cod4xSettingsViewModelHelpers.BuildCommandDictionary(model.Cod4xCommands, model.SavedCod4xCommands?.Commands),
                    ExtensionData = model.SavedCod4xCommands?.ExtensionData
                }, configJsonOptions)));

        return configurations;
    }

    public IReadOnlyList<(string Namespace, string Configuration)> BuildGameServerConfigurations(
        GameServerEditViewModel model,
        bool canEditFileTransport,
        bool canEditRcon,
        bool canConfigureScreenshots)
    {
        ResetDeletedNamespaces();

        var configurations = new List<(string Namespace, string Configuration)>();
        var activeTransportNamespace = GameServerEditViewModel.GetFileTransportNamespace(model.GameServer.FileTransportType);

        if (canEditFileTransport)
        {
            if (string.Equals(activeTransportNamespace, "sftp", StringComparison.OrdinalIgnoreCase))
            {
                var sftpConfig = new SftpSettingsDocument
                {
                    Hostname = model.FileTransportConfigHostname,
                    Port = model.FileTransportConfigPort,
                    Username = model.FileTransportConfigUsername,
                    AuthenticationType = model.FileTransportConfigSftpAuthenticationType,
                    Password = model.FileTransportConfigSftpAuthenticationType == SftpAuthenticationType.Password
                        ? model.FileTransportConfigPassword
                        : null,
                    PrivateKey = model.FileTransportConfigSftpAuthenticationType == SftpAuthenticationType.PrivateKey
                        ? model.FileTransportConfigPrivateKey
                        : null,
                    PrivateKeyPassphrase = model.FileTransportConfigSftpAuthenticationType == SftpAuthenticationType.PrivateKey
                        ? model.FileTransportConfigPrivateKeyPassphrase
                        : null,
                    MapsRootPath = string.IsNullOrWhiteSpace(model.FileTransportConfigMapsRootPath)
                        ? null
                        : model.FileTransportConfigMapsRootPath,
                    HostKeyFingerprint = model.FileTransportConfigHostKeyFingerprint
                };

                configurations.Add((SftpSettingsConstants.Namespace, JsonSerializer.Serialize(sftpConfig, configJsonOptions)));
            }
            else
            {
                var ftpConfig = new FtpSettingsDocument
                {
                    Hostname = model.FileTransportConfigHostname,
                    Port = model.FileTransportConfigPort,
                    Username = model.FileTransportConfigUsername,
                    Password = model.FileTransportConfigPassword,
                    MapsRootPath = string.IsNullOrWhiteSpace(model.FileTransportConfigMapsRootPath)
                        ? null
                        : model.FileTransportConfigMapsRootPath
                };

                configurations.Add((FtpSettingsConstants.Namespace, JsonSerializer.Serialize(ftpConfig, configJsonOptions)));
            }
        }

        if (canEditRcon)
        {
            configurations.Add((
                RconSettingsConstants.Namespace,
                JsonSerializer.Serialize(new RconSettingsDocument
                {
                    Password = model.RconConfigPassword
                }, configJsonOptions)));
        }

        if (model.GameServer.AgentEnabled)
        {
            configurations.Add((
                AgentSettingsConstants.Namespace,
                JsonSerializer.Serialize(new AgentSettingsDocument
                {
                    LogFilePath = model.AgentConfigLogFilePath,
                    RconSyncEnabled = model.AgentConfigRconSyncEnabled,
                    AgentName = string.IsNullOrWhiteSpace(model.AgentConfigName)
                        ? null
                        : model.AgentConfigName
                }, configJsonOptions)));

            if (canConfigureScreenshots)
            {
                configurations.Add((
                    ScreenshotSettingsConstants.Namespace,
                    JsonSerializer.Serialize(new ScreenshotSettingsDocument
                    {
                        Enabled = model.ScreenshotConfigEnabled,
                        DirectoryPath = model.ScreenshotConfigEnabled ? model.ScreenshotConfigDirectoryPath : null,
                        FilePattern = string.IsNullOrWhiteSpace(model.ScreenshotConfigFilePattern)
                            ? GameServerEditViewModel.DefaultScreenshotFilePattern
                            : model.ScreenshotConfigFilePattern.Trim(),
                        PollIntervalSeconds = model.ScreenshotConfigPollIntervalSeconds
                    }, configJsonOptions)));
            }

            if (!model.ModerationReadOnly)
            {
                var moderationConfig = new ModerationSettingsDocument
                {
                    ProtectedNameEnforcementEnabled = model.ModerationProtectedNameEnforcementEnabled,
                    ContentSafetyHateSeverityThreshold = model.ModerationHateSeverityThreshold,
                    ContentSafetyViolenceSeverityThreshold = model.ModerationViolenceSeverityThreshold,
                    ContentSafetySexualSeverityThreshold = model.ModerationSexualSeverityThreshold,
                    ContentSafetySelfHarmSeverityThreshold = model.ModerationSelfHarmSeverityThreshold,
                    MinMessageLength = model.ModerationMinMessageLength
                };

                configurations.Add((ModerationSettingsConstants.Namespace, JsonSerializer.Serialize(moderationConfig, configJsonOptions)));
            }

            var hasEventsOverrides = model.EventsStaleThresholdSeconds.HasValue
                || model.EventsPlayerCacheExpirationSeconds.HasValue;

            if (hasEventsOverrides)
            {
                var eventsConfig = new EventSettingsDocument();

                if (model.EventsStaleThresholdSeconds.HasValue)
                {
                    eventsConfig.StaleThresholdSeconds = model.EventsStaleThresholdSeconds.Value;
                }

                if (model.EventsPlayerCacheExpirationSeconds.HasValue)
                {
                    eventsConfig.PlayerCacheExpirationSeconds = model.EventsPlayerCacheExpirationSeconds.Value;
                }

                configurations.Add((EventSettingsConstants.Namespace, JsonSerializer.Serialize(eventsConfig, configJsonOptions)));
            }
            else
            {
                configurations.Add((EventSettingsConstants.Namespace, JsonSerializer.Serialize(new EventSettingsDocument(), configJsonOptions)));
            }

            if (!model.ChatCommandsReadOnly)
            {
                if (HasChatCommandServerOverrides(model.ChatCommands))
                {
                    configurations.Add((
                        ChatCommandSettingsConstants.Namespace,
                        ChatCommandSettingsJsonMapper.BuildServerConfigurationJson(model.ChatCommands)));
                }
                else
                {
                    DeletedNamespaces.Add(ChatCommandSettingsConstants.Namespace);
                }
            }

            if (!model.BroadcastsReadOnly && !Enum.IsDefined(model.BroadcastsMessagesMode))
                throw new ArgumentOutOfRangeException(nameof(model), "Broadcast message source is invalid.");

            var hasBroadcastOverrides = model.BroadcastsEnabled.HasValue
                || model.BroadcastsIntervalSeconds.HasValue
                || model.BroadcastsMessagesMode == BroadcastMessagesMode.Replace
                || model.BroadcastMessages is { Count: > 0 };

            if (!model.BroadcastsReadOnly && hasBroadcastOverrides)
            {
                if (model.BroadcastsIntervalSeconds is <= 0 or > 86400)
                    throw new ArgumentOutOfRangeException(nameof(model), "Broadcast interval must be between 1 and 86400 seconds.");
                configurations.Add((
                    BroadcastSettingsConstants.Namespace,
                    JsonSerializer.Serialize(new BroadcastSettingsDocument
                    {
                        Enabled = model.BroadcastsEnabled,
                        IntervalSeconds = model.BroadcastsIntervalSeconds,
                        MessagesMode = model.BroadcastsMessagesMode == BroadcastMessagesMode.Replace
                            && model.SavedBroadcastSettings is { MessagesMode: null }
                                ? null
                                : model.BroadcastsMessagesMode,
                        Messages =
                        [
                            .. (model.BroadcastMessages ?? []).Select(m => (BroadcastSettingsMessage?)new BroadcastSettingsMessage
                            {
                                Id = m.Id,
                                Message = m.Message,
                                Enabled = m.Enabled
                            })
                        ]
                    }, configJsonOptions)));
            }
            else if (!model.BroadcastsReadOnly)
            {
                DeletedNamespaces.Add(BroadcastSettingsConstants.Namespace);
            }
        }
        // Agent acts as a runtime feature flag. When disabled, keep persisted
        // namespace settings intact so re-enabling restores prior configuration.

        if (WelcomeRulesSettingsMapper.HasServerOverrides(model.WelcomeRules))
        {
            configurations.Add((
                WelcomeRulesSettingsConstants.Namespace,
                JsonSerializer.Serialize(WelcomeRulesSettingsMapper.ToDocument(model.WelcomeRules), configJsonOptions)));
        }
        else
        {
            DeletedNamespaces.Add(WelcomeRulesSettingsConstants.Namespace);
        }

        if (VpnProtectionSettingsJsonMapper.HasServerOverrides(model.VpnProtection))
        {
            configurations.Add((
                VpnProtectionSettingsConstants.Namespace,
                VpnProtectionSettingsJsonMapper.BuildServerConfigurationJson(model.VpnProtection)));
        }
        else
        {
            DeletedNamespaces.Add(VpnProtectionSettingsConstants.Namespace);
        }

        if (SiegeModeServerSettingsMapper.HasOverrides(model.SiegeMode))
        {
            configurations.Add((
                SiegeModeSettingsConstants.Namespace,
                JsonSerializer.Serialize(SiegeModeServerSettingsMapper.ToDocument(model.SiegeMode), configJsonOptions)));
        }
        else
        {
            DeletedNamespaces.Add(SiegeModeSettingsConstants.Namespace);
        }

        if (model.GameServer.BanFileSyncEnabled)
        {
            configurations.Add((
                BanFileSettingsConstants.Namespace,
                JsonSerializer.Serialize(new BanFileSettingsDocument
                {
                    CheckIntervalSeconds = model.BanFileSyncConfigCheckIntervalSeconds
                }, configJsonOptions)));
        }
        // Ban file sync acts as a runtime feature flag. When disabled, keep
        // persisted namespace settings intact for later re-enable.

        if (model.GameServer.ServerListEnabled)
        {
            configurations.Add((
                ServerListSettingsConstants.Namespace,
                JsonSerializer.Serialize(new ServerListSettingsDocument
                {
                    HtmlBanner = model.ServerListConfigHtmlBanner
                }, configJsonOptions)));
        }
        // Server list acts as a runtime feature flag. When disabled, keep
        // persisted namespace settings intact for later re-enable.

        if (model.IsCod4xGameServer)
        {
            var cod4xRuntimeState = BuildCod4xRuntimeState(model);
            var cod4xOperationRequest = BuildCod4xOperationRequest(model);

            if (model.Cod4xInheritPluginSettings)
            {
                if (cod4xRuntimeState is null && cod4xOperationRequest is null)
                {
                    DeletedNamespaces.Add(Cod4xPluginSettingsConstants.Namespace);
                }
                else
                {
                    configurations.Add((
                        Cod4xPluginSettingsConstants.Namespace,
                        JsonSerializer.Serialize(new Cod4xPluginSettingsDocument
                        {
                            Enabled = null,
                            VpnProtectionEnabled = null,
                            PluginRootDirectory = null,
                            RuntimeState = cod4xRuntimeState,
                            OperationRequest = cod4xOperationRequest
                        }, configJsonOptions)));
                }
            }
            else
            {
                configurations.Add((
                    Cod4xPluginSettingsConstants.Namespace,
                    JsonSerializer.Serialize(new Cod4xPluginSettingsDocument
                    {
                        Enabled = model.Cod4xPluginEnabled,
                        VpnProtectionEnabled = model.Cod4xPluginVpnProtectionEnabled,
                        PluginRootDirectory = string.IsNullOrWhiteSpace(model.Cod4xPluginRootDirectory)
                            ? null
                            : model.Cod4xPluginRootDirectory.Trim(),
                        RuntimeState = cod4xRuntimeState,
                        OperationRequest = cod4xOperationRequest
                    }, configJsonOptions)));
            }

            if (model.Cod4xInheritPowerSettings)
            {
                DeletedNamespaces.Add(Cod4xPowerSettingsConstants.Namespace);
            }
            else
            {
                var cod4xPowerTagMappings = Cod4xSettingsViewModelHelpers.BuildPowerTagMappingsForPersistence(
                    model.Cod4xPowerTagMappings,
                    model.Cod4xPowerTagMappingsJson);

                configurations.Add((
                    Cod4xPowerSettingsConstants.Namespace,
                    JsonSerializer.Serialize(new Cod4xPowerSettingsDocument
                    {
                        Enabled = model.Cod4xPowerEnabled,
                        DefaultPower = model.Cod4xPowerDefaultPower,
                        TagMappings = cod4xPowerTagMappings
                    }, configJsonOptions)));
            }

            if (!model.Cod4xCommandsReadOnly && model.Cod4xInheritCommandSettings)
            {
                DeletedNamespaces.Add(Cod4xCommandSettingsConstants.Namespace);
            }
            else if (!model.Cod4xCommandsReadOnly)
            {
                configurations.Add((
                    Cod4xCommandSettingsConstants.Namespace,
                    JsonSerializer.Serialize(new Cod4xCommandSettingsDocument
                    {
                        SchemaVersion = model.SavedCod4xCommands?.SchemaVersion ?? Cod4xCommandSettingsConstants.SchemaVersion,
                        Enabled = model.Cod4xCommandsEnabled,
                        Commands = Cod4xSettingsViewModelHelpers.BuildCommandDictionary(model.Cod4xCommands, model.SavedCod4xCommands?.Commands),
                        ExtensionData = model.SavedCod4xCommands?.ExtensionData
                    }, configJsonOptions)));
            }
        }

        return configurations;
    }

    private void ResetDeletedNamespaces()
    {
        DeletedNamespaces = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    private static bool HasChatCommandServerOverrides(ChatCommandServerSettingsViewModel model)
    {
        return model.Commands.Any(static command =>
            command.EnabledOverride.Value.HasValue
            || command.OverrideFreshness
            || command.OverrideRequiredTags
            || command.OverrideMessages);
    }

    private static string NormalizeAgentName(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? GlobalSettingsViewModel.DefaultAgentName
            : value;
    }

    private static Cod4xPluginRuntimeState? BuildCod4xRuntimeState(GameServerEditViewModel model)
    {
        var hasState = !string.IsNullOrWhiteSpace(model.Cod4xRuntimeCurrentVersion)
            || !string.IsNullOrWhiteSpace(model.Cod4xRuntimePreviousKnownGoodVersion)
            || !string.IsNullOrWhiteSpace(model.Cod4xRuntimeLastOperationId)
            || model.Cod4xRuntimeLastOperationStatus != Cod4xPluginOperationStatus.Unknown
            || model.Cod4xRuntimeLastOperationUtc.HasValue
            || !string.IsNullOrWhiteSpace(model.Cod4xRuntimeLastError);

        return !hasState
            ? null
            : new Cod4xPluginRuntimeState
            {
                CurrentVersion = string.IsNullOrWhiteSpace(model.Cod4xRuntimeCurrentVersion)
                ? null
                : model.Cod4xRuntimeCurrentVersion.Trim(),
                PreviousKnownGoodVersion = string.IsNullOrWhiteSpace(model.Cod4xRuntimePreviousKnownGoodVersion)
                ? null
                : model.Cod4xRuntimePreviousKnownGoodVersion.Trim(),
                LastOperationId = string.IsNullOrWhiteSpace(model.Cod4xRuntimeLastOperationId)
                ? null
                : model.Cod4xRuntimeLastOperationId.Trim(),
                LastOperationStatus = model.Cod4xRuntimeLastOperationStatus,
                LastOperationUtc = model.Cod4xRuntimeLastOperationUtc,
                LastError = string.IsNullOrWhiteSpace(model.Cod4xRuntimeLastError)
                ? null
                : model.Cod4xRuntimeLastError.Trim()
            };
    }

    private static Cod4xPluginOperationRequest? BuildCod4xOperationRequest(GameServerEditViewModel model)
    {
        var hasRequest = !string.IsNullOrWhiteSpace(model.Cod4xOperationRequestOperationId)
            || model.Cod4xOperationRequestAction != Cod4xPluginOperationAction.Unknown
            || !string.IsNullOrWhiteSpace(model.Cod4xOperationRequestTargetVersion)
            || model.Cod4xOperationRequestRequestedAtUtc.HasValue
            || !string.IsNullOrWhiteSpace(model.Cod4xOperationRequestRequestedBy);

        return !hasRequest
            ? null
            : new Cod4xPluginOperationRequest
            {
                OperationId = string.IsNullOrWhiteSpace(model.Cod4xOperationRequestOperationId)
                ? null
                : model.Cod4xOperationRequestOperationId.Trim(),
                Action = model.Cod4xOperationRequestAction,
                TargetVersion = string.IsNullOrWhiteSpace(model.Cod4xOperationRequestTargetVersion)
                ? null
                : model.Cod4xOperationRequestTargetVersion.Trim(),
                RequestedAtUtc = model.Cod4xOperationRequestRequestedAtUtc,
                RequestedBy = string.IsNullOrWhiteSpace(model.Cod4xOperationRequestRequestedBy)
                ? null
                : model.Cod4xOperationRequestRequestedBy.Trim()
            };
    }
}
