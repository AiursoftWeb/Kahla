using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.Kahla.Entities;
using Aiursoft.Kahla.SDK.Models.AddressModels;
using Aiursoft.Kahla.SDK.Models.ViewModels;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.Kahla.Controllers.Api;

[Authorize]
[LimitPerMin(240)]
[Route("api/messages")]
[ApiController]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
public class MessagesApiController(
    UserManager<User> userManager,
    ChatMessageService chatMessageService) : ControllerBase
{
    [HttpGet("{threadId:int}")]
    public async Task<IActionResult> Range(
        [FromRoute] int threadId,
        [FromQuery] int start = 0,
        [FromQuery] int take = ChatMessageService.DefaultPageSize)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var result = await chatMessageService.GetMessagesAsync(
            currentUserId,
            threadId,
            start,
            take,
            HttpContext,
            HttpContext.RequestAborted);

        if (result.Code != Code.ResultShown)
        {
            return this.Protocol(result.Code, result.Message);
        }

        return this.Protocol(new ThreadMessagesResponse
        {
            Code = Code.ResultShown,
            Message = result.Message,
            ThreadId = threadId,
            TotalCount = result.TotalCount,
            StartOffset = result.StartOffset,
            Messages = result.Messages
        });
    }

    [HttpGet("{threadId:int}/tail")]
    public async Task<IActionResult> Tail(
        [FromRoute] int threadId,
        [FromQuery] int take = ChatMessageService.DefaultPageSize)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var result = await chatMessageService.GetTailMessagesAsync(
            currentUserId,
            threadId,
            take,
            HttpContext,
            HttpContext.RequestAborted);

        if (result.Code != Code.ResultShown)
        {
            return this.Protocol(result.Code, result.Message);
        }

        return this.Protocol(new ThreadMessagesResponse
        {
            Code = Code.ResultShown,
            Message = result.Message,
            ThreadId = threadId,
            TotalCount = result.TotalCount,
            StartOffset = result.StartOffset,
            Messages = result.Messages
        });
    }

    [HttpPost("{threadId:int}")]
    public async Task<IActionResult> Send(
        [FromRoute] int threadId,
        [FromBody] SendMessagesRequest request)
    {
        var currentUserId = userManager.GetUserId(User)!;
        var result = await chatMessageService.SendMessagesAsync(
            currentUserId,
            threadId,
            request.Commits,
            HttpContext,
            HttpContext.RequestAborted);

        if (result.Code != Code.JobDone)
        {
            return this.Protocol(result.Code, result.Message);
        }

        return this.Protocol(new SendMessageResponse
        {
            Code = Code.JobDone,
            Message = result.Message,
            ThreadId = threadId,
            StartOffset = result.StartOffset,
            TotalCount = result.TotalCount,
            Messages = result.Messages
        });
    }
}
