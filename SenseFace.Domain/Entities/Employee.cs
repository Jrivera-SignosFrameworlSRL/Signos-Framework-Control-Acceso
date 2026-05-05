namespace SenseFace.Domain.Entities;

public class Employee
{
    public int Id { get; set; }

    // ZKTeco internal user ID (PIN), stored as string to match SDK type
    public string ZkUserId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Department { get; set; }
    public int Privilege { get; set; } = 0; // 0=User, 14=Admin
    public string? Password { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<Biometric> Biometrics { get; set; } = [];
    public ICollection<AttendanceLog> AttendanceLogs { get; set; } = [];
    public ICollection<EmployeeDevice> Devices { get; set; } = [];
}
