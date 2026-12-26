using Aiursoft.AiurProtocol.Models;

namespace Aiursoft.Kahla.SDK.Models.ViewModels;

public class ContactView
{
    public required UserPublicView User { get; init; }
    public DateTime AddTime { get; init; }
}

public class BlockView
{
    public required UserPublicView User { get; init; }
    public DateTime AddTime { get; init; }
}

public class DeviceView
{
    public long Id { get; init; }
    public required string Name { get; init; }
    public required string IpAddress { get; init; }
    public DateTime AddTime { get; init; }
}

public class ReportView
{
    public int Id { get; init; }
    public required string TargetUserId { get; init; }
    public int? TargetThreadId { get; init; }
    public required string Reason { get; init; }
    public ReportStatus Status { get; init; }
    public DateTime ReportTime { get; init; }
}

public class SearchResponse : AiurResponse
{
    public List<UserPublicView> Users { get; init; } = [];
    public List<ThreadPublicView> Threads { get; init; } = [];
}

public class VapidPublicKeyResponse : AiurResponse
{
    public required string PublicKey { get; init; }
}

public class TestPushResponse : AiurResponse
{
    public int Attempted { get; init; }
    public int Delivered { get; init; }
    public int Pruned { get; init; }
}
