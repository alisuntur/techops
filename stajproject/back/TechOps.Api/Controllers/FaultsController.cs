using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TechOps.Api.Models;
using TechOps.Api.Services;

namespace TechOps.Api.Controllers;

[ApiController]
[Authorize(Roles = "Admin,Yönetici,Teknik Personel,Operatör")]
[Route("api/faults")]
public sealed class FaultsController(IFaultService service) : ControllerBase
{
    private const string AdminManagerRoles = "Admin,Yönetici";
    private const string TechnicalOperationRoles = "Admin,Yönetici,Teknik Personel";

    [HttpGet]
    public async Task<IActionResult> GetFaults(
        [FromQuery] string? search,
        [FromQuery] string? status,
        [FromQuery] string? priority,
        [FromQuery] string? source,
        [FromQuery] Guid? locationId,
        [FromQuery] Guid? technicalSystemId,
        [FromQuery] Guid? equipmentId,
        [FromQuery] Guid? assignedToUserId,
        [FromQuery] DateTime? createdFrom,
        [FromQuery] DateTime? createdTo,
        CancellationToken cancellationToken)
    {
        return ToActionResult(await service.GetFaults(search, status, priority, source, locationId, technicalSystemId, equipmentId, assignedToUserId, createdFrom, createdTo, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetFault(Guid id, CancellationToken cancellationToken)
    {
        return ToActionResult(await service.GetFault(id, cancellationToken));
    }

    [HttpPost]
    public async Task<IActionResult> CreateFault(CreateFaultRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var currentUserId))
            return Unauthorized(new { message = "Token kullanıcı bilgisi geçersiz." });
        return ToActionResult(await service.CreateFault(request, currentUserId, cancellationToken));
    }

    [Authorize(Roles = AdminManagerRoles)]
    [HttpPost("{id:guid}/assign")]
    public async Task<IActionResult> AssignFault(Guid id, AssignFaultRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var currentUserId))
            return Unauthorized(new { message = "Token kullanıcı bilgisi geçersiz." });
        return ToActionResult(await service.AssignFault(id, request, currentUserId, cancellationToken));
    }

    [Authorize(Roles = TechnicalOperationRoles)]
    [HttpPost("{id:guid}/actions")]
    public async Task<IActionResult> AddFaultAction(Guid id, AddFaultActionRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var currentUserId))
            return Unauthorized(new { message = "Token kullanıcı bilgisi geçersiz." });
        return ToActionResult(await service.AddFaultAction(id, request, currentUserId, cancellationToken));
    }

    [Authorize(Roles = TechnicalOperationRoles)]
    [HttpPatch("{id:guid}/status")]
    public async Task<IActionResult> UpdateFaultStatus(Guid id, UpdateFaultStatusRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var currentUserId))
            return Unauthorized(new { message = "Token kullanıcı bilgisi geçersiz." });
        return ToActionResult(await service.UpdateFaultStatus(id, request, currentUserId, cancellationToken));
    }

    [Authorize(Roles = TechnicalOperationRoles)]
    [HttpPost("{id:guid}/resolve")]
    public async Task<IActionResult> ResolveFault(Guid id, ResolveFaultRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var currentUserId))
            return Unauthorized(new { message = "Token kullanıcı bilgisi geçersiz." });
        return ToActionResult(await service.ResolveFault(id, request, currentUserId, cancellationToken));
    }

    [Authorize(Roles = AdminManagerRoles)]
    [HttpPost("{id:guid}/close")]
    public async Task<IActionResult> CloseFault(Guid id, CloseFaultRequest request, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var currentUserId))
            return Unauthorized(new { message = "Token kullanıcı bilgisi geçersiz." });
        return ToActionResult(await service.CloseFault(id, request, currentUserId, cancellationToken));
    }

    private IActionResult ToActionResult(FaultResult result) => result.Outcome switch
    {
        FaultOutcome.Success => Ok(result.Value),
        FaultOutcome.Created => CreatedAtAction(nameof(GetFault), new { id = result.Id }, result.Value),
        FaultOutcome.Invalid => BadRequest(new { message = result.Message }),
        FaultOutcome.Missing => NotFound(new { message = result.Message }),
        _ => throw new InvalidOperationException("Unknown fault outcome.")
    };
}
