namespace SenseFace.Domain.Interfaces;

public interface IEnrollmentNotifier
{
    Task NotifyStatusAsync(int requestId, string status, string notes, CancellationToken ct = default);

    /// <summary>
    /// Notifica al cliente que los biométricos de un empleado fueron actualizados en BD
    /// (típicamente tras un DATA QUERY FINGERTMP procesado por el servidor ADMS).
    /// </summary>
    Task NotifyBiometricsUpdatedAsync(int employeeId, int biometricsCount, CancellationToken ct = default);
}
