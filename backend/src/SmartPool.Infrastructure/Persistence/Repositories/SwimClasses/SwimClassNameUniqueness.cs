using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartPool.Application.Features.ManageSwimClasses;

namespace SmartPool.Infrastructure.Persistence.Repositories.SwimClasses;

public sealed partial class SwimClassOperations
{
    private const string UniqueClassNameIndex = "ux_swim_classes_name_normalized";
    private const string DuplicateClassNameMessage = "Tên lớp đã tồn tại. Vui lòng chọn tên khác.";

    private async Task EnsureUniqueClassNameAsync(string name, Guid? excludingClassId,
        CancellationToken cancellationToken)
    {
        var normalizedName = name.Trim().ToLowerInvariant();
        if (await context.SwimClasses.AsNoTracking().AnyAsync(item =>
                (excludingClassId == null || item.Id != excludingClassId.Value) &&
                item.Name.Trim().ToLower() == normalizedName,
                cancellationToken))
            throw new SwimClassStateConflictException(DuplicateClassNameMessage);
    }

    private static bool IsDuplicateClassName(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: UniqueClassNameIndex
        };
}
