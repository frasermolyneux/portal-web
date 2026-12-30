using MX.GeoLocation.Abstractions.Models.V1_1;
using XtremeIdiots.Portal.Repository.Abstractions.Models.V1.Players;

namespace XtremeIdiots.Portal.Web.ViewModels;

public class PlayerDetailsViewModel
{
    public PlayerDetailsViewModel()
    {
        EnrichedIpAddresses = [];
    }

    public PlayerDto? Player { get; set; }
    public IpIntelligenceDto? Intelligence { get; set; }

    public List<PlayerIpAddressViewModel> EnrichedIpAddresses { get; set; }

    public List<RelatedPlayerEnrichedViewModel> EnrichedRelatedPlayers { get; set; } = [];

    public List<ConnectedForumProfileViewModel>? ConnectedForumProfiles { get; set; }
    public bool ConnectedForumProfilesUnavailable { get; set; }
}

public record ConnectedForumProfileViewModel(string DisplayName, string? ProfileUrl, DateTime LinkedAtUtc);
