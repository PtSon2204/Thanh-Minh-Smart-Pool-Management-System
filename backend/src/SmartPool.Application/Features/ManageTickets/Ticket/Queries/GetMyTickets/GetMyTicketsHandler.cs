using MediatR;
using SmartPool.Application.Common.Time;
using SmartPool.Application.Features.AccessControlPool.Contracts;
using SmartPool.Application.Interfaces.Repositories;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SmartPool.Application.Features.ManageTickets.Ticket.Queries.GetMyTickets
{
    public class GetMyTicketsHandler : IRequestHandler<GetMyTicketsQuery, List<MyTicketDto>>
    {
        private readonly ITicketOrderOperations _ticketOrderOperations;
        private readonly ITicketTypeOperations _ticketTypeOperations;
        private readonly IUserOperations _userOperations;
        private readonly TimeProvider _timeProvider;

        public GetMyTicketsHandler(
            ITicketOrderOperations ticketOrderOperations,
            ITicketTypeOperations ticketTypeOperations,
            IUserOperations userOperations,
            TimeProvider? timeProvider = null)
        {
            _ticketOrderOperations = ticketOrderOperations;
            _ticketTypeOperations = ticketTypeOperations;
            _userOperations = userOperations;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public async Task<List<MyTicketDto>> Handle(GetMyTicketsQuery request, CancellationToken cancellationToken)
        {
            var tickets = await _ticketOrderOperations.GetTicketsByUserIdAsync(request.UserId, cancellationToken);
            
            var user = await _userOperations.GetByIdAsync(request.UserId, cancellationToken);
            var ticketTypes = await _ticketTypeOperations.GetAllAsync(cancellationToken);
            var typeDict = ticketTypes.ToDictionary(t => t.Id);
            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

            var result = new List<MyTicketDto>();
            foreach (var t in tickets.OrderByDescending(x => x.CreatedAt))
            {
                var type = typeDict.ContainsKey(t.TicketTypeId) ? typeDict[t.TicketTypeId] : null;
                var isExpired = !PoolAccessValues.IsUsed(t.Status)
                    && (PoolAccessValues.IsExpired(t.Status) || !VietnamTimeBoundary.HasNotExpired(t.ExpiryDate, utcNow));
                result.Add(new MyTicketDto
                {
                    Id = t.Id,
                    QrCode = t.QrCode,
                    TicketName = type?.Name ?? "Unknown",
                    TicketCategory = type?.TicketCategory ?? "",
                    IssueDate = t.IssueDate,
                    ExpiryDate = t.ExpiryDate,
                    RemainingEntries = type?.TicketCategory == "VE_THANG" ? null : t.RemainingEntries,
                    TotalEntries = type?.TotalEntries,
                    Status = t.Status ?? "",
                    IsExpired = isExpired,
                    CustomerName = user?.Username ?? ""
                });
            }

            return result;
        }
    }
}
