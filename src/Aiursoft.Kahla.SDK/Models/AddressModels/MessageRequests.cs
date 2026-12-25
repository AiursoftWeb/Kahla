using System.ComponentModel.DataAnnotations;

namespace Aiursoft.Kahla.SDK.Models.AddressModels;

public class PushMessageCommitInput
{
    /// <summary>
    /// Optional client-generated GUID for optimistic UI reconciliation.
    /// If omitted, the server generates a new GUID.
    /// </summary>
    [StringLength(64)]
    public string? Id { get; set; }

    [Required]
    [StringLength(16384, MinimumLength = 1)]
    public required string Content { get; set; }

    [StringLength(200)]
    public string? Preview { get; set; }

    public List<string>? Ats { get; set; }

    /// <summary>
    /// Reserved bitfield for future message attributes (e.g., rich payload, system message, reply metadata).
    /// </summary>
    public int Flags { get; set; }
}

public class SendMessagesRequest
{
    [Required]
    [MinLength(1)]
    [MaxLength(50)]
    public List<PushMessageCommitInput> Commits { get; set; } = [];
}
