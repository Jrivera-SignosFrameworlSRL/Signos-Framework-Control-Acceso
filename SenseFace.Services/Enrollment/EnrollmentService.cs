using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SenseFace.Domain.Entities;
using SenseFace.Domain.Interfaces;
using SenseFace.Infrastructure.Persistence;

namespace SenseFace.Services.Enrollment;

/// <summary>
/// Orquesta el enrolamiento remoto vía protocolo ADMS (event-driven).
///
/// FLUJO (polling, el SenseFace 2A no implementa el callback de ENROLL_FP):
///   1. CreateRequestAsync  → crea EnrollmentRequest (Pending)
///   2. EnrollmentMonitor   → encola DATA USER + DATA QUERY FINGERTMP, repite el QUERY cada 20s
///   3. Usuario presiona el dedo en el lector — el dispositivo guarda el template
///   4. Próximo DATA QUERY trae la huella nueva → PersistFingerprintsAsync hace upsert
///   5. EnrollmentMonitor detecta count(Biometrics) > snapshot → Completed → replica
///   6. Si pasan 60s sin nueva huella → Failed
///
/// NO usa zkemkeeper.dll — el SenseFace 2A se comunica exclusivamente vía ADMS HTTP.
/// </summary>
public sealed class EnrollmentService(
    AppDbContext db,
    IEnrollmentNotifier notifier,
    ILogger<EnrollmentService> logger)
{

    // ── API pública ───────────────────────────────────────────────────────────

    public async Task<EnrollmentRequest> CreateRequestAsync(
        int employeeId, string deviceSerial, CancellationToken ct = default)
    {
        var emp = await db.Employees.FindAsync([employeeId], ct)
            ?? throw new KeyNotFoundException($"Empleado {employeeId} no encontrado.");

        // Cancelar enrolamientos previos activos para el mismo empleado/dispositivo
        await db.EnrollmentRequests
            .Where(r => r.EmployeeId   == employeeId
                     && r.DeviceSerial == deviceSerial
                     && r.Status != EnrollmentStatus.Completed
                     && r.Status != EnrollmentStatus.Cancelled
                     && r.Status != EnrollmentStatus.Failed)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, EnrollmentStatus.Cancelled)
                .SetProperty(r => r.Notes,  "Cancelado por nueva solicitud."), ct);

        var request = new EnrollmentRequest
        {
            EmployeeId   = employeeId,
            EmployeeName = emp.Name,
            DeviceSerial = deviceSerial,
            Status       = EnrollmentStatus.Pending,
            Notes        = "Solicitud creada. Esperando conexión del dispositivo..."
        };
        db.EnrollmentRequests.Add(request);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Enrolamiento solicitado: PIN={ZkId} Nombre={Name} SN={SN}",
            emp.ZkUserId, emp.Name, deviceSerial);

        return request;
    }

    public async Task<EnrollmentRequest?> GetStatusAsync(int requestId, CancellationToken ct = default) =>
        await db.EnrollmentRequests
            .Include(r => r.Employee)
            .FirstOrDefaultAsync(r => r.Id == requestId, ct);

    public async Task CancelAsync(int requestId, CancellationToken ct = default)
    {
        var req = await db.EnrollmentRequests.FindAsync([requestId], ct);
        if (req is null) return;
        req.Status = EnrollmentStatus.Cancelled;
        req.Notes  = "Cancelado por el usuario.";
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Enrolamiento {Id} cancelado.", requestId);
    }

    /// <summary>
    /// Elimina al empleado completo: encola DATA DELETE userinfo en todos los dispositivos
    /// activos y borra el registro del empleado de la BD. Las Biometrics y EnrollmentRequests
    /// se borran por cascade (definido en AppDbContext). Los AttendanceLogs persisten con
    /// EmployeeId=null para no perder el historial de marcaciones.
    /// </summary>
    public async Task DeleteUserAsync(int employeeId, CancellationToken ct = default)
    {
        var emp = await db.Employees.FindAsync([employeeId], ct)
            ?? throw new KeyNotFoundException($"Empleado {employeeId} no encontrado.");

        var zkUserId = emp.ZkUserId;
        var empName  = emp.Name;

        // 1) Encolar DATA DELETE userinfo en todos los dispositivos activos.
        //    Borra perfil + huellas del usuario en el equipo de una sola pasada.
        var devices = await db.Devices.Where(d => d.IsActive).ToListAsync(ct);
        foreach (var device in devices)
        {
            var id = await NextCommandIdAsync(ct);
            db.DeviceCommandQueue.Add(MakeCommand(id, device.SerialNumber, "DATA DELETE",
                $"C:{id}:DATA DELETE userinfo PIN={zkUserId}\t"));
        }
        await db.SaveChangesAsync(ct);

        // 2) Borrar el empleado de la BD.
        //    Cascade: Biometrics y EnrollmentRequests se eliminan automáticamente.
        //    AttendanceLogs quedan con EmployeeId=null (DeleteBehavior.SetNull).
        db.Employees.Remove(emp);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Empleado eliminado: PIN={ZkId} Nombre={Name} (DATA DELETE userinfo encolado en {Count} equipo(s))",
            zkUserId, empName, devices.Count);
    }

    // ── Comandos ADMS internos ────────────────────────────────────────────────

    /// <summary>
    /// Encola los comandos iniciales: DATA USER (registra perfil) + ENROLL_FP (activa la
    /// pantalla de captura en el equipo) + DATA QUERY FINGERTMP (primer polling). El monitor
    /// seguirá lanzando DATA QUERY cada 20s hasta que llegue una huella nueva o timeout 60s.
    /// </summary>
    internal async Task EnqueueInitialCommandsAsync(EnrollmentRequest req, CancellationToken ct)
    {
        var emp = req.Employee ?? await db.Employees.FindAsync([req.EmployeeId], ct)!;
        var nextFid = await GetNextFingerIndexAsync(emp!.Id, ct);

        // 1) DATA USER — registra/actualiza el perfil del empleado en el equipo
        var idUser = await NextCommandIdAsync(ct);
        db.DeviceCommandQueue.Add(MakeCommand(idUser, req.DeviceSerial, "DATA USER",
            $"C:{idUser}:DATA USER PIN={emp.ZkUserId}\t" +
            $"Name={emp.Name}\tPassword=\tCard=\tRole={emp.Privilege}\tStartTime=0\tEndTime=0\t"));
        await db.SaveChangesAsync(ct);

        // 2) ENROLL_FP — activa la pantalla de captura de huella en el equipo (con offset
        //    de 2s para que llegue después de DATA USER y el perfil ya esté creado)
        var idEnroll = await NextCommandIdAsync(ct);
        db.DeviceCommandQueue.Add(MakeCommand(idEnroll, req.DeviceSerial, "ENROLL_FP",
            $"C:{idEnroll}:ENROLL_FP PIN={emp.ZkUserId}\tFID={nextFid}\tDuress=0\t",
            offsetSeconds: 2));
        await db.SaveChangesAsync(ct);

        // 3) Primer DATA QUERY FINGERTMP — el monitor lo reintentará cada 20s
        await EnqueueFingerprintQueryAsync(req.DeviceSerial, emp.ZkUserId, nextFid, ct);

        req.Status = EnrollmentStatus.CommandSent;
        req.Notes  = $"Coloca el dedo en el lector. Agregando huella FID={nextFid} (60s para completar).";

        await db.SaveChangesAsync(ct);

        logger.LogInformation("Enrolamiento iniciado: PIN={ZkId} FID={FID} (DATA USER + ENROLL_FP + polling 20s)",
            emp.ZkUserId, nextFid);

        await notifier.NotifyStatusAsync(req.Id, req.Status.ToString(), req.Notes!, ct);
    }

    /// <summary>
    /// Encola un DATA QUERY FINGERTMP PIN={zkId}\tFID={fid} (TAB literal entre PIN y FID).
    /// Usado tanto en el comando inicial como en cada reintento del monitor.
    /// </summary>
    internal async Task EnqueueFingerprintQueryAsync(
        string deviceSerial, string zkUserId, int fid, CancellationToken ct)
    {
        var id = await NextCommandIdAsync(ct);
        db.DeviceCommandQueue.Add(MakeCommand(id, deviceSerial, "DATA QUERY",
            $"C:{id}:DATA QUERY FINGERTMP PIN={zkUserId}\tFID={fid}"));
        await db.SaveChangesAsync(ct);

        logger.LogInformation("DATA QUERY FINGERTMP encolado: PIN={ZkId} FID={FID} SN={SN} CmdId={Id}",
            zkUserId, fid, deviceSerial, id);
    }

    /// <summary>
    /// FID esperado para el siguiente enrolamiento del empleado:
    /// max(FingerIndex) + 1, o 0 si no tiene huellas.
    /// </summary>
    public async Task<int> GetNextFingerIndexAsync(int employeeId, CancellationToken ct = default)
    {
        var max = await db.Biometrics
            .Where(b => b.EmployeeId == employeeId && b.Type == BiometricType.Fingerprint)
            .Select(b => (int?)b.FingerIndex)
            .MaxAsync(ct);
        return max.HasValue ? max.Value + 1 : 0;
    }

    /// <summary>
    /// Procesa un template recibido y decide el siguiente paso de la state machine.
    /// Llamado por AdmsHttpServer cuando recibe POST de template biométrico.
    /// </summary>
   public async Task ProcessReceivedTemplateAsync(
        string deviceSerial, Biometric template, CancellationToken ct = default)
    {
        var req = await db.EnrollmentRequests
            .Include(r => r.Employee)
            .FirstOrDefaultAsync(r =>
                r.EmployeeId   == template.EmployeeId
             && r.DeviceSerial == deviceSerial
             && r.Status != EnrollmentStatus.Completed
             && r.Status != EnrollmentStatus.Cancelled
             && r.Status != EnrollmentStatus.Failed, ct);

        if (req is null) return; // template sin solicitud activa — solo se guarda en BD

        var zkUserId = req.Employee?.ZkUserId
            ?? (await db.Employees.FindAsync([req.EmployeeId], ct))?.ZkUserId
            ?? req.EmployeeId.ToString();

        if (template.Type == BiometricType.Fingerprint)
        {
            // Huella recibida directamente vía callback ENROLL_FP (dispositivos que lo soportan)
            req.Status     = EnrollmentStatus.Completed;
            req.EnrolledAt = DateTime.UtcNow;
            req.Notes      = "Enrolamiento completado. Huella registrada correctamente.";

            logger.LogInformation("PIN={ZkId}: huella recibida vía callback → COMPLETADO", zkUserId);
        }

        await db.SaveChangesAsync(ct);
        await notifier.NotifyStatusAsync(req.Id, req.Status.ToString(), req.Notes!, ct);
    }

    /// <summary>
    /// Replica todos los templates almacenados del empleado a los demás dispositivos activos.
    /// <summary>
    /// Replica los templates almacenados de N empleados a UN dispositivo destino.
    /// Orden: DATA USER (registra perfil) → DATA UPDATE fingertmp por cada huella.
    /// El DATA UPDATE se encola con offset de 2s para que el equipo procese DATA USER
    /// primero (sin el perfil, el equipo rechaza la huella).
    /// </summary>
    public async Task<int> ReplicateEmployeesToDeviceAsync(
        IEnumerable<int> employeeIds, string targetSerial, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetSerial))
            throw new ArgumentException("targetSerial es requerido.", nameof(targetSerial));

        var ids = employeeIds.Distinct().ToArray();
        if (ids.Length == 0) return 0;

        var employees = await db.Employees
            .Include(e => e.Biometrics)
            .Where(e => ids.Contains(e.Id))
            .ToListAsync(ct);

        var encolados = 0;
        foreach (var emp in employees)
        {
            try
            {
                // 1) DATA USER — registra perfil en el dispositivo destino
                var idUser = await NextCommandIdAsync(ct);
                db.DeviceCommandQueue.Add(MakeCommand(idUser, targetSerial, "DATA USER",
                    $"C:{idUser}:DATA USER PIN={emp.ZkUserId}\t" +
                    $"Name={emp.Name}\tPassword=\tCard=\tRole={emp.Privilege}\tStartTime=0\tEndTime=0\t"));
                await db.SaveChangesAsync(ct);

                // 2) DATA UPDATE fingertmp — una por cada huella, con offset 2s para que
                //    DATA USER ya esté procesado en el equipo y el perfil exista.
                //    Formato simple que entiende el SenseFace 2A:
                //      DATA UPDATE fingertmp\tPIN=\tFID=\tSize=\tValid=1\tTMP=
                var huellas = emp.Biometrics.Where(b => b.Type == BiometricType.Fingerprint).ToList();
                foreach (var bio in huellas)
                {
                    var size  = bio.TemplateSize > 0 ? bio.TemplateSize : bio.TemplateBase64.Length;
                    var idFp  = await NextCommandIdAsync(ct);
                    db.DeviceCommandQueue.Add(MakeCommand(idFp, targetSerial, "DATA UPDATE",
                        $"C:{idFp}:DATA UPDATE fingertmp\t" +
                        $"PIN={emp.ZkUserId}\tFID={bio.FingerIndex}\tSize={size}\t" +
                        $"Valid=1\tTMP={bio.TemplateBase64}\t",
                        offsetSeconds: 2));
                    await db.SaveChangesAsync(ct);
                }

                // Registrar vínculo empleado ↔ dispositivo destino
                await UpsertEmployeeDeviceAsync(emp.Id, targetSerial, "Share", ct);

                encolados++;
                logger.LogInformation("Replicación encolada: PIN={ZkId} → SN={SN} (DATA USER + {Count} huella(s))",
                    emp.ZkUserId, targetSerial, huellas.Count);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error replicando empleado {EmpId} a SN={SN}", emp.Id, targetSerial);
            }
        }

        return encolados;
    }

    // ── Vínculos Empleado ↔ Dispositivo ─────────────────────────────────────

    /// <summary>
    /// Registra el vínculo "este empleado vive en este dispositivo".
    /// Si ya existe el par (employeeId, deviceId), no hace nada (idempotente).
    /// </summary>
    internal async Task UpsertEmployeeDeviceAsync(
        int employeeId, string deviceSerial, string source, CancellationToken ct)
    {
        var device = await db.Devices.FirstOrDefaultAsync(d => d.SerialNumber == deviceSerial, ct);
        if (device is null) return;

        var exists = await db.EmployeeDevices
            .AnyAsync(ed => ed.EmployeeId == employeeId && ed.DeviceId == device.Id, ct);
        if (!exists)
        {
            db.EmployeeDevices.Add(new EmployeeDevice
            {
                EmployeeId = employeeId,
                DeviceId   = device.Id,
                LinkSource = source
            });
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// Desvincula al empleado de UN solo dispositivo:
    /// encola DATA DELETE userinfo solo en ese equipo y elimina la fila de EmployeeDevices.
    /// No toca Biometrics ni otros dispositivos.
    /// </summary>
    public async Task RemoveFromDeviceAsync(int employeeId, int deviceId, CancellationToken ct = default)
    {
        var emp = await db.Employees.FindAsync([employeeId], ct)
            ?? throw new KeyNotFoundException($"Empleado {employeeId} no encontrado.");

        var device = await db.Devices.FindAsync([deviceId], ct)
            ?? throw new KeyNotFoundException($"Dispositivo {deviceId} no encontrado.");

        // 1) Encolar DATA DELETE userinfo solo en ese equipo
        var cmdId = await NextCommandIdAsync(ct);
        db.DeviceCommandQueue.Add(MakeCommand(cmdId, device.SerialNumber, "DATA DELETE",
            $"C:{cmdId}:DATA DELETE userinfo PIN={emp.ZkUserId}\t"));

        // 2) Eliminar el vínculo
        await db.EmployeeDevices
            .Where(ed => ed.EmployeeId == employeeId && ed.DeviceId == deviceId)
            .ExecuteDeleteAsync(ct);

        await db.SaveChangesAsync(ct);

        logger.LogInformation(
            "RemoveFromDevice: PIN={ZkId} eliminado del equipo SN={SN} (DATA DELETE userinfo encolado)",
            emp.ZkUserId, device.SerialNumber);
    }

    // ── Helpers internos ─────────────────────────────────────────────────────

    private async Task<int> NextCommandIdAsync(CancellationToken ct) =>
        await db.DeviceCommandQueue.AnyAsync(ct)
            ? await db.DeviceCommandQueue.MaxAsync(c => c.CommandId, ct) + 1
            : 1;

    private static DeviceCommandQueue MakeCommand(
        int id, string serial, string type, string payload, int offsetSeconds = 0) =>
        new()
        {
            CommandId    = id,
            DeviceSerial = serial,
            CommandType  = type,
            Payload      = payload,
            Status       = CommandStatus.Pending,
            CreatedAt    = DateTime.UtcNow.AddSeconds(offsetSeconds)
        };
}
