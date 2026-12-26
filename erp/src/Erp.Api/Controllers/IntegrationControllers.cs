using Erp.Application.Common;
using Erp.Application.Integration;
using Erp.Domain.Common;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Erp.Api.Controllers;

/// <summary>
/// The door for other systems. Only an Integration account gets in (bearer token from /api/v1/auth/token, no cookies, no CSRF),
/// and it can do nothing else in the ERP (see DriverScopeMiddleware).
/// </summary>
[ApiController]
[Authorize(Policy = Policies.IntegrationApi)]
[Route("api/v1/integration")]
public class IntegrationController(IIncomingOrderService svc, IValidator<IncomingOrderInput> validator) : ControllerBase
{
    public const string WebsiteSource = "website";

    /// <summary>
    /// Stores an order from the website. 201 the first time; 200 with the same answer when the same order is sent again;
    /// 409 when the same external id arrives with different content. Nothing else happens in the ERP.
    /// </summary>
    [HttpPost("incoming-orders")]
    [RequestSizeLimit(256 * 1024)]
    public async Task<IActionResult> Receive([FromBody] IncomingOrderInput input, CancellationToken ct)
    {
        if (input is null) return BadRequest(ApiResponse.Fail("Request body is required."));
        var result = await validator.ValidateAsync(input, ct);
        if (!result.IsValid)
            return BadRequest(ApiResponse.Fail("Validation failed.", result.Errors.GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray())));
        try
        {
            var (receipt, replayed) = await svc.ReceiveAsync(WebsiteSource, input, ct);
            return replayed ? Ok(ApiResponse.Ok(receipt)) : StatusCode(StatusCodes.Status201Created, ApiResponse.Ok(receipt));
        }
        catch (IncomingOrderConflictException ex)
        {
            return Conflict(ApiResponse.Fail($"Order {ex.Number} was already received with different content."));
        }
    }
}

/// <summary>Lets sales staff see the orders that arrived from the website (read only for now).</summary>
[ApiController]
[Authorize(Policy = Policies.ViewSales)]
[Route("api/v1/incoming-orders")]
public class IncomingOrdersController(IIncomingOrderService svc) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) => Ok(ApiResponse.Ok(await svc.ListAsync(ct)));

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id, CancellationToken ct) => Ok(ApiResponse.Ok(await svc.GetAsync(id, ct)));
}
