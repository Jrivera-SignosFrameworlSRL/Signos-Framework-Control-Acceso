using SenseFace.Domain.Entities;

namespace SenseFace.Web.Models;

public class DashboardViewModel
{
    public int TotalDevices    { get; set; }
    public int ActiveDevices   { get; set; }
    public int TotalEmployees  { get; set; }
    public int AttendanceToday { get; set; }
    public DateTime? LastPunch { get; set; }
    public List<AttendanceLog> RecentLogs { get; set; } = [];
}
