using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.ComponentModel.DataAnnotations;

namespace XtremeIdiots.Portal.Web.ViewModels;

public sealed class TeamSpeakQuerySettingsViewModel
{
    [Required]
    [Display(Name = "Query hostname")]
    public string? Hostname { get; set; }

    [Range(1, 65535)]
    [Display(Name = "SSH query port")]
    public int Port { get; set; } = 10022;

    [Range(1, int.MaxValue)]
    [Display(Name = "Virtual server ID")]
    public int VirtualServerId { get; set; }

    [Required]
    [Display(Name = "Query username")]
    public string? Username { get; set; }

    [DataType(DataType.Password)]
    [Display(Name = "Query password")]
    public string? Password { get; set; }

    [Required]
    [Display(Name = "SSH host key fingerprint")]
    public string? HostKeyFingerprint { get; set; }

    [Required]
    [Display(Name = "Public hostname")]
    public string? PublicHostname { get; set; }

    [Range(1, 65535)]
    [Display(Name = "Voice port")]
    public int VoicePort { get; set; } = 9987;

    [BindNever]
    public bool HasPasswordConfigured { get; set; }

    [BindNever]
    public bool ReadOnly { get; set; }
}
