using System.ComponentModel.DataAnnotations;

namespace Aiursoft.Kahla.SDK.Models.AddressModels;

public class SignChatDownloadsRequest
{
    [Required]
    [MinLength(1)]
    [MaxLength(50)]
    public List<string> Paths { get; set; } = [];
}
