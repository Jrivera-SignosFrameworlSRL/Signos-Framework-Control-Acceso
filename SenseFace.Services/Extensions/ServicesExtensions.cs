using Microsoft.Extensions.DependencyInjection;
using SenseFace.Domain.Interfaces;
using SenseFace.Services.Enrollment;

namespace SenseFace.Services.Extensions;

public static class ServicesExtensions
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        services.AddScoped<IAttendanceService, AttendanceService>();
        services.AddScoped<EnrollmentService>();
        services.AddHostedService<EnrollmentMonitor>();
        return services;
    }
}
