namespace SenseFace.Domain.Entities;

public enum VerifyMode { Password = 0, Fingerprint = 1, Card = 3, Face = 15 }
public enum InOutStatus { CheckIn = 0, CheckOut = 1, BreakOut = 2, BreakIn = 3, OvertimeIn = 4, OvertimeOut = 5 }

public class AttendanceLog
{
    public long Id { get; set; }
    public int? EmployeeId { get; set; }
    public Employee? Employee { get; set; }
    public int? DeviceId { get; set; }
    public Device? Device { get; set; }

    // Raw ZkUserId from ATTLOG (device may punch unknown users)
    public string ZkUserId { get; set; } = string.Empty;
    public DateTime PunchTime { get; set; }
    public VerifyMode VerifyMode { get; set; }
    public InOutStatus InOutStatus { get; set; }
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
}
