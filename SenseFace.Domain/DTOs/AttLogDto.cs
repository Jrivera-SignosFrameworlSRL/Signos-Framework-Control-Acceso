namespace SenseFace.Domain.DTOs;

public record AttLogDto(
    long Id,
    string ZkUserId,
    string? EmployeeName,
    DateTime PunchTime,
    string VerifyMode,
    string? DeviceName,
    DateTime ReceivedAt);
