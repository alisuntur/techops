using TechOps.Api.Enums;

namespace TechOps.Api.Services;

// Single source of truth for fault lifecycle transition rules.
public static class FaultStateMachine
{
    public static bool CanTransition(FaultStatus currentStatus, FaultStatus targetStatus) => currentStatus switch
    {
        FaultStatus.New => targetStatus is FaultStatus.Assigned or FaultStatus.InReview or FaultStatus.Waiting,
        FaultStatus.Assigned => targetStatus is FaultStatus.InReview or FaultStatus.InProgress or FaultStatus.Waiting,
        FaultStatus.InReview => targetStatus is FaultStatus.InProgress or FaultStatus.Waiting or FaultStatus.Resolved,
        FaultStatus.InProgress => targetStatus is FaultStatus.Waiting or FaultStatus.Resolved,
        FaultStatus.Waiting => targetStatus is FaultStatus.InReview or FaultStatus.InProgress or FaultStatus.Resolved,
        FaultStatus.Resolved => targetStatus is FaultStatus.Closed or FaultStatus.InProgress,
        FaultStatus.Closed => false,
        _ => false
    };
}
