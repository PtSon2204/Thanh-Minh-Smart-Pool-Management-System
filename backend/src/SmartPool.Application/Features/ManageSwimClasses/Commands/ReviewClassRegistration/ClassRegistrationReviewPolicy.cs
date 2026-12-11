namespace SmartPool.Application.Features.ManageSwimClasses.Commands.ReviewClassRegistration;

public static class ClassRegistrationReviewPolicy
{
    public static void EnsurePending(string status, DateTime updatedAt,
        DateTimeOffset expectedUpdatedAt)
    {
        if (updatedAt != expectedUpdatedAt.UtcDateTime)
            throw new SwimClassStateConflictException(
                "Đăng ký đã được cập nhật. Vui lòng tải lại trước khi duyệt.");
        if (status != "PendingApproval")
            throw new SwimClassStateConflictException("Chỉ có thể duyệt yêu cầu đang chờ.");
    }

    public static void EnsureCanAccept(string classStatus, DateTime? firstSessionStartsAt,
        DateTime now, int confirmedCount, int capacity)
    {
        if (classStatus is not ("Registering" or "Active"))
            throw new SwimClassStateConflictException("Lớp đã ngừng nhận học viên.");
        if (firstSessionStartsAt is null)
            throw new SwimClassStateConflictException("Lớp không còn buổi học sắp tới.");
        if (now >= firstSessionStartsAt.Value)
            throw new SwimClassStateConflictException(
                "Buổi học đầu tiên đã bắt đầu, không thể chấp nhận thêm học viên. Bạn vẫn có thể từ chối yêu cầu đang chờ.");
        if (confirmedCount >= capacity)
            throw new SwimClassStateConflictException("Lớp đã hết chỗ; yêu cầu vẫn đang chờ duyệt.");
    }
}
