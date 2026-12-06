using Microsoft.EntityFrameworkCore;
using TechOps.Api.Data;
using TechOps.Api.Entities;
using TechOps.Api.Enums;
using TechOps.Api.Models;

namespace TechOps.Api.Services;

public enum FaultOutcome { Success, Created, Invalid, Missing }

public sealed record FaultResult(FaultOutcome Outcome, object? Value = null, string? Message = null, Guid? Id = null)
{
    public static FaultResult Success(object value) => new(FaultOutcome.Success, value);
    public static FaultResult Created(Guid id, object value) => new(FaultOutcome.Created, value, Id: id);
    public static FaultResult Invalid(string message) => new(FaultOutcome.Invalid, Message: message);
    public static FaultResult Missing(string message) => new(FaultOutcome.Missing, Message: message);
}

public interface IFaultService
{
    Task<FaultResult> GetFaults(string? search, string? status, string? priority, string? source, Guid? locationId, Guid? technicalSystemId, Guid? equipmentId, Guid? assignedToUserId, DateTime? createdFrom, DateTime? createdTo, CancellationToken cancellationToken);
    Task<FaultResult> GetFault(Guid id, CancellationToken cancellationToken);
    Task<FaultResult> CreateFault(CreateFaultRequest request, Guid currentUserId, CancellationToken cancellationToken);
    Task<FaultResult> AssignFault(Guid id, AssignFaultRequest request, Guid currentUserId, CancellationToken cancellationToken);
    Task<FaultResult> AddFaultAction(Guid id, AddFaultActionRequest request, Guid currentUserId, CancellationToken cancellationToken);
    Task<FaultResult> UpdateFaultStatus(Guid id, UpdateFaultStatusRequest request, Guid currentUserId, CancellationToken cancellationToken);
    Task<FaultResult> ResolveFault(Guid id, ResolveFaultRequest request, Guid currentUserId, CancellationToken cancellationToken);
    Task<FaultResult> CloseFault(Guid id, CloseFaultRequest request, Guid currentUserId, CancellationToken cancellationToken);
}

public sealed class FaultService(AppDbContext dbContext, IFaultActivityHandler eventHandler) : IFaultService
{
    private const string TechnicianRole = "Teknik Personel";

    public async Task<FaultResult> GetFaults(
        string? search,
        string? status,
        string? priority,
        string? source,
        Guid? locationId,
        Guid? technicalSystemId,
        Guid? equipmentId,
        Guid? assignedToUserId,
        DateTime? createdFrom,
        DateTime? createdTo,
        CancellationToken cancellationToken)
    {
        var query = dbContext.Faults
            .Include(x => x.Equipment)
            .Include(x => x.Location)
            .Include(x => x.TechnicalSystem)
            .Include(x => x.CreatedByUser)
            .Include(x => x.AssignedToUser)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var lookup = search.Trim().ToLowerInvariant();
            query = query.Where(x =>
                x.FaultNo.ToLower().Contains(lookup) ||
                x.Description.ToLower().Contains(lookup) ||
                x.Equipment.Code.ToLower().Contains(lookup) ||
                x.Equipment.Name.ToLower().Contains(lookup));
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!TryParseStatus(status, out var parsedStatus))
            {
                return FaultResult.Invalid("Geçersiz arıza durumu.");
            }

