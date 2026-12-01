using AutoMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SmartPool.Application.Common.Helpers;
using SmartPool.Application.Common.Models;
using SmartPool.Application.Common.Time;
using SmartPool.Application.Features.AccessControlPool.Commands.ConfirmEntry;
using SmartPool.Application.Features.AccessControlPool.Contracts;
using SmartPool.Application.Features.AccessControlPool.Helpers;
using SmartPool.Application.Features.AccessControlPool.Queries.GetDailyEntrySummary;
using SmartPool.Application.Features.AccessControlPool.Queries.GetEntryHistory;
using SmartPool.Application.Features.AccessControlPool.Queries.LookupTicket;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Domain.Entities;
using SmartPool.Domain.Enums;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.Infrastructure.Persistence.Repositories.Tickets
{
    public sealed class PoolAccessOperations : IPoolAccessOperations
    {
        private readonly SmartPoolDbContext _context;
        private readonly IMapper _mapper;
        private readonly TimeProvider _timeProvider;

        public PoolAccessOperations(SmartPoolDbContext context, IMapper mapper, TimeProvider timeProvider)
        {
            _context = context;
            _mapper = mapper;
            _timeProvider = timeProvider;
        }

        public async Task<LookupTicketResponse> LookupAsync(string code, CancellationToken cancellationToken)
        {
            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
            var ticket = await _context.Tickets.AsNoTracking()
                .Include(item => item.TicketType)
                .SingleOrDefaultAsync(item => item.QrCode == code, cancellationToken);
            if (ticket is null)
            {
                return CreateLookupResponse(false, false, "TicketNotFound", null);
            }

            var maintenanceMessage = await GetMaintenanceDenialMessageAsync(cancellationToken);
            bool allowed;
            string reason;
            TicketCategoryEnum category = default;
            var hasCategory = false;
            if (maintenanceMessage is not null)
            {
                hasCategory = TryGetCategory(ticket, out category);
                reason = "PoolMaintenance";
                allowed = false;
            }
            else
            {
                allowed = IsAllowed(ticket, utcNow, out reason, out category);
                hasCategory = reason != "UnsupportedCategory";
                if (allowed
                    && category == TicketCategoryEnum.VE_THANG
                    && await HasAllowedEntryTodayAsync(ticket.Id, utcNow, cancellationToken))
                {
                    reason = "AlreadyEnteredToday";
                    allowed = false;
                }
            }

            DateTime? usedAt = null;
            if (ticket.Status?.ToLower() == PoolAccessValues.Used.ToLower()
                || (hasCategory && (category == TicketCategoryEnum.VE_THANG || category == TicketCategoryEnum.VE_LUOT)))
            {
                usedAt = await _context.EntryLogs.AsNoTracking()
                    .Where(item => item.TicketId == ticket.Id
                        && item.ScanTime != null
                        && (item.Status == PoolAccessValues.Allowed || item.Status.ToLower() == PoolAccessValues.Allowed.ToLower()))
                    .OrderByDescending(item => item.ScanTime)
                    .Select(item => item.ScanTime)
                    .FirstOrDefaultAsync(cancellationToken);

                if (usedAt == null && ticket.Status?.ToLower() == PoolAccessValues.Used.ToLower())
                {
                    usedAt = ticket.UpdatedAt;
                }
            }

            return CreateLookupResponse(true, allowed, reason, ticket, usedAt, maintenanceMessage);
        }

        public Task<ConfirmEntryResponse> ConfirmAsync(
            string code,
            string inputMode,
            Guid operatorId,
            CancellationToken cancellationToken)
            => ConfirmAsync(code, inputMode, operatorId, 1, cancellationToken);

        public async Task<ConfirmEntryResponse> ConfirmAsync(
            string code,
            string inputMode,
            Guid operatorId,
            int entriesRequested,
            CancellationToken cancellationToken)
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            var ticket = await _context.Tickets.FromSqlInterpolated(
                    $"SELECT * FROM smart_pool.tickets WHERE qr_code = {code} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken);
            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

            if (ticket is null)
            {
                return await SaveResultAsync(null, inputMode, operatorId, utcNow, false, "TicketNotFound", transaction, cancellationToken);
            }

            await _context.Entry(ticket).Reference(item => item.TicketType).LoadAsync(cancellationToken);

            var maintenanceMessage = await GetMaintenanceDenialMessageAsync(cancellationToken);
            if (maintenanceMessage is not null)
            {
                return await SaveResultAsync(ticket, inputMode, operatorId, utcNow, false, "PoolMaintenance", transaction, cancellationToken, maintenanceMessage);
            }

            if (!IsAllowed(ticket, utcNow, out var reason, out var category))
            {
                return await SaveResultAsync(ticket, inputMode, operatorId, utcNow, false, reason, transaction, cancellationToken);
            }

            if (category == TicketCategoryEnum.VE_THANG
                && await HasAllowedEntryTodayAsync(ticket.Id, utcNow, cancellationToken))
            {
                return await SaveResultAsync(ticket, inputMode, operatorId, utcNow, false, "AlreadyEnteredToday", transaction, cancellationToken);
            }

            int toDeduct = 1;
            if (category == TicketCategoryEnum.VE_LUOT)
            {
                bool isMultiEntry = (ticket.TicketType.TotalEntries.HasValue && ticket.TicketType.TotalEntries.Value > 1)
                    || (ticket.TicketType.TotalEntries.HasValue && ticket.RemainingEntries.HasValue && ticket.RemainingEntries.Value > 1);

                if (isMultiEntry)
                {
                    int currentEntries = ticket.RemainingEntries ?? ticket.TicketType.TotalEntries.GetValueOrDefault(1);
                    int requested = Math.Max(1, entriesRequested);

                    if (currentEntries < requested)
                    {
                        string notEnoughMsg = $"Vé chỉ còn {currentEntries} lượt, không đủ để trừ {requested} lượt.";
                        return await SaveResultAsync(ticket, inputMode, operatorId, utcNow, false, "InsufficientEntriesForRequest", transaction, cancellationToken, notEnoughMsg);
                    }

                    toDeduct = requested;
                    int remaining = currentEntries - toDeduct;
                    ticket.RemainingEntries = remaining;
                    if (remaining <= 0)
                    {
                        ticket.Status = PoolAccessValues.Used;
                    }
                    else
                    {
                        ticket.QrCode = await GenerateUniqueTicketCodeAsync(cancellationToken);
                    }
                }
                else
                {
                    ticket.Status = PoolAccessValues.Used;
                }
                ticket.UpdatedAt = utcNow;
            }

            string successMsg = toDeduct > 1
                ? $"Vé hợp lệ. Đã xác nhận {toDeduct} lượt vào bể."
                : "Vé hợp lệ. Đã xác nhận lượt vào bể.";

            return await SaveResultAsync(ticket, inputMode, operatorId, utcNow, true, "Allowed", transaction, cancellationToken, successMsg, toDeduct);
        }

        public async Task<PagedResponse<GetEntryHistoryResponse>> GetHistoryAsync(GetEntryHistoryQuery query, CancellationToken cancellationToken)
        {
            var entryLogs = _context.EntryLogs.AsNoTracking().Where(item => item.ScanTime != null);
            if (query.Date is { } date)
            {
                entryLogs = ApplyLocalDate(entryLogs, date);
            }

            if (query.Status is not null)
            {
                entryLogs = entryLogs.Where(item => item.Status.ToLower() == query.Status.ToLower());
            }

            if (query.TicketId is { } ticketId)
            {
                entryLogs = entryLogs.Where(item => item.TicketId == ticketId);
            }

            var totalCount = await entryLogs.CountAsync(cancellationToken);
            var items = await entryLogs.OrderByDescending(item => item.ScanTime).ThenByDescending(item => item.Id)
                .Skip(checked((int)(((long)query.PageIndex - 1) * query.PageSize)))
                .Take(query.PageSize)
                .ToListAsync(cancellationToken);

            return new PagedResponse<GetEntryHistoryResponse>
            {
                Items = _mapper.Map<List<GetEntryHistoryResponse>>(items),
                TotalCount = totalCount,
                PageIndex = query.PageIndex,
                PageSize = query.PageSize
            };
        }

        public async Task<GetDailyEntrySummaryResponse> GetDailySummaryAsync(DateOnly date, CancellationToken cancellationToken)
        {
            var acceptedEntries = await ApplyLocalDate(_context.EntryLogs.AsNoTracking(), date)
                .CountAsync(item => item.Status.ToLower() == PoolAccessValues.Allowed.ToLower(), cancellationToken);
            return new GetDailyEntrySummaryResponse
            {
                Date = date,
                AcceptedEntries = acceptedEntries
            };
        }

        private async Task<bool> HasAllowedEntryTodayAsync(Guid ticketId, DateTime utcNow, CancellationToken cancellationToken)
        {
            var vietnamZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
            var vietnamDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utcNow, vietnamZone));
            var (startUtc, endUtc) = VietnamTimeBoundary.GetUtcDayBounds(vietnamDate);

            return await _context.EntryLogs.AnyAsync(
                item => item.TicketId == ticketId
                    && (item.Status == PoolAccessValues.Allowed
                        || item.Status.ToLower() == PoolAccessValues.Allowed.ToLower())
                    && item.ScanTime >= startUtc
                    && item.ScanTime < endUtc,
                cancellationToken);
        }

        private async Task<ConfirmEntryResponse> SaveResultAsync(
            Ticket? ticket,
            string inputMode,
            Guid operatorId,
            DateTime utcNow,
            bool allowed,
            string reason,
            IDbContextTransaction transaction,
            CancellationToken cancellationToken,
            string? customMessage = null,
            int logCount = 1)
        {
            var message = customMessage ?? GetMessage(reason);
            var logsToWrite = allowed ? Math.Max(1, logCount) : 1;
            for (int i = 0; i < logsToWrite; i++)
            {
                _context.EntryLogs.Add(new EntryLog
                {
                    Id = Guid.NewGuid(),
                    TicketId = ticket?.Id,
                    Status = allowed ? PoolAccessValues.Allowed : PoolAccessValues.Denied,
                    Message = reason,
                    ScanTime = utcNow,
                    OperatorId = operatorId,
                    InputMode = inputMode
                });
            }
            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            var usedAt = allowed ? utcNow : (ticket?.Status?.ToLower() == PoolAccessValues.Used.ToLower() ? ticket.UpdatedAt : null);

            return new ConfirmEntryResponse
            {
                Allowed = allowed,
                Reason = reason,
                Message = message,
                Ticket = ticket is null ? null : ToTicket(ticket, usedAt),
                ScanTime = utcNow,
                InputMode = inputMode
            };
        }

        private static bool IsAllowed(Ticket ticket, DateTime utcNow, out string reason, out TicketCategoryEnum category)
        {
            if (!TryGetCategory(ticket, out category))
            {
                reason = "UnsupportedCategory";
                return false;
            }

            if (!PoolAccessValues.IsActive(ticket.Status) || ticket.IsDeleted != false)
            {
                reason = "TicketInactive";
                return false;
            }

            if (ticket.TicketType.IsActive != true || ticket.TicketType.IsDeleted != false)
            {
                reason = "TicketTypeInactive";
                return false;
            }

            if (!VietnamTimeBoundary.HasStarted(ticket.IssueDate, utcNow))
            {
                reason = "IssueDateInFuture";
                return false;
            }

            if (category == TicketCategoryEnum.VE_THANG && ticket.ExpiryDate is null)
            {
                reason = "MonthlyExpiryMissing";
                return false;
            }

            if (!VietnamTimeBoundary.HasNotExpired(ticket.ExpiryDate, utcNow))
            {
                reason = "TicketExpired";
                return false;
            }

            if (category == TicketCategoryEnum.VE_LUOT && ticket.RemainingEntries.HasValue && ticket.RemainingEntries.Value <= 0)
            {
                reason = "InsufficientEntries";
                return false;
            }

            reason = "Allowed";
            return true;
        }

        private static bool TryGetCategory(Ticket ticket, out TicketCategoryEnum category)
        {
            return Enum.TryParse(ticket.TicketType.TicketCategory, false, out category)
                && Enum.IsDefined(typeof(TicketCategoryEnum), category)
                && ticket.TicketType.TicketCategory == category.ToString();
        }

        private async Task<string?> GetMaintenanceDenialMessageAsync(CancellationToken cancellationToken)
        {
            var config = await _context.PoolOperationalConfigs
                .AsNoTracking()
                .FirstOrDefaultAsync(cancellationToken);

            if (config is null || !PoolMaintenanceGuard.IsMaintenance(config.OperationalStatus))
                return null;

            var reason = PoolMaintenanceGuard.NormalizeReason(config.StatusReason);
            return $"Bể bơi đang tạm đóng cửa ({reason}). Tạm ngưng nhận khách vào bể.";
        }

        private static LookupTicketResponse CreateLookupResponse(bool found, bool isValid, string reason, Ticket? ticket, DateTime? usedAt = null, string? customMessage = null)
        {
            return new LookupTicketResponse
            {
                Found = found,
                IsValid = isValid,
                Reason = reason,
                Message = customMessage ?? GetLookupMessage(reason),
                Ticket = ticket is null ? null : ToTicket(ticket, usedAt)
            };
        }

        private static TicketSummaryResponse ToTicket(Ticket ticket, DateTime? usedAt = null)
        {
            var hasCategory = TryGetCategory(ticket, out var category);
            return new TicketSummaryResponse
            {
                Id = ticket.Id,
                TicketTypeName = ticket.TicketType.Name,
                Category = hasCategory ? category : null,
                ExpiryDate = ticket.ExpiryDate,
                Status = ticket.Status,
                RemainingEntries = ticket.RemainingEntries,
                UsedAt = usedAt
            };
        }

        private static string GetMessage(string reason)
        {
            return reason switch
            {
                "Allowed" => "Vé hợp lệ. Đã xác nhận lượt vào bể.",
                "TicketNotFound" => "Không tìm thấy vé.",
                "TicketInactive" => "Vé không còn hiệu lực.",
                "TicketTypeInactive" => "Loại vé hiện không hoạt động.",
                "IssueDateInFuture" => "Vé chưa đến ngày sử dụng.",
                "MonthlyExpiryMissing" => "Vé tháng thiếu ngày hết hạn.",
                "TicketExpired" => "Vé đã hết hạn.",
                "InsufficientEntries" => "Vé lượt không còn lượt vào bể.",
                "InsufficientEntriesForRequest" => "Số lượt còn lại của vé không đủ cho yêu cầu vào bể.",
                "DuplicateScan" => "Vé vừa được quét. Vui lòng không quét lại ngay.",
                "AlreadyEnteredToday" => "Vé tháng đã được xác nhận vào bể hôm nay.",
                "PoolMaintenance" => "Bể bơi đang tạm đóng cửa để bảo trì. Tạm ngưng nhận khách vào bể.",
                "UnsupportedCategory" => "Phân loại vé không được hỗ trợ.",
                _ => "Không thể xác nhận lượt vào bể."
            };
        }

        private static string GetLookupMessage(string reason)
        {
            return reason == "Allowed"
                ? "Vé hợp lệ để vào bể. Việc tra cứu không xác nhận lượt vào."
                : GetMessage(reason);
        }

        private static IQueryable<EntryLog> ApplyLocalDate(IQueryable<EntryLog> query, DateOnly date)
        {
            var (startUtc, endUtc) = VietnamTimeBoundary.GetUtcDayBounds(date);
            return query.Where(item => item.ScanTime >= startUtc && item.ScanTime < endUtc);
        }
    
        private async Task<string> GenerateUniqueTicketCodeAsync(CancellationToken cancellationToken)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                var code = TicketCodeGenerator.Generate();
                var exists = await _context.Tickets.AnyAsync(t => t.QrCode == code, cancellationToken);
                if (!exists)
                    return code;
            }
            throw new InvalidOperationException("Không thể sinh mã vé duy nhất sau 10 lần thử. Vui lòng thử lại.");
        }
}
}
