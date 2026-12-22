using AutoMapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SmartPool.Application.Common.Helpers;
using SmartPool.Application.Common.Models;
using SmartPool.Application.Common.Time;
using SmartPool.Application.Features.AccessControlPool.Commands.ConfirmEntry;
using SmartPool.Application.Features.AccessControlPool.Commands.UpdatePoolOperationalConfig;
using SmartPool.Application.Features.AccessControlPool.Contracts;
using SmartPool.Application.Features.AccessControlPool.Queries.GetDailyEntrySummary;
using SmartPool.Application.Features.AccessControlPool.Queries.GetEntryHistory;
using SmartPool.Application.Features.AccessControlPool.Queries.GetPoolLiveStatus;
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
                .Where(item => item.QrCode == code)
                .OrderBy(item => item.IsDeleted != true && item.Status != null && item.Status.ToLower() == "active" ? 0 : 1)
                .ThenByDescending(item => item.CreatedAt)
                .ThenByDescending(item => item.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (ticket is null)
            {
                return CreateLookupResponse(false, false, "TicketNotFound", null, utcNow);
            }

            var allowed = IsAllowed(ticket, utcNow, out var reason, out var category);
            if (allowed
                && category == TicketCategoryEnum.VE_THANG
                && await HasAllowedEntryTodayAsync(ticket.Id, utcNow, cancellationToken))
            {
                reason = "AlreadyEnteredToday";
                allowed = false;
            }

            DateTime? usedAt = null;
            if (PoolAccessValues.IsUsed(ticket.Status)
                || category == TicketCategoryEnum.VE_THANG
                || category == TicketCategoryEnum.VE_LUOT)
            {
                usedAt = await GetLastUsedAtAsync(ticket, cancellationToken);
            }

            return CreateLookupResponse(true, allowed, reason, ticket, utcNow, usedAt);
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
                    $"""
                     SELECT * FROM smart_pool.tickets
                     WHERE qr_code = {code}
                     ORDER BY CASE WHEN COALESCE(is_deleted, false) = false AND lower(status) = 'active' THEN 0 ELSE 1 END,
                              created_at DESC,
                              id DESC
                     LIMIT 1
                     FOR UPDATE
                     """)
                .SingleOrDefaultAsync(cancellationToken);
            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

            if (ticket is null)
            {
                return await SaveResultAsync(null, inputMode, operatorId, utcNow, false, "TicketNotFound", transaction, cancellationToken);
            }

            await _context.Entry(ticket).Reference(item => item.TicketType).LoadAsync(cancellationToken);

            if (!IsAllowed(ticket, utcNow, out var reason, out var category))
            {
                return await SaveResultAsync(ticket, inputMode, operatorId, utcNow, false, reason, transaction, cancellationToken);
            }

            if (category == TicketCategoryEnum.VE_THANG
                && await HasAllowedEntryTodayAsync(ticket.Id, utcNow, cancellationToken))
            {
                return await SaveResultAsync(ticket, inputMode, operatorId, utcNow, false, "AlreadyEnteredToday", transaction, cancellationToken);
            }

            // Share the authoritative configuration row until this admission commits.
            // A concurrent maintenance UPDATE either completes before this read or waits for this transaction.
            var operationalConfig = await _context.PoolOperationalConfigs
                .FromSqlRaw("""SELECT * FROM smart_pool."PoolOperationalConfigs" LIMIT 1 FOR SHARE""")
                .AsNoTracking().FirstOrDefaultAsync(cancellationToken);
            if (operationalConfig?.OperationalStatus == "Maintenance")
            {
                return await SaveResultAsync(ticket, inputMode, operatorId, utcNow, false,
                    "PoolMaintenance", transaction, cancellationToken);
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
                    ticket.RemainingEntries = 0;
                    ticket.Status = PoolAccessValues.Used;
                }
                ticket.UpdatedAt = utcNow;
            }
            else if (category == TicketCategoryEnum.VE_THANG)
            {
                // Rotate monthly code after each accepted entry to invalidate leaked/screenshotted codes.
                ticket.QrCode = await GenerateUniqueTicketCodeAsync(cancellationToken);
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

        private async Task<DateTime?> GetLastUsedAtAsync(Ticket ticket, CancellationToken cancellationToken)
        {
            var usedAt = await _context.EntryLogs.AsNoTracking()
                .Where(item => item.TicketId == ticket.Id
                    && item.ScanTime != null
                    && (item.Status == PoolAccessValues.Allowed || item.Status.ToLower() == PoolAccessValues.Allowed.ToLower()))
                .OrderByDescending(item => item.ScanTime)
                .Select(item => item.ScanTime)
                .FirstOrDefaultAsync(cancellationToken);

            return usedAt ?? (PoolAccessValues.IsUsed(ticket.Status) ? ticket.UpdatedAt : null);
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

            DateTime? usedAt = allowed
                ? utcNow
                : ticket is not null && (reason is "AlreadyEnteredToday" or "TicketInactive" or "TicketExpired" || PoolAccessValues.IsUsed(ticket.Status))
                    ? await GetLastUsedAtAsync(ticket, cancellationToken)
                    : null;

            return new ConfirmEntryResponse
            {
                Allowed = allowed,
                Reason = reason,
                Message = message,
                Ticket = ticket is null ? null : ToTicket(ticket, utcNow, usedAt),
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

            if (!VietnamTimeBoundary.HasNotExpired(ticket.ExpiryDate, utcNow))
            {
                reason = "TicketExpired";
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

        private static LookupTicketResponse CreateLookupResponse(bool found, bool isValid, string reason, Ticket? ticket, DateTime utcNow, DateTime? usedAt = null)
        {
            return new LookupTicketResponse
            {
                Found = found,
                IsValid = isValid,
                Reason = reason,
                Message = GetLookupMessage(reason),
                Ticket = ticket is null ? null : ToTicket(ticket, utcNow, usedAt)
            };
        }

        private static TicketSummaryResponse ToTicket(Ticket ticket, DateTime utcNow, DateTime? usedAt = null)
        {
            var hasCategory = TryGetCategory(ticket, out var category);
            var isExpired = !PoolAccessValues.IsUsed(ticket.Status)
                && (PoolAccessValues.IsExpired(ticket.Status) || !VietnamTimeBoundary.HasNotExpired(ticket.ExpiryDate, utcNow));
            var effectiveStatus = isExpired && PoolAccessValues.IsActive(ticket.Status)
                ? PoolAccessValues.Expired
                : ticket.Status;

            return new TicketSummaryResponse
            {
                Id = ticket.Id,
                TicketTypeName = ticket.TicketType.Name,
                Category = hasCategory ? category : null,
                ExpiryDate = ticket.ExpiryDate,
                Status = effectiveStatus,
                RemainingEntries = hasCategory && category == TicketCategoryEnum.VE_THANG ? null : ticket.RemainingEntries,
                UsedAt = usedAt,
                IsExpired = isExpired
            };
        }

        private static string GetMessage(string reason)
        {
            return reason switch
            {
                "PoolMaintenance" => "Bể bơi đang bảo trì. Tạm dừng xác nhận lượt vào bể; vé chưa bị trừ lượt.",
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
                var exists = await _context.Tickets.AnyAsync(
                    t => t.QrCode == code && t.IsDeleted != true && t.Status != null && t.Status.ToLower() == "active",
                    cancellationToken);
                if (!exists)
                    return code;
            }
            throw new InvalidOperationException("Không thể sinh mã vé duy nhất sau 10 lần thử. Vui lòng thử lại.");
        }

        private static readonly Guid DefaultPoolConfigId = Guid.Parse("00000000-0000-0000-0000-000000000001");

        public async Task<PoolLiveStatusResponse> GetLiveStatusAsync(CancellationToken cancellationToken)
        {
            var config = await GetOrCreatePoolConfigAsync(saveIfCreated: true, cancellationToken);

            var today = VietnamTimeBoundary.GetDate(_timeProvider);
            var currentTime = VietnamTimeBoundary.GetTime(_timeProvider);
            var (dayStartUtc, dayEndUtc) = VietnamTimeBoundary.GetUtcDayBounds(today);

            var counterTicketsToday = await _context.Orders.AsNoTracking()
                .Where(o => o.CreatedAt >= dayStartUtc && o.CreatedAt < dayEndUtc && o.EmployeeId != null && o.Status != "CANCELLED")
                .SelectMany(o => o.OrderDetails)
                .SumAsync(d => (int?)d.Quantity, cancellationToken) ?? 0;

            var onlineTicketsToday = await _context.Orders.AsNoTracking()
                .Where(o => o.CreatedAt >= dayStartUtc && o.CreatedAt < dayEndUtc && o.EmployeeId == null && o.UserId != null && o.Status != "CANCELLED")
                .SelectMany(o => o.OrderDetails)
                .SumAsync(d => (int?)d.Quantity, cancellationToken) ?? 0;

            var activeShiftBounds = GetActiveShiftBounds(config, today, currentTime);
            var currentSwimmers = activeShiftBounds is { } bounds
                ? await _context.EntryLogs.AsNoTracking()
                    .CountAsync(e => e.ScanTime >= bounds.StartUtc && e.ScanTime <= bounds.EndUtc && e.Status.ToLower() == "allowed", cancellationToken)
                : 0;

            var (effectiveStatus, currentShiftName) = ResolveShiftStatus(config, currentTime);

            var maxCap = config.MaxCapacity > 0 ? config.MaxCapacity : 100;
            var thresholdVal = (int)Math.Round((double)maxCap * config.WarningThresholdPercent / 100.0);
            var isCrowded = currentSwimmers >= thresholdVal;
            var occupancyRate = Math.Round((double)currentSwimmers * 100.0 / maxCap, 1);
            var canBookOnline = config.OperationalStatus != "Maintenance";

            return new PoolLiveStatusResponse(
                config.Id,
                config.PoolName,
                config.MaxCapacity,
                config.WarningThresholdPercent,
                config.MorningStartTime.ToString("HH:mm"),
                config.MorningEndTime.ToString("HH:mm"),
                config.AfternoonStartTime.ToString("HH:mm"),
                config.AfternoonEndTime.ToString("HH:mm"),
                config.OperationalStatus,
                effectiveStatus,
                config.StatusReason,
                config.IsAutoSuspended,
                config.UpdatedAt,
                config.UpdatedBy,
                counterTicketsToday,
                onlineTicketsToday,
                currentSwimmers,
                occupancyRate,
                isCrowded,
                canBookOnline,
                currentShiftName);
        }

        public async Task<PoolOperationalConfigActionResponse> UpdateOperationalConfigAsync(
            UpdatePoolOperationalConfigCommand command,
            CancellationToken cancellationToken)
        {
            var config = await GetOrCreatePoolConfigAsync(saveIfCreated: false, cancellationToken);

            if (command.MaxCapacity.HasValue && command.MaxCapacity > 0)
                config.MaxCapacity = command.MaxCapacity.Value;

            if (command.WarningThresholdPercent.HasValue && command.WarningThresholdPercent > 0 && command.WarningThresholdPercent <= 100)
                config.WarningThresholdPercent = command.WarningThresholdPercent.Value;

            if (TimeOnly.TryParse(command.MorningStartTime, out var morningStart))
                config.MorningStartTime = morningStart;

            if (TimeOnly.TryParse(command.MorningEndTime, out var morningEnd))
                config.MorningEndTime = morningEnd;

            if (TimeOnly.TryParse(command.AfternoonStartTime, out var afternoonStart))
                config.AfternoonStartTime = afternoonStart;

            if (TimeOnly.TryParse(command.AfternoonEndTime, out var afternoonEnd))
                config.AfternoonEndTime = afternoonEnd;

            config.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            config.UpdatedBy = command.AdminName;

            await _context.SaveChangesAsync(cancellationToken);

            return new PoolOperationalConfigActionResponse(
                "Cập nhật cấu hình vận hành bể bơi thành công.",
                config);
        }

        public async Task<PoolOperationalConfigActionResponse> ToggleMaintenanceAsync(
            string status,
            string? reason,
            string adminName,
            CancellationToken cancellationToken)
        {
            var config = await GetOrCreatePoolConfigAsync(saveIfCreated: false, cancellationToken);

            var targetStatus = status?.Trim() == "Maintenance" ? "Maintenance" : "Operating";

            config.OperationalStatus = targetStatus;
            config.StatusReason = targetStatus == "Maintenance"
                ? (string.IsNullOrWhiteSpace(reason) ? "Bể bơi tạm dừng hoạt động để bảo trì thiết bị an toàn." : reason.Trim())
                : null;
            config.IsAutoSuspended = targetStatus == "Maintenance";
            config.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            config.UpdatedBy = adminName;

            await _context.SaveChangesAsync(cancellationToken);

            var message = targetStatus == "Maintenance"
                ? "Đã xác nhận tạm dừng hoạt động bể bơi để bảo trì."
                : "Đã mở lại hoạt động bình thường cho bể bơi.";

            return new PoolOperationalConfigActionResponse(message, config);
        }

        private async Task<PoolOperationalConfig> GetOrCreatePoolConfigAsync(
            bool saveIfCreated,
            CancellationToken cancellationToken)
        {
            var config = await _context.PoolOperationalConfigs.FirstOrDefaultAsync(cancellationToken);
            if (config is not null)
                return config;

            config = new PoolOperationalConfig
            {
                Id = DefaultPoolConfigId,
                PoolName = "Bể bơi Thành Minh",
                MaxCapacity = 100,
                WarningThresholdPercent = 80,
                MorningStartTime = new TimeOnly(6, 0),
                MorningEndTime = new TimeOnly(11, 30),
                AfternoonStartTime = new TimeOnly(13, 30),
                AfternoonEndTime = new TimeOnly(19, 30),
                OperationalStatus = "Operating",
                UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime
            };
            _context.PoolOperationalConfigs.Add(config);

            if (saveIfCreated)
                await _context.SaveChangesAsync(cancellationToken);

            return config;
        }

        public static (DateTime StartUtc, DateTime EndUtc)? GetActiveShiftBounds(
            PoolOperationalConfig config,
            DateOnly today,
            TimeOnly currentTime)
        {
            if (currentTime >= config.MorningStartTime && currentTime <= config.MorningEndTime)
                return VietnamTimeBoundary.GetUtcTimeRangeBounds(today, config.MorningStartTime, config.MorningEndTime);

            if (currentTime >= config.AfternoonStartTime && currentTime <= config.AfternoonEndTime)
                return VietnamTimeBoundary.GetUtcTimeRangeBounds(today, config.AfternoonStartTime, config.AfternoonEndTime);

            return null;
        }

        private static (string EffectiveStatus, string ShiftName) ResolveShiftStatus(
            PoolOperationalConfig config,
            TimeOnly currentTime)
        {
            if (config.OperationalStatus == "Maintenance")
                return ("Maintenance", "Bảo trì thiết bị");

            if (currentTime >= config.MorningStartTime && currentTime <= config.MorningEndTime)
                return ("Operating", "Ca sáng (06:00 - 11:30)");

            if (currentTime >= config.AfternoonStartTime && currentTime <= config.AfternoonEndTime)
                return ("Operating", "Ca chiều (13:30 - 19:30)");

            if (currentTime > config.MorningEndTime && currentTime < config.AfternoonStartTime)
                return ("BreakTime", "Nghỉ trưa (11:30 - 13:30)");

            return ("Closed", "Đóng cửa");
        }
}
}
