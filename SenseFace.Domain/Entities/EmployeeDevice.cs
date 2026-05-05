namespace SenseFace.Domain.Entities;

public class EmployeeDevice
{
    public int Id { get; set; }
    public int EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;
    public int DeviceId { get; set; }
    public Device Device { get; set; } = null!;
    public DateTime LinkedAt { get; set; } = DateTime.UtcNow;
    public string LinkSource { get; set; } = "Enrollment"; // "Enrollment" | "Share"
}
