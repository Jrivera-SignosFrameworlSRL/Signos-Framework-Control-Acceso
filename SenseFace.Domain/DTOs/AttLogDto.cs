namespace SenseFace.Domain.DTOs;

public record AttLogDto(
    long Id,
    string ZkUserId,
    string? EmployeeName,
    DateTime PunchTime,
    string VerifyMode,
    string InOutStatus,
    string? DeviceName,
    DateTime ReceivedAt);
