using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.Services.Settings;

public interface INamespaceSettingsSerializer
{
    bool TryBuildTeamSpeakQueryConfiguration(
        TeamSpeakQuerySettingsViewModel model, string? existingPassword, out string? configuration, out IReadOnlyList<string> errors);

    IReadOnlyCollection<string> DeletedNamespaces { get; }

    IReadOnlyList<(string Namespace, string Configuration)> BuildGlobalSettingsConfigurations(GlobalSettingsViewModel model);

    IReadOnlyList<(string Namespace, string Configuration)> BuildGameServerConfigurations(
        GameServerEditViewModel model,
        bool canEditFileTransport,
        bool canEditRcon,
        bool canConfigureScreenshots);
}