            query = query.Where(x => x.Status == parsedStatus);
        }

        if (!string.IsNullOrWhiteSpace(priority))
        {
            if (!TryParsePriority(priority, out var parsedPriority))
            {
                return FaultResult.Invalid("Geçersiz arıza önceliği.");
            }

            query = query.Where(x => x.Priority == parsedPriority);
        }

        if (!string.IsNullOrWhiteSpace(source))
        {
            if (!TryParseSource(source, out var parsedSource))
            {
                return FaultResult.Invalid("Geçersiz arıza kaynağı.");
            }

            query = query.Where(x => x.Source == parsedSource);
        }

        if (locationId.HasValue)
        {
            query = query.Where(x => x.LocationId == locationId.Value);
        }

        if (technicalSystemId.HasValue)
        {
            query = query.Where(x => x.TechnicalSystemId == technicalSystemId.Value);
        }

        if (equipmentId.HasValue)
        {
            query = query.Where(x => x.EquipmentId == equipmentId.Value);
        }

        if (assignedToUserId.HasValue)
        {
            query = query.Where(x => x.AssignedToUserId == assignedToUserId.Value);
        }

        if (createdFrom.HasValue)
        {
            var from = NormalizeQueryDateTime(createdFrom.Value);
            query = query.Where(x => x.CreatedAt >= from);
        }

        if (createdTo.HasValue)
        {
            var to = NormalizeQueryDateTime(createdTo.Value);
            query = query.Where(x => x.CreatedAt <= to);
        }

        var faults = await query
            .OrderByDescending(x => x.CreatedAt)
            .ThenBy(x => x.FaultNo)
            .Select(x => MapListItem(x))
            .ToListAsync(cancellationToken);

        return FaultResult.Success(faults);
    }

    public async Task<FaultResult> GetFault(Guid id, CancellationToken cancellationToken)
    {
        var fault = await FaultDetailQuery()
            .SingleOrDefaultAsync(x => x.Id == id, cancellationToken);

        return fault is null ? FaultResult.Missing("Arıza bulunamadı.") : FaultResult.Success(MapDetail(fault));
    }

    public async Task<FaultResult> CreateFault(CreateFaultRequest request, Guid currentUserId, CancellationToken cancellationToken)
    {
        if (request.EquipmentId == Guid.Empty)
        {
            return FaultResult.Invalid("Ekipman seçimi zorunludur.");
        }

        if (string.IsNullOrWhiteSpace(request.Description))
        {
            return FaultResult.Invalid("Arıza açıklaması zorunludur.");
        }

        if (!TryParseSource(request.Source, out var source))
        {
            return FaultResult.Invalid("Geçersiz arıza kaynağı.");
        }

        if (!TryParsePriority(request.Priority, out var priority))
        {
            return FaultResult.Invalid("Geçersiz arıza önceliği.");
        }

        var equipment = await dbContext.Equipment
            .Include(x => x.Location)
            .Include(x => x.TechnicalSystem)
            .SingleOrDefaultAsync(x => x.Id == request.EquipmentId, cancellationToken);

        if (equipment is null)
        {
            return FaultResult.Invalid("Seçilen ekipman bulunamadı.");
        }

        if (!equipment.IsActive || equipment.Status != EquipmentStatus.Active || !equipment.Location.IsActive || !equipment.TechnicalSystem.IsActive)
        {
            return FaultResult.Invalid("Arıza yalnızca aktif ekipman için oluşturulabilir.");
        }

        var now = DateTime.UtcNow;
        var fault = new Fault
        {
            Id = Guid.NewGuid(),
            FaultNo = await GenerateFaultNo(now.Year, cancellationToken),
            EquipmentId = equipment.Id,
            LocationId = equipment.LocationId,
            TechnicalSystemId = equipment.TechnicalSystemId,
            CreatedByUserId = currentUserId,
            Source = source,
            Priority = priority,
            Status = FaultStatus.New,
            Description = request.Description.Trim(),
            CreatedAt = now
        };

        dbContext.Faults.Add(fault);
        eventHandler.Stage(new FaultActivity(
            fault.Id,
            currentUserId,
            "Created",
            null,
            FaultStatus.New,
            "Arıza kaydı oluşturuldu.",
            now));

        await dbContext.SaveChangesAsync(cancellationToken);

        var created = await FaultDetailQuery()
            .SingleAsync(x => x.Id == fault.Id, cancellationToken);

        return FaultResult.Created(created.Id, MapDetail(created));
    }

    public async Task<FaultResult> AssignFault(Guid id, AssignFaultRequest request, Guid currentUserId, CancellationToken cancellationToken)
    {
        var fault = await dbContext.Faults.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (fault is null)
        {
            return FaultResult.Missing("Arıza bulunamadı.");
        }

        if (fault.Status is FaultStatus.Resolved or FaultStatus.Closed)
        {
            return FaultResult.Invalid("Çözülmüş veya kapatılmış arızaya personel atanamaz.");
        }

        if (request.AssignedToUserId == Guid.Empty)
        {
            return FaultResult.Invalid("Atanacak teknik personel seçilmelidir.");
        }

        var assignee = await dbContext.Users
            .Include(x => x.Role)
            .SingleOrDefaultAsync(x => x.Id == request.AssignedToUserId && x.IsActive, cancellationToken);

        if (assignee is null || assignee.Role.Name != TechnicianRole)
        {
            return FaultResult.Invalid("Arıza yalnızca aktif teknik personele atanabilir.");
        }

        var now = DateTime.UtcNow;
        var oldStatus = fault.Status;
        fault.AssignedToUserId = assignee.Id;
        fault.AssignedAt = now;
        fault.Status = fault.Status == FaultStatus.New ? FaultStatus.Assigned : fault.Status;
        fault.WaitingReason = fault.Status == FaultStatus.Waiting ? fault.WaitingReason : null;
        fault.UpdatedAt = now;

        eventHandler.Stage(new FaultActivity(
            fault.Id,
            currentUserId,
            "Assigned",
            oldStatus,
            fault.Status,
            NormalizeOptional(request.Note) ?? $"{assignee.FullName} kullanıcısına atandı.",
            now));

        await dbContext.SaveChangesAsync(cancellationToken);

        var updated = await FaultDetailQuery().SingleAsync(x => x.Id == id, cancellationToken);
        return FaultResult.Success(MapDetail(updated));
    }

    public async Task<FaultResult> AddFaultAction(Guid id, AddFaultActionRequest request, Guid currentUserId, CancellationToken cancellationToken)
    {
        var fault = await dbContext.Faults.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (fault is null)
        {
            return FaultResult.Missing("Arıza bulunamadı.");
        }

        if (fault.Status == FaultStatus.Closed)
        {
            return FaultResult.Invalid("Kapatılmış arıza üzerinde işlem yapılamaz.");
        }

        if (string.IsNullOrWhiteSpace(request.Note))
        {
            return FaultResult.Invalid("İşlem notu zorunludur.");
        }

        var now = DateTime.UtcNow;
        fault.UpdatedAt = now;

        eventHandler.Stage(new FaultActivity(
            fault.Id,
            currentUserId,
            "NoteAdded",
            fault.Status,
            fault.Status,
            request.Note.Trim(),
            now));

        await dbContext.SaveChangesAsync(cancellationToken);

        var updated = await FaultDetailQuery().SingleAsync(x => x.Id == id, cancellationToken);
        return FaultResult.Success(MapDetail(updated));
    }

    public async Task<FaultResult> UpdateFaultStatus(Guid id, UpdateFaultStatusRequest request, Guid currentUserId, CancellationToken cancellationToken)
    {
        if (!TryParseStatus(request.Status, out var targetStatus))
        {
            return FaultResult.Invalid("Geçersiz arıza durumu.");
        }

        if (targetStatus == FaultStatus.Assigned)
        {
            return FaultResult.Invalid("Atama işlemi için assign endpointi kullanılmalıdır.");
        }

        if (targetStatus == FaultStatus.Resolved)
        {
            return FaultResult.Invalid("Çözüm işlemi için resolve endpointi kullanılmalıdır.");
        }

        if (targetStatus == FaultStatus.Closed)
        {
            return FaultResult.Invalid("Kapatma işlemi için close endpointi kullanılmalıdır.");
        }

        var fault = await dbContext.Faults.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (fault is null)
        {
            return FaultResult.Missing("Arıza bulunamadı.");
        }

        if (fault.Status == FaultStatus.Closed)
        {
            return FaultResult.Invalid("Kapatılmış arıza üzerinde işlem yapılamaz.");
        }

        if (fault.Status == targetStatus)
        {
            return FaultResult.Invalid("Yeni durum mevcut durumdan farklı olmalıdır.");
        }

        if (!FaultStateMachine.CanTransition(fault.Status, targetStatus))
        {
            return FaultResult.Invalid($"{fault.Status} durumundan {targetStatus} durumuna geçiş yapılamaz.");
        }

        if (targetStatus == FaultStatus.Waiting && string.IsNullOrWhiteSpace(request.WaitingReason))
        {
            return FaultResult.Invalid("Bekleme durumuna geçerken bekleme nedeni zorunludur.");
        }

        var now = DateTime.UtcNow;
        var oldStatus = fault.Status;
        fault.Status = targetStatus;
        fault.WaitingReason = targetStatus == FaultStatus.Waiting ? request.WaitingReason!.Trim() : null;
        fault.UpdatedAt = now;

        if (oldStatus == FaultStatus.Resolved)
        {
            fault.ResolvedByUserId = null;
            fault.ResolvedAt = null;
            fault.ResolutionDescription = null;
        }

        eventHandler.Stage(new FaultActivity(
            fault.Id,
            currentUserId,
            "StatusChanged",
            oldStatus,
            targetStatus,
            NormalizeOptional(request.Note) ?? $"Arıza durumu {oldStatus} -> {targetStatus} olarak güncellendi.",
            now));

        await dbContext.SaveChangesAsync(cancellationToken);

        var updated = await FaultDetailQuery().SingleAsync(x => x.Id == id, cancellationToken);
        return FaultResult.Success(MapDetail(updated));
    }

    public async Task<FaultResult> ResolveFault(Guid id, ResolveFaultRequest request, Guid currentUserId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ResolutionDescription))
        {
            return FaultResult.Invalid("Çözüm açıklaması zorunludur.");
        }

        var fault = await dbContext.Faults.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (fault is null)
        {
            return FaultResult.Missing("Arıza bulunamadı.");
        }

        if (fault.Status == FaultStatus.Closed)
        {
            return FaultResult.Invalid("Kapatılmış arıza üzerinde işlem yapılamaz.");
        }

        if (fault.Status == FaultStatus.Resolved)
        {
            return FaultResult.Invalid("Arıza zaten çözüldü durumunda.");
        }

        if (!FaultStateMachine.CanTransition(fault.Status, FaultStatus.Resolved))
        {
            return FaultResult.Invalid($"{fault.Status} durumundan Resolved durumuna geçiş yapılamaz.");
        }

        var now = DateTime.UtcNow;
        var oldStatus = fault.Status;
        fault.Status = FaultStatus.Resolved;
        fault.ResolvedByUserId = currentUserId;
        fault.ResolvedAt = now;
        fault.ResolutionDescription = request.ResolutionDescription.Trim();
        fault.WaitingReason = null;
        fault.UpdatedAt = now;

        eventHandler.Stage(new FaultActivity(
            fault.Id,
            currentUserId,
            "Resolved",
            oldStatus,
            FaultStatus.Resolved,
            fault.ResolutionDescription,
            now));

        await dbContext.SaveChangesAsync(cancellationToken);

        var updated = await FaultDetailQuery().SingleAsync(x => x.Id == id, cancellationToken);
        return FaultResult.Success(MapDetail(updated));
    }

    public async Task<FaultResult> CloseFault(Guid id, CloseFaultRequest request, Guid currentUserId, CancellationToken cancellationToken)
    {
        var fault = await dbContext.Faults.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (fault is null)
        {
            return FaultResult.Missing("Arıza bulunamadı.");
        }

        if (fault.Status == FaultStatus.Closed)
        {
            return FaultResult.Invalid("Arıza zaten kapatılmış durumda.");
        }

        if (!FaultStateMachine.CanTransition(fault.Status, FaultStatus.Closed))
        {
            return FaultResult.Invalid("Arıza kapatılmadan önce çözüldü durumuna alınmalıdır.");
        }

        var now = DateTime.UtcNow;
        var oldStatus = fault.Status;
        fault.Status = FaultStatus.Closed;
        fault.ClosedByUserId = currentUserId;
        fault.ClosedAt = now;
        fault.UpdatedAt = now;

        eventHandler.Stage(new FaultActivity(
            fault.Id,
            currentUserId,
            "Closed",
            oldStatus,
            FaultStatus.Closed,
            NormalizeOptional(request.Note) ?? "Arıza kapatıldı.",
            now));

        await dbContext.SaveChangesAsync(cancellationToken);

        var updated = await FaultDetailQuery().SingleAsync(x => x.Id == id, cancellationToken);
        return FaultResult.Success(MapDetail(updated));
    }

    private IQueryable<Fault> FaultDetailQuery() => dbContext.Faults
        .Include(x => x.Equipment)
        .Include(x => x.Location)
        .Include(x => x.TechnicalSystem)
        .Include(x => x.CreatedByUser)
        .Include(x => x.AssignedToUser)
        .Include(x => x.ResolvedByUser)
        .Include(x => x.ClosedByUser)
        .Include(x => x.Actions)
        .ThenInclude(x => x.User);

    private async Task<string> GenerateFaultNo(int year, CancellationToken cancellationToken)
    {
        var prefix = $"ARZ-{year}-";
        var sequence = await dbContext.Faults.CountAsync(x => x.FaultNo.StartsWith(prefix), cancellationToken) + 1;
        string faultNo;

        do
        {
            faultNo = $"{prefix}{sequence:0000}";
            sequence++;
        }
        while (await dbContext.Faults.AnyAsync(x => x.FaultNo == faultNo, cancellationToken));

        return faultNo;
    }

    private static bool TryParseStatus(string? status, out FaultStatus parsedStatus)
    {
        return Enum.TryParse(status?.Trim(), ignoreCase: true, out parsedStatus) && Enum.IsDefined(parsedStatus);
    }

    private static bool TryParsePriority(string? priority, out FaultPriority parsedPriority)
    {
        return Enum.TryParse(priority?.Trim(), ignoreCase: true, out parsedPriority) && Enum.IsDefined(parsedPriority);
    }

    private static bool TryParseSource(string? source, out FaultSource parsedSource)
    {
        return Enum.TryParse(source?.Trim(), ignoreCase: true, out parsedSource) && Enum.IsDefined(parsedSource);
    }

    private static DateTime NormalizeQueryDateTime(DateTime value) => value.Kind switch
    {
        DateTimeKind.Local => value.ToUniversalTime(),
        DateTimeKind.Utc => value,
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private static FaultListItemDto MapListItem(Fault fault) => new()
    {
        Id = fault.Id,
        FaultNo = fault.FaultNo,
        EquipmentId = fault.EquipmentId,
        EquipmentCode = fault.Equipment.Code,
        EquipmentName = fault.Equipment.Name,
        LocationId = fault.LocationId,
        LocationName = fault.Location.Name,
        TechnicalSystemId = fault.TechnicalSystemId,
        TechnicalSystemName = fault.TechnicalSystem.Name,
        Source = fault.Source.ToString(),
        Priority = fault.Priority.ToString(),
        Status = fault.Status.ToString(),
        CreatedByUserId = fault.CreatedByUserId,
        CreatedByUserName = fault.CreatedByUser.FullName,
        AssignedToUserId = fault.AssignedToUserId,
        AssignedToUserName = fault.AssignedToUser?.FullName,
        CreatedAt = fault.CreatedAt,
        UpdatedAt = fault.UpdatedAt
    };

    private static FaultDetailDto MapDetail(Fault fault) => new()
    {
        Id = fault.Id,
        FaultNo = fault.FaultNo,
        EquipmentId = fault.EquipmentId,
        LocationId = fault.LocationId,
        TechnicalSystemId = fault.TechnicalSystemId,
        EquipmentCode = fault.Equipment.Code,
        EquipmentName = fault.Equipment.Name,
        LocationName = fault.Location.Name,
        TechnicalSystemName = fault.TechnicalSystem.Name,
        Source = fault.Source.ToString(),
        Priority = fault.Priority.ToString(),
        Status = fault.Status.ToString(),
        Description = fault.Description,
        ResolutionDescription = fault.ResolutionDescription,
        WaitingReason = fault.WaitingReason,
        CreatedByUserId = fault.CreatedByUserId,
        CreatedByUserName = fault.CreatedByUser.FullName,
        AssignedToUserId = fault.AssignedToUserId,
        AssignedToUserName = fault.AssignedToUser?.FullName,
        ResolvedByUserId = fault.ResolvedByUserId,
        ResolvedByUserName = fault.ResolvedByUser?.FullName,
        ClosedByUserId = fault.ClosedByUserId,
        ClosedByUserName = fault.ClosedByUser?.FullName,
        CreatedAt = fault.CreatedAt,
        UpdatedAt = fault.UpdatedAt,
        AssignedAt = fault.AssignedAt,
        ResolvedAt = fault.ResolvedAt,
        ClosedAt = fault.ClosedAt,
        Actions = fault.Actions
            .OrderBy(x => x.CreatedAt)
            .Select(x => new FaultActionDto
            {
                Id = x.Id,
                ActionType = x.ActionType,
                UserId = x.UserId,
                UserName = x.User.FullName,
                OldStatus = x.OldStatus?.ToString(),
                NewStatus = x.NewStatus?.ToString(),
                Note = x.Note,
                CreatedAt = x.CreatedAt
            })
            .ToList()
    };

    private static string? NormalizeOptional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
