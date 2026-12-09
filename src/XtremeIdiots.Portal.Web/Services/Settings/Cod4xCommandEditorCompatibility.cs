using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.Text.Json;
using XtremeIdiots.Portal.Settings.Contracts.V1.Contracts.Cod4xCommands;
using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.Services.Settings;

internal static class Cod4xCommandEditorCompatibility
{
    public static bool TryRead(string? json, out Cod4xCommandSettingsDocument? document)
    {
        document = null;
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            using var raw = JsonDocument.Parse(json);
            if (raw.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            var rootNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in raw.RootElement.EnumerateObject())
            {
                if (!rootNames.Add(property.Name))
                    return false;
                if (!string.Equals(property.Name, "commands", StringComparison.OrdinalIgnoreCase)
                    || property.Value.ValueKind != JsonValueKind.Object)
                    continue;

                var commandNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var command in property.Value.EnumerateObject())
                {
                    if (!commandNames.Add(Cod4xSettingsViewModelHelpers.ResolveCanonicalCommandName(command.Name)))
                        return false;
                    if (command.Value.ValueKind != JsonValueKind.Object)
                        continue;
                    var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (command.Value.EnumerateObject().Any(field => !fields.Add(field.Name)))
                        return false;
                }
            }

            document = JsonSerializer.Deserialize<Cod4xCommandSettingsDocument>(json, NamespaceSettingsParser.LegacyBooleanSerializerOptions);
            if (document is null || !new Cod4xCommandSettingsValidator().Validate(document).IsValid)
                return false;

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static bool HasCompleteSubmission(ModelStateDictionary state, IReadOnlyList<Cod4xCommandViewModel> commands, bool server)
    {
        if (!state.ContainsKey(nameof(GlobalSettingsViewModel.Cod4xCommandsEnabled))
            || (server && !state.ContainsKey(nameof(GameServerEditViewModel.Cod4xInheritCommandSettings))))
            return false;

        var managed = Cod4xCommandCatalogueV1.Commands
            .Where(static item => item.Provider != Cod4xCommandProvider.ExternalUnverified)
            .Select(static item => item.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (commands.Count != managed.Count)
            return false;

        for (var i = 0; i < commands.Count; i++)
        {
            if (!managed.Remove(commands[i].Name)
                || !state.ContainsKey($"Cod4xCommands[{i}].Name")
                || !state.ContainsKey($"Cod4xCommands[{i}].Enabled")
                || !state.ContainsKey($"Cod4xCommands[{i}].MinPower"))
                return false;
        }

        return managed.Count == 0;
    }
}
