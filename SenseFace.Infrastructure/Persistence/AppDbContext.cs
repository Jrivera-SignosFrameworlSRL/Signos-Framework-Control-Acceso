using Microsoft.EntityFrameworkCore;
using SenseFace.Domain.Entities;

namespace SenseFace.Infrastructure.Persistence;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<Device>             Devices             => Set<Device>();
    public DbSet<Employee>           Employees           => Set<Employee>();
    public DbSet<Biometric>          Biometrics          => Set<Biometric>();
    public DbSet<AttendanceLog>      AttendanceLogs      => Set<AttendanceLog>();
    public DbSet<EnrollmentRequest>  EnrollmentRequests  => Set<EnrollmentRequest>();
    public DbSet<DeviceCommandQueue> DeviceCommandQueue  => Set<DeviceCommandQueue>();
    public DbSet<EmployeeDevice>     EmployeeDevices     => Set<EmployeeDevice>();

    protected override void OnModelCreating(ModelBuilder mb)
    {
        mb.Entity<Device>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.IpAddress).IsUnique();
            e.HasIndex(x => x.SerialNumber).IsUnique();
            e.Property(x => x.Name).HasMaxLength(100);
            e.Property(x => x.IpAddress).HasMaxLength(45);
            e.Property(x => x.SerialNumber).HasMaxLength(50);
        });

        mb.Entity<Employee>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.ZkUserId).IsUnique();
            e.Property(x => x.ZkUserId).HasMaxLength(20);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Department).HasMaxLength(80);
        });

        mb.Entity<Biometric>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Employee)
             .WithMany(x => x.Biometrics)
             .HasForeignKey(x => x.EmployeeId)
             .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.TemplateBase64).HasColumnType("nvarchar(max)");
        });

        mb.Entity<AttendanceLog>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Employee)
             .WithMany(x => x.AttendanceLogs)
             .HasForeignKey(x => x.EmployeeId)
             .OnDelete(DeleteBehavior.SetNull);
            e.HasOne(x => x.Device)
             .WithMany(x => x.AttendanceLogs)
             .HasForeignKey(x => x.DeviceId)
             .OnDelete(DeleteBehavior.SetNull);
            e.Property(x => x.ZkUserId).HasMaxLength(20);
            e.HasIndex(x => x.PunchTime);
        });

        mb.Entity<EnrollmentRequest>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Employee)
             .WithMany()
             .HasForeignKey(x => x.EmployeeId)
             .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.EmployeeName).HasMaxLength(120);
            e.Property(x => x.DeviceSerial).HasMaxLength(50);
            e.Property(x => x.Notes).HasMaxLength(500);
        });

        mb.Entity<DeviceCommandQueue>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.DeviceSerial, x.Status });
            e.Property(x => x.DeviceSerial).HasMaxLength(50);
            e.Property(x => x.CommandType).HasMaxLength(50);
            // Payload puede contener template Base64 grande
            e.Property(x => x.Payload).HasColumnType("nvarchar(max)");
        });

        mb.Entity<EmployeeDevice>(e =>
        {
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.EmployeeId, x.DeviceId }).IsUnique();
            e.HasOne(x => x.Employee)
             .WithMany(x => x.Devices)
             .HasForeignKey(x => x.EmployeeId)
             .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Device)
             .WithMany(x => x.Employees)
             .HasForeignKey(x => x.DeviceId)
             .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.LinkSource).HasMaxLength(20);
        });
    }
}
