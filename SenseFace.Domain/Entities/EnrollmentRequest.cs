namespace SenseFace.Domain.Entities;

public enum EnrollmentStatus
{
    Pending           = 0,
    CommandSent       = 1,
    WaitingBiometrics = 2,
    Completed         = 3,
    Failed            = 4,
    Cancelled         = 5
}

public class EnrollmentRequest
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;
    public string EmployeeName { get; set; } = string.Empty;

    // Serial number del dispositivo donde se enrola físicamente
    public string DeviceSerial { get; set; } = string.Empty;
    public EnrollmentStatus Status { get; set; } = EnrollmentStatus.Pending;
    public DateTime RequestedAt { get; set; } = DateTime.UtcNow;
    public DateTime? EnrolledAt { get; set; }
    public string? Notes { get; set; }
}
