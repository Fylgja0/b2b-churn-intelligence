using ChurnIntelligence.Application.Abstractions.Common;

namespace ChurnIntelligence.Application.Abstractions.Interventions;

public sealed record InterventionEventDto(
    Guid Id,
    Guid TenantId,
    Guid? RecommendationId,
    Guid? ActorUserId,
    string EventType,
    string? Channel,
    string? Notes,
    string? EventPayload,
    DateTimeOffset OccurredAt,
    DateTimeOffset CreatedAt);

public sealed record ListInterventionEventsQuery(
    Guid PredictionRunId,
    Guid RecommendationId,
    int Page = 1,
    int PageSize = 20);

public sealed record CreateInterventionEventCommand(
    Guid PredictionRunId,
    Guid RecommendationId,
    string EventType,
    string Channel,
    string? Notes,
    string? EventPayload,
    Guid ActorUserId);

public enum CreateInterventionEventFailureReason
{
    None = 0,
    RecommendationNotFound = 1,
    InvalidInput = 2,
    TerminalRecommendation = 3,
    NonOperationalPredictionRun = 4
}

public sealed record CreateInterventionEventResult(
    bool Succeeded,
    CreateInterventionEventFailureReason FailureReason,
    string? ErrorMessage,
    InterventionEventDto? Event);

public interface IInterventionEventService
{
    Task<PagedResult<InterventionEventDto>?> ListByRecommendationAsync(
        ListInterventionEventsQuery query,
        CancellationToken cancellationToken = default);

    Task<CreateInterventionEventResult> CreateAsync(
        CreateInterventionEventCommand command,
        CancellationToken cancellationToken = default);
}
