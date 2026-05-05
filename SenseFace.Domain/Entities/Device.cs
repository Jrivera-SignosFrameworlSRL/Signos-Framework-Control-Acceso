namespace SenseFace.Domain.Entities;

public class Device
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string IpAddress { get; set; } = string.Empty;

    // ZKTeco default SDK port is 4370
    public int Port { get; set; } = 4370;
    public string SerialNumber { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public bool IsEnrolmentMaster { get; set; } = false;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<AttendanceLog> AttendanceLogs { get; set; } = [];
    public ICollection<EmployeeDevice> Employees { get; set; } = [];
}
