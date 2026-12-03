using XtremeIdiots.Portal.Integrations.Servers.Api.Client.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Constants.V1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.MapRotations;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Maps;
using XtremeIdiots.Portal.Repository.Api.Client.V1;
using XtremeIdiots.Portal.Web.ViewModels;

namespace XtremeIdiots.Portal.Web.Services;

public sealed class AdminServerRotationService(
    IRepositoryApiClient repository,
    IServersApiClient servers,
    IMapMetadataService metadata,
    DependencyReadCoordinator coordinator,
    ILogger<AdminServerRotationService> logger)
{
    public async Task<AdminServerRotations> LoadAsync(Guid serverId, CancellationToken cancellationToken, IEnumerable<MapDto>? knownMaps = null)
    {
        var effective = await ReadOptionalAsync(
            () => repository.MapRotations.V1.GetEffectiveServerRotation(serverId, cancellationToken),
            "effective rotation", serverId, cancellationToken).ConfigureAwait(false);
        if (effective?.IsSuccess != true || effective.Result?.Data is null)
            logger.LogWarning("Effective rotation unavailable for server {ServerId}", serverId);

        var assignments = new List<MapRotationServerAssignmentDto>();
        var assignmentsAvailable = true;
        for (var skip = 0; ; skip += 20)
        {
            var response = await ReadOptionalAsync(
                () => repository.MapRotations.V1.GetServerAssignments(null, serverId, null, skip, 20, cancellationToken),
                "rotation assignments", serverId, cancellationToken).ConfigureAwait(false);
            if (response?.IsSuccess != true || response.Result?.Data?.Items is not { } items)
            {
                assignmentsAvailable = false;
                logger.LogWarning("Rotation assignments unavailable for server {ServerId}", serverId);
                break;
            }

            var page = items.ToList();
            assignments.AddRange(page.Where(item => item.DeploymentState != DeploymentState.Removed));
            if (page.Count < 20)
                break;
        }

        var rotations = new Dictionary<Guid, MapRotationDto>();
        var rotationResponses = await Task.WhenAll(assignments.Select(item => item.MapRotationId).Distinct().Select(id =>
            ReadOptionalAsync(() => coordinator.RunAsync(DependencyWorkload.MapMetadata, id.ToString(),
                () => repository.MapRotations.V1.GetMapRotation(id, cancellationToken), cancellationToken),
                $"rotation metadata {id}", serverId, cancellationToken))).ConfigureAwait(false);
        foreach (var response in rotationResponses)
        {
            if (response?.IsSuccess == true && response.Result?.Data is { } rotation)
                rotations[rotation.MapRotationId] = rotation;
            else
                logger.LogWarning("Rotation metadata unavailable for server {ServerId}, status {StatusCode}", serverId, response?.StatusCode);
        }

        var maps = (knownMaps ?? []).DistinctBy(map => map.MapId).ToDictionary(map => map.MapId);
        var mapIds = rotations.Values.SelectMany(rotation => rotation.MapRotationMaps).Select(map => map.MapId)
            .Concat(effective?.Result?.Data?.Maps.Where(map => map.MapId.HasValue).Select(map => map.MapId!.Value) ?? [])
            .Where(id => !maps.ContainsKey(id)).Distinct().ToList();
        if (mapIds.Count > 0)
        {
            var fetchedMaps = await ReadOptionalAsync(() => metadata.GetAsync(mapIds, cancellationToken),
                "map metadata", serverId, cancellationToken).ConfigureAwait(false);
            if (fetchedMaps is not null)
                foreach (var map in fetchedMaps)
                    maps[map.Key] = map.Value;
        }

        return new AdminServerRotations
        {
            AssignmentsAvailable = assignmentsAvailable,
            EffectiveRotation = effective?.IsSuccess == true ? effective.Result?.Data : null,
            Maps = maps,
            Assignments = assignments.Select(assignment =>
            {
                rotations.TryGetValue(assignment.MapRotationId, out var rotation);
                return new AssignedMapRotation
                {
                    Assignment = assignment,
                    Rotation = rotation,
                    Maps = rotation?.MapRotationMaps.OrderBy(map => map.SortOrder).Select(entry =>
                    {
                        maps.TryGetValue(entry.MapId, out var map);
                        return new PublicRotationMapDto
                        {
                            MapId = entry.MapId,
                            MapName = map?.MapName ?? entry.MapName ?? "",
                            GameMode = string.IsNullOrWhiteSpace(entry.GameMode) ? rotation.GameMode : entry.GameMode,
                            MapImageUri = map?.MapImageUri
                        };
                    }).ToList() ?? []
                };
            }).ToList()
        };
    }

    private async Task<T?> ReadOptionalAsync<T>(Func<Task<T>> read, string description, Guid serverId, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning(ex, "Unable to read {Description} for server {ServerId}", description, serverId);
            return null;
        }
    }

    public async Task CheckHealthAsync(Guid serverId, GameType gameType, AdminServerRotations rotations, CancellationToken cancellationToken)
    {
        foreach (var item in rotations.Assignments.Where(item =>
            string.IsNullOrWhiteSpace(item.Assignment.ConfigFilePath) && string.IsNullOrWhiteSpace(item.Assignment.ConfigVariableName)))
            item.ConfigurationEvidence = "Files-only assignment: no configuration target";

        var names = rotations.Assignments.SelectMany(item => item.Maps)
            .Concat(rotations.EffectiveRotation?.Maps ?? []).Select(map => map.MapName)
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var name in names.Where(name => BuiltInMaps.IsBuiltIn(gameType, name)))
            rotations.VerifiedMapFiles[name] = true;
        var customNames = names.Where(name => !BuiltInMaps.IsBuiltIn(gameType, name)).ToList();
        if (customNames.Count > 0 && gameType is GameType.CallOfDuty4 or GameType.CallOfDuty4x or GameType.CallOfDuty5)
        {
            try
            {
                var response = await servers.Maps.V1.VerifyServerMaps(serverId, customNames, cancellationToken).ConfigureAwait(false);
                if (response?.IsSuccess == true && response.Result?.Data?.Items is { } results)
                {
                    foreach (var result in results.GroupBy(item => item.MapName, StringComparer.OrdinalIgnoreCase))
                        rotations.VerifiedMapFiles[result.Key] = result.All(item => item.ExistsOnServer);
                }
                else
                    logger.LogWarning("Map-file verification unavailable for server {ServerId}", serverId);
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Map-file verification unavailable for server {ServerId}", serverId);
            }
        }

        foreach (var group in rotations.Assignments.Where(item => !string.IsNullOrWhiteSpace(item.Assignment.ConfigFilePath))
            .GroupBy(item => item.Assignment.ConfigFilePath!, StringComparer.Ordinal))
        {
            try
            {
                var response = await servers.Config.V1.GetConfigFile(serverId, group.Key, cancellationToken).ConfigureAwait(false);
                if (response?.IsSuccess != true || response.Result?.Data?.Content is not { Length: <= 1_000_000 } content)
                {
                    logger.LogWarning("Configuration evidence unavailable for server {ServerId}, file {ConfigFile}", serverId, group.Key);
                    continue;
                }

                foreach (var item in group)
                {
                    var variable = item.Assignment.ConfigVariableName;
                    if (item.Rotation is null || string.IsNullOrWhiteSpace(variable) || item.Maps.Any(map => string.IsNullOrWhiteSpace(map.MapName)))
                        continue;
                    var actual = MapRotationCfgParser.Parse(content, variable, activeOnly: true)
                        .Where(rotation => rotation.IsActive && string.Equals(rotation.ConfigVariableName, variable, StringComparison.OrdinalIgnoreCase)).ToList();
                    var expected = item.Maps.Select(map => new ParsedRotationEntry(map.MapName,
                        variable.StartsWith("scr_aacp_maps_", StringComparison.OrdinalIgnoreCase) ? null : map.GameMode)).ToList();
                    item.ConfigurationMatches = actual.Count == 1 && actual[0].Entries.Count == expected.Count &&
                        actual[0].Entries.Zip(expected).All(pair =>
                            string.Equals(pair.First.MapName, pair.Second.MapName, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(pair.First.GameMode, pair.Second.GameMode, StringComparison.OrdinalIgnoreCase));
                    item.ConfigurationEvidence = item.ConfigurationMatches == true
                        ? "Target config matches assigned playlist"
                        : "Target config missing, ambiguous or different";
                }
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Configuration evidence unavailable for server {ServerId}, file {ConfigFile}", serverId, group.Key);
            }
        }
    }
}
