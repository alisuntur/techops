using TechOps.Api.Data;
using TechOps.Api.Entities;
using TechOps.Api.Enums;

namespace TechOps.Api.Services;

public sealed record FaultActivity(Guid FaultId, Guid UserId, string ActionType,
    FaultStatus? OldStatus, FaultStatus? NewStatus, string? Note, DateTime CreatedAt);

public interface IFaultActivityHandler
{
    void Stage(FaultActivity activity);
}

// Stage audit record in the same scoped DbContext; service commits both.
// Synchronous in-process handling, not a durable event bus.
public sealed class FaultActivityHandler(AppDbContext dbContext) : IFaultActivityHandler
{
    public void Stage(FaultActivity activity)
    {
        dbContext.FaultActions.Add(new FaultAction
        {
            Id = Guid.NewGuid(),
            FaultId = activity.FaultId,
            UserId = activity.UserId,
            ActionType = activity.ActionType,
            OldStatus = activity.OldStatus,
            NewStatus = activity.NewStatus,
            Note = activity.Note,
            CreatedAt = activity.CreatedAt
        });
    }
}
