using FluentValidation;
using MediatR;
using SmartPool.Application.Common.Models;
using SmartPool.Application.Features.ManageSwimClasses.Queries.GetSwimClasses;
using SmartPool.Application.Interfaces.Repositories;

namespace SmartPool.Application.Features.ManageSwimClasses.Queries.PublicCatalog;

public sealed class GetPublicSwimClassesQuery : IRequest<PagedResponse<SwimClassListItem>>
{
    public string? SearchTerm { get; set; }
    public int PageIndex { get; set; } = 1;
    public int PageSize { get; set; } = 10;
}

public sealed class GetPublicSwimClassesHandler(
    ISwimClassOperations operations,
    IValidator<GetSwimClassesQuery> validator)
    : IRequestHandler<GetPublicSwimClassesQuery, PagedResponse<SwimClassListItem>>
{
    public async Task<PagedResponse<SwimClassListItem>> Handle(
        GetPublicSwimClassesQuery request, CancellationToken cancellationToken)
    {
        var query = new GetSwimClassesQuery
        {
            SearchTerm = request.SearchTerm,
            PageIndex = request.PageIndex,
            PageSize = request.PageSize,
            RegistrationOpenNow = true
        };
        await validator.ValidateAndThrowAsync(query, cancellationToken);
        return await operations.GetListAsync(query, Guid.Empty, "PUBLIC", cancellationToken);
    }
}

public sealed record GetPublicSwimClassByIdQuery(Guid ClassId) : IRequest<PublicSwimClassDetailResponse>;

public sealed class GetPublicSwimClassByIdHandler(ISwimClassOperations operations)
    : IRequestHandler<GetPublicSwimClassByIdQuery, PublicSwimClassDetailResponse>
{
    public async Task<PublicSwimClassDetailResponse> Handle(
        GetPublicSwimClassByIdQuery request, CancellationToken cancellationToken)
    {
        var detail = await operations.GetByIdAsync(request.ClassId, Guid.Empty, "PUBLIC", cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy lớp dạy bơi.");
        return new PublicSwimClassDetailResponse(
            detail.Id, detail.Name, detail.Description, detail.Capacity, detail.Fee, detail.CoachName,
            detail.RegistrationStartAt, detail.RegistrationEndAt, detail.Status,
            detail.ConfirmedStudentCount, detail.Sessions.Select(session => new PublicSwimClassSession(
                session.Id, session.CoachName, session.StartsAt, session.EndsAt, session.Status)).ToArray());
    }
}

public sealed record PublicSwimClassDetailResponse(
    Guid Id, string Name, string? Description, int Capacity, decimal Fee, string? CoachName,
    DateTime RegistrationStartAt, DateTime RegistrationEndAt, string Status,
    int ConfirmedStudentCount, IReadOnlyList<PublicSwimClassSession> Sessions);

public sealed record PublicSwimClassSession(
    Guid Id, string? CoachName, DateTime StartsAt, DateTime EndsAt, string Status);
