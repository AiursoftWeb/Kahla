using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.Push;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.Kahla.Controllers.Api;

[Authorize]
[LimitPerMin]
[Route("api/devices")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public class DevicesApiController(
    TemplateDbContext dbContext,
    UserManager<User> userManager,
    VapidKeyService vapidKeyService) : ControllerBase
{
    [HttpGet("vapid-public-key")]
    public async Task<IActionResult> GetVapidPublicKey()
    {
        var publicKey = await vapidKeyService.GetPublicKeyAsync();
        return this.Protocol(new VapidPublicKeyResponse
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved VAPID public key.",
            PublicKey = publicKey
        });
    }

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var currentUserId = userManager.GetUserId(User)!;
        var devices = await dbContext.Devices
            .AsNoTracking()
            .Where(d => d.OwnerId == currentUserId)
            .OrderByDescending(d => d.AddTime)
            .Select(d => new DeviceView
            {
                Id = d.Id,
                Name = d.Name,
                IpAddress = d.IpAddress,
                AddTime = d.AddTime
            })
            .ToListAsync();

        return this.Protocol(new AiurCollection<DeviceView>(devices)
        {
            Code = Code.ResultShown,
            Message = "Successfully retrieved registered devices."
        });
    }

    [HttpPost]
    public async Task<IActionResult> Register([FromBody] RegisterDeviceRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (ipAddress.Length > 64)
        {
            ipAddress = ipAddress[..64];
        }

        var existing = await dbContext.Devices
            .FirstOrDefaultAsync(d => d.OwnerId == currentUserId && d.PushEndpoint == request.PushEndpoint);

        if (existing != null)
        {
            existing.Name = request.Name.Trim();
            existing.PushP256Dh = request.PushP256Dh;
            existing.PushAuth = request.PushAuth;
            await dbContext.SaveChangesAsync();
            return this.Protocol(new AiurValue<long>(existing.Id)
            {
                Code = Code.JobDone,
                Message = "Device push subscription updated."
            });
        }

        var device = new Device
        {
            Name = request.Name.Trim(),
            IpAddress = ipAddress,
            OwnerId = currentUserId,
            PushEndpoint = request.PushEndpoint,
            PushP256Dh = request.PushP256Dh,
            PushAuth = request.PushAuth
        };
        dbContext.Devices.Add(device);
        await dbContext.SaveChangesAsync();

        return this.Protocol(new AiurValue<long>(device.Id)
        {
            Code = Code.JobDone,
            Message = "Device registered."
        });
    }

    [HttpDelete("{deviceId:long}")]
    public async Task<IActionResult> Delete([FromRoute] long deviceId)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var device = await dbContext.Devices
            .FirstOrDefaultAsync(d => d.Id == deviceId && d.OwnerId == currentUserId);
        if (device == null)
        {
            return this.Protocol(Code.NotFound, "Device not found.");
        }

        dbContext.Devices.Remove(device);
        await dbContext.SaveChangesAsync();
        return this.Protocol(Code.JobDone, "Device removed.");
    }
}
