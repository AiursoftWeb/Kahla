using System.ComponentModel.DataAnnotations;

namespace Aiursoft.Kahla.SDK.Models.AddressModels;

public class SignChatDownloadsRequest
{
    [Required]
    [MinLength(1)]
    [MaxLength(50)]
    public List<string> Paths { get; set; } = [];
}

public class CopyChatAttachmentRequest
{
    [Range(1, int.MaxValue)]
    public int SourceThreadId { get; set; }

    [Required]
    [StringLength(512, MinimumLength = 1)]
    public required string SourcePath { get; set; }
}
