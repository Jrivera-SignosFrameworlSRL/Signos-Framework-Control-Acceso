using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SenseFace.Domain.Entities;
using SenseFace.Domain.Interfaces;
using SenseFace.Infrastructure.Persistence;
using SenseFace.Services.Enrollment;

namespace SenseFace.AdmsServer;

/// <summary>
/// Servidor TCP raw que habla el protocolo ADMS de ZKTeco.
/// El SenseFace 2A abre una conexión TCP por cada request y la cierra al terminar.
/// NO usa HttpListener — el dispositivo envía HTTP/1.1 sobre TCP directamente.
/// </summary>
public sealed class AdmsHttpServer : IDisposable
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AdmsHttpServer> _logger;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public int Port { get; }
    public bool IsRunning { get; private set; }

    // Buffer que acumula líneas OPERLOG mientras hay un DATA QUERY activo, por SN
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<string>> _queryBuffer = new();

    public AdmsHttpServer(IServiceScopeFactory scopeFactory, ILogger<AdmsHttpServer> logger, int port = 8080)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        Port = port;
    }

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Any, Port);
        _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _listener.Start(backlog: 50);
        IsRunning = true;
        _logger.LogInformation("ADMS TcpListener iniciado en 0.0.0.0:{Port}", Port);
        Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public void Stop()
    {
        if (!IsRunning) return;
        _cts?.Cancel();
        _listener?.Stop();
        IsRunning = false;
        _logger.LogInformation("ADMS TcpListener detenido.");
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await _listener!.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error en accept loop ADMS — reintentando en 1s");
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            using var tcp = client;
            tcp.ReceiveTimeout = 10_000;
            tcp.SendTimeout    = 10_000;

            var stream   = tcp.GetStream();
            var clientIp = ((IPEndPoint)tcp.Client.RemoteEndPoint!).Address.ToString();

            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);

            var requestLine = await reader.ReadLineAsync(ct) ?? string.Empty;
            var parts = requestLine.Split(' ');
            if (parts.Length < 2) return;

            var method  = parts[0].ToUpperInvariant();
            var fullUrl = parts[1];

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string? headerLine;
            while (!string.IsNullOrEmpty(headerLine = await reader.ReadLineAsync(ct)))
            {
                var idx = headerLine.IndexOf(':');
                if (idx > 0)
                    headers[headerLine[..idx].Trim()] = headerLine[(idx + 1)..].Trim();
            }

            var qIdx    = fullUrl.IndexOf('?');
            var path    = qIdx >= 0 ? fullUrl[..qIdx] : fullUrl;
            var qs      = qIdx >= 0 ? fullUrl[(qIdx + 1)..] : string.Empty;
            var qp      = ParseQs(qs);
            var sn      = qp.GetValueOrDefault("SN",      string.Empty);
            var table   = qp.GetValueOrDefault("table",   string.Empty);
            var options = qp.GetValueOrDefault("options", string.Empty);

            var body = string.Empty;
            if (method == "POST"
                && headers.TryGetValue("Content-Length", out var clStr)
                && int.TryParse(clStr, out var cl) && cl > 0)
            {
                var buf  = new char[cl];
                var read = 0;
                while (read < cl)
                    read += await reader.ReadAsync(buf, read, cl - read);
                body = new string(buf, 0, read);
            }

            _logger.LogDebug("ADMS {M} {Path} SN={SN} table={T} body={Len}b",
                method, path, sn, table, body.Length);

            // Emitir log de request a la consola web
            var reqLabel  = method + " " + (string.IsNullOrEmpty(table) ? path.Split('/').Last().ToUpper() : table.ToUpper());
            var reqDetail = string.IsNullOrEmpty(body) ? qs : body;
            _ = EmitLogAsync("IN", sn, reqLabel, reqDetail, ct);

            var resp = new AdmsResponse(stream, async (respBody) =>
                _ = EmitLogAsync("OUT", sn, "RESP", respBody, ct));

            if (path.EndsWith("/cdata", StringComparison.OrdinalIgnoreCase))
            {
                if (method == "GET" && options == "all")
                    await HandleHandshakeAsync(resp, sn);
                else if (method == "POST")
                    await HandleCdataPostAsync(resp, sn, table, body, clientIp, ct);
                else
                    await resp.SendAsync("OK");
            }
            else if (path.EndsWith("/getrequest", StringComparison.OrdinalIgnoreCase))
            {
                await HandleGetRequestAsync(resp, sn, ct);
            }
            else if (path.EndsWith("/devicecmd", StringComparison.OrdinalIgnoreCase))
            {
                await HandleDeviceCmdAsync(resp, sn, body, ct);
            }
            else if (path.EndsWith("/registry", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation("Registry recibido de SN={SN} IP={IP}", sn, clientIp);
                await resp.SendAsync($"ID={sn}");
            }
            else
            {
                await resp.SendAsync("OK");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error procesando cliente ADMS");
        }
    }

    // ── Handshake ────────────────────────────────────────────────────────────

    private async Task HandleHandshakeAsync(AdmsResponse resp, string sn)
    {
        _logger.LogInformation("Handshake con dispositivo SN={SN}", sn);
        var body =
            $"GET OPTION FROM:{sn}\r\n"   +
            "ATTLOGStamp=None\r\n"         +
            "OPERLOGStamp=9999\r\n"        +
            "ATTPHOTOStamp=None\r\n"       +
            "ErrorDelay=30\r\n"            +
            "Delay=10\r\n"                 +
            "TransTimes=00:00;14:05\r\n"   +
            "TransInterval=1\r\n"          +
            "TransFlag=TransData AttLog OpLog EnrollUser\r\n" +
            "Realtime=1\r\n"               +
            "Encrypt=None\r\n";
        await resp.SendAsync(body);
    }

    // ── Command queue: /getrequest ────────────────────────────────────────────

    /// <summary>
    /// El dispositivo llama GET /iclock/getrequest cada ~10s para obtener comandos pendientes.
    /// Responde con el payload del primer comando Pending para este SN, o "OK" si no hay.
    /// </summary>
    private async Task HandleGetRequestAsync(AdmsResponse resp, string sn, CancellationToken ct)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var cmd = await db.DeviceCommandQueue
            .Where(c => c.DeviceSerial == sn
                     && c.Status == CommandStatus.Pending
                     && c.CreatedAt <= DateTime.UtcNow)
            .OrderBy(c => c.CommandId)
            .FirstOrDefaultAsync(ct);

        if (cmd is null)
        {
            await resp.SendAsync("OK");
            return;
        }

        cmd.Status = CommandStatus.Sent;
        cmd.SentAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        _logger.LogInformation("Comando enviado a SN={SN}: [{Type}] CmdId={Id}", sn, cmd.CommandType, cmd.CommandId);
        await resp.SendAsync(cmd.Payload);
    }

    // ── Command acknowledgement: /devicecmd ──────────────────────────────────

    /// <summary>
    /// El dispositivo hace POST /iclock/devicecmd con "Return=0&CMD=C:{id}:..." para confirmar.
    /// Si el comando era DATA QUERY, el campo DATA contiene la respuesta y se guarda en archivo.
    /// </summary>
    private async Task HandleDeviceCmdAsync(AdmsResponse resp, string sn, string body, CancellationToken ct)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // El dispositivo envía: ID=68&Return=0&CMD=DATA\n  (& separador, \n al final)
        // Limpiar trailing whitespace/newlines antes de parsear
        var qp      = ParseQs(body.TrimEnd('\r', '\n', ' '));
        var cmdStr  = qp.GetValueOrDefault("CMD",    string.Empty);
        var dataStr = qp.GetValueOrDefault("DATA",   string.Empty);
        var ret     = qp.GetValueOrDefault("Return", "0");
        var idStr   = qp.GetValueOrDefault("ID",     string.Empty);

        _logger.LogDebug("devicecmd SN={SN} Return={Ret} ID={Id} CMD={Cmd} DATA={Data}",
            sn, ret, idStr, cmdStr, dataStr.Length > 80 ? dataStr[..80] + "…" : dataStr);

        // Buscar el comando por campo ID (firmware nuevo) → prefijo C:{id}: → fallback por tipo
        DeviceCommandQueue? cmd = null;

        if (!string.IsNullOrEmpty(idStr) && int.TryParse(idStr, out var directId))
        {
            cmd = await db.DeviceCommandQueue
                .FirstOrDefaultAsync(c => c.DeviceSerial == sn && c.CommandId == directId, ct);
        }

        if (cmd is null && cmdStr.StartsWith("C:"))
        {
            var end = cmdStr.IndexOf(':', 2);
            if (end > 2 && int.TryParse(cmdStr[2..end], out var cmdId))
                cmd = await db.DeviceCommandQueue
                    .FirstOrDefaultAsync(c => c.DeviceSerial == sn && c.CommandId == cmdId, ct);
        }

        // Fallback: último comando Sent para este dispositivo
        if (cmd is null)
        {
            cmd = await db.DeviceCommandQueue
                .Where(c => c.DeviceSerial == sn && c.Status == CommandStatus.Sent)
                .OrderByDescending(c => c.CommandId)
                .FirstOrDefaultAsync(ct);
        }

        if (cmd is not null)
        {
            cmd.Status = CommandStatus.Acknowledged;
            await db.SaveChangesAsync(ct);
            _logger.LogInformation("Comando {Id} confirmado por SN={SN} CMD={Cmd}", cmd.CommandId, sn, cmdStr);

            // Si es DATA QUERY → volcar buffer OPERLOG a archivo (resguardo)
            // y, si es FINGERTMP, hacer upsert en Biometrics
            if (cmd.CommandType.Contains("DATA QUERY", StringComparison.OrdinalIgnoreCase))
            {
                _queryBuffer.TryRemove(sn, out var buffered);
                var lines = buffered ?? new List<string>();

                await SaveQueryResultAsync(sn, cmd.Payload, lines, ret);

                if (cmd.Payload.Contains("FINGERTMP", StringComparison.OrdinalIgnoreCase))
                    await PersistFingerprintsAsync(db, lines, ct);
            }
        }
        else
        {
            _logger.LogDebug("devicecmd sin comando coincidente: CMD={Cmd}", cmdStr);
        }

        await resp.SendAsync("OK");
    }

    /// <summary>
    /// Vuelca las líneas OPERLOG acumuladas durante un DATA QUERY a un archivo .txt legible.
    /// Formato OPERLOG del dispositivo:
    ///   USER PIN=1 Name=Jesus Rivera Pri=0 Passwd= Card= ...
    ///   FP PIN=1 FID=0 Size=1160 Valid=1 TMP=SiVTUz...
    /// </summary>
    private async Task SaveQueryResultAsync(
        string sn, string commandPayload, List<string> lines, string returnCode)
    {
        try
        {
            var logsDir = Path.Combine(AppContext.BaseDirectory, "logs");
            Directory.CreateDirectory(logsDir);

            var queryType = commandPayload.Contains("USERINFO",  StringComparison.OrdinalIgnoreCase) ? "USERINFO"
                          : commandPayload.Contains("FINGERTMP", StringComparison.OrdinalIgnoreCase) ? "FINGERTMP"
                          : "QUERY";
            var fileName  = $"{queryType}_{sn}_{DateTime.Now:yyyyMMdd_HHmmss}.txt";
            var filePath  = Path.Combine(logsDir, fileName);

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("========================================");
            sb.AppendLine($"  SenseFace 2A — DATA QUERY {queryType}");
            sb.AppendLine("========================================");
            sb.AppendLine($"Fecha       : {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Dispositivo : {sn}");
            sb.AppendLine($"Comando     : {commandPayload.Trim()}");
            sb.AppendLine($"Return      : {returnCode} ({(returnCode == "0" ? "OK" : "Sin datos / Error")})");
            sb.AppendLine("----------------------------------------");

            if (lines.Count == 0)
            {
                sb.AppendLine("(Sin datos — el registro puede no existir en el dispositivo)");
            }
            else
            {
                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    // Detectar tipo de línea por su prefijo (USER / FP / etc.)
                    var spaceIdx = line.IndexOf(' ');
                    var prefix   = spaceIdx > 0 ? line[..spaceIdx] : line;
                    var rest     = spaceIdx > 0 ? line[(spaceIdx + 1)..] : string.Empty;

                    sb.AppendLine();
                    sb.AppendLine($"  [{prefix}]");

                    // Parsear pares clave=valor separados por espacio.
                    // Algunos valores tienen espacios (ej. Name=Jesus Rivera).
                    // Estrategia: dividir por " Key=" usando regex para mantener valores con espacios.
                    var keyValuePairs = System.Text.RegularExpressions.Regex
                        .Matches(rest + " ", @"(\w+)=(.*?)(?=\s+\w+=|\s*$)");
                    foreach (System.Text.RegularExpressions.Match m in keyValuePairs)
                    {
                        var key   = m.Groups[1].Value.PadRight(10);
                        var value = m.Groups[2].Value.Trim();
                        sb.AppendLine($"    {key}: {value}");
                    }
                }
            }

            sb.AppendLine();
            sb.AppendLine("========================================");

            await File.WriteAllTextAsync(filePath, sb.ToString(), System.Text.Encoding.UTF8);
            _logger.LogInformation("DATA QUERY {Type} guardado en: {File}", queryType, filePath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error guardando resultado de DATA QUERY");
        }
    }

    /// <summary>
    /// Procesa líneas FP del DATA QUERY FINGERTMP y hace upsert en la tabla Biometrics.
    /// Formato esperado: "FP PIN=1 FID=0 Size=1160 Valid=1 TMP=SiVTUz..."
    /// Tras el SaveChanges, emite evento SignalR BiometricsUpdated por cada empleado afectado.
    /// </summary>
    private async Task PersistFingerprintsAsync(AppDbContext db, List<string> lines, CancellationToken ct)
    {
        var affectedEmployeeIds = new HashSet<int>();

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (!line.TrimStart().StartsWith("FP ", StringComparison.OrdinalIgnoreCase)) continue;

            // Parsear pares clave=valor (mismo regex que SaveQueryResultAsync)
            var matches = System.Text.RegularExpressions.Regex
                .Matches(line, @"(\w+)=(.*?)(?=\s+\w+=|\s*$)");
            var fields  = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Text.RegularExpressions.Match m in matches)
                fields[m.Groups[1].Value] = m.Groups[2].Value.Trim();

            var pin = fields.GetValueOrDefault("PIN", string.Empty);
            var tmp = fields.GetValueOrDefault("TMP", string.Empty);
            if (string.IsNullOrWhiteSpace(pin) || string.IsNullOrWhiteSpace(tmp))
            {
                _logger.LogWarning("DATA QUERY FINGERTMP: línea FP sin PIN o TMP — descartada");
                continue;
            }

            var emp = await db.Employees.FirstOrDefaultAsync(e => e.ZkUserId == pin, ct);
            if (emp is null)
            {
                _logger.LogWarning("DATA QUERY FINGERTMP: PIN={PIN} no existe en BD — solo guardado en .txt", pin);
                continue;
            }

            var fingerIndex = int.TryParse(fields.GetValueOrDefault("FID", "0"), out var fi) ? fi : 0;
            var size        = int.TryParse(fields.GetValueOrDefault("Size", "0"), out var sz) ? sz : tmp.Length;
            var bioType     = BiometricType.Fingerprint;

            // Upsert por (EmployeeId, Type, FingerIndex) — mismo criterio que HandleTemplateAsync
            var existing = await db.Biometrics.FirstOrDefaultAsync(b =>
                b.EmployeeId  == emp.Id
             && b.Type        == bioType
             && b.FingerIndex == fingerIndex, ct);

            if (existing is not null)
            {
                existing.TemplateBase64 = tmp;
                existing.TemplateSize   = size;
                existing.EnrolledAt     = DateTime.UtcNow;
            }
            else
            {
                db.Biometrics.Add(new Biometric
                {
                    EmployeeId     = emp.Id,
                    Type           = bioType,
                    FingerIndex    = fingerIndex,
                    TemplateBase64 = tmp,
                    TemplateSize   = size,
                    EnrolledAt     = DateTime.UtcNow
                });
            }

            _logger.LogInformation("FINGERTMP upsert: PIN={PIN} EmpId={Id} FID={FID} Size={Size}",
                pin, emp.Id, fingerIndex, size);
            affectedEmployeeIds.Add(emp.Id);
        }

        await db.SaveChangesAsync(ct);

        // Notificar al frontend para que refresque el badge en la lista de empleados
        if (affectedEmployeeIds.Count > 0)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var notifier = scope.ServiceProvider.GetService<IEnrollmentNotifier>();
            if (notifier is not null)
            {
                foreach (var empId in affectedEmployeeIds)
                {
                    var count = await db.Biometrics.CountAsync(b => b.EmployeeId == empId, ct);
                    await notifier.NotifyBiometricsUpdatedAsync(empId, count, ct);
                }
            }
        }
    }

    // ── POST /cdata ───────────────────────────────────────────────────────────

    private async Task HandleCdataPostAsync(
        AdmsResponse resp, string sn, string table, string body, string clientIp, CancellationToken ct)
    {
        // Log completo del body para tablas desconocidas o de query
        if (table.Length == 0 || table.Equals("USERINFO", StringComparison.OrdinalIgnoreCase)
            || table.Equals("FINGERTMP", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogDebug("cdata body completo SN={SN} table={T}: {Body}",
                sn, table, body.Length > 300 ? body[..300] + "…" : body);
        }

        switch (table.ToUpperInvariant())
        {
            case "ATTLOG":
                await HandleAttlogAsync(resp, sn, body, clientIp, ct);
                break;

            case "ENROLL_FP":
            case "FACE":
            case "BIODATA":
            case "TEMPLATEV10":
                await HandleTemplateAsync(resp, sn, table, body, ct);
                break;

            case "USERINFO":
            case "ENROLL_USER":
                _logger.LogInformation("USERINFO de SN={SN}: {Preview}",
                    sn, body.Length > 120 ? body[..120] : body);
                await resp.SendAsync("OK");
                break;

            case "OPERLOG":
                await HandleOperlogAsync(resp, sn, body, ct);
                break;

            case "ATTPHOTO":
                _logger.LogInformation("ATTPHOTO de SN={SN} ({Bytes} bytes)", sn, body.Length);
                await resp.SendAsync("OK");
                break;

            default:
                _logger.LogDebug("POST cdata tabla desconocida: {Table}", table);
                await resp.SendAsync("OK");
                break;
        }
    }

    // ── OPERLOG ───────────────────────────────────────────────────────────────

    private async Task HandleOperlogAsync(
        AdmsResponse resp, string sn, string body, CancellationToken ct)
    {
        // Si hay un DATA QUERY activo para este SN, acumular en buffer
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var hasActiveQuery = await db.DeviceCommandQueue
            .AnyAsync(c => c.DeviceSerial == sn
                        && c.Status == CommandStatus.Sent
                        && c.CommandType.Contains("DATA QUERY"), ct);

        if (hasActiveQuery)
        {
            var lines = _queryBuffer.GetOrAdd(sn, _ => new List<string>());
            lock (lines) { lines.Add(body.Trim()); }
            _logger.LogDebug("OPERLOG acumulado para DATA QUERY SN={SN} ({Bytes}b)", sn, body.Length);
        }
        else
        {
            _logger.LogInformation("OPERLOG de SN={SN}", sn);
        }

        await resp.SendAsync("OK");
    }

    // ── Template biométrico recibido ──────────────────────────────────────────

    /// <summary>
    /// El dispositivo envía POST /iclock/cdata?table=ENROLL_FP|FACE tras capturar un template.
    /// Body formato tab-separated: PIN={zkId}\tFPIndex={n}\tValid=1\tDuress=0\tTemplate={Base64}\t
    /// Guardamos en Biometrics y notificamos al EnrollmentService.
    /// </summary>
    private async Task HandleTemplateAsync(
        AdmsResponse resp, string sn, string table, string body, CancellationToken ct)
    {
        _logger.LogInformation("Template {Table} de SN={SN} ({Bytes} bytes)", table, sn, body.Length);

        await using var scope = _scopeFactory.CreateAsyncScope();
        var db              = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var enrollmentSvc   = scope.ServiceProvider.GetRequiredService<EnrollmentService>();

        try
        {
            var fields = ParseTabFields(body);

            var pin = fields.GetValueOrDefault("PIN", string.Empty).Trim();
            if (string.IsNullOrEmpty(pin))
            {
                await resp.SendAsync("OK");
                return;
            }

            var emp = await db.Employees
                .FirstOrDefaultAsync(e => e.ZkUserId == pin, ct);

            if (emp is null)
            {
                _logger.LogWarning("Template recibido para PIN={PIN} pero no existe en BD", pin);
                await resp.SendAsync("OK");
                return;
            }

            var isFace       = table.Equals("FACE", StringComparison.OrdinalIgnoreCase)
                            || table.Equals("BIODATA", StringComparison.OrdinalIgnoreCase);
            var fingerIndex  = isFace ? -1 : (fields.TryGetValue("FPIndex", out var fi)
                                && int.TryParse(fi, out var fIdx) ? fIdx : 0);
            var templateB64  = fields.GetValueOrDefault("Template", string.Empty).Trim();

            if (string.IsNullOrEmpty(templateB64))
            {
                await resp.SendAsync("OK");
                return;
            }

            var bioType = isFace ? BiometricType.Face
                        : (fields.GetValueOrDefault("Duress", "0") == "1"
                            ? BiometricType.FingerprintDuress
                            : BiometricType.Fingerprint);

            // Upsert: si ya existe un template de mismo tipo/índice, lo reemplazamos
            var existing = await db.Biometrics
                .FirstOrDefaultAsync(b => b.EmployeeId == emp.Id
                                       && b.Type == bioType
                                       && b.FingerIndex == fingerIndex, ct);

            if (existing is not null)
            {
                existing.TemplateBase64 = templateB64;
                existing.TemplateSize   = templateB64.Length;
                existing.EnrolledAt     = DateTime.UtcNow;
            }
            else
            {
                db.Biometrics.Add(new Biometric
                {
                    EmployeeId     = emp.Id,
                    Type           = bioType,
                    FingerIndex    = fingerIndex,
                    TemplateBase64 = templateB64,
                    TemplateSize   = templateB64.Length,
                    EnrolledAt     = DateTime.UtcNow
                });
            }

            await db.SaveChangesAsync(ct);

            _logger.LogInformation("Template guardado: PIN={PIN} Tipo={Type} Índice={Idx}",
                pin, bioType, fingerIndex);

            // Notificar al state machine de enrolamiento
            var template = existing ?? db.Biometrics.Local
                .First(b => b.EmployeeId == emp.Id && b.Type == bioType && b.FingerIndex == fingerIndex);
            await enrollmentSvc.ProcessReceivedTemplateAsync(sn, template, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error procesando template {Table} de SN={SN}", table, sn);
        }

        await resp.SendAsync("OK");
    }

    // ── ATTLOG ────────────────────────────────────────────────────────────────

    private async Task HandleAttlogAsync(
        AdmsResponse resp, string sn, string body, string clientIp, CancellationToken ct)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var attendanceSvc = scope.ServiceProvider.GetRequiredService<IAttendanceService>();

        var count = 0;
        foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.TrimEnd('\r');
            var cols    = trimmed.Split('\t');
            if (cols.Length < 2) continue;

            var rawPin = cols[0].Trim();
            var pin    = rawPin.Contains(' ') ? rawPin[..rawPin.IndexOf(' ')] : rawPin;

            if (!DateTime.TryParse(cols[1].Trim(), out var punchTime)) continue;

            var inOut  = cols.Length > 2 && int.TryParse(cols[2].Trim(), out var s) ? s : 0;
            var verify = cols.Length > 3 && int.TryParse(cols[3].Trim(), out var v) ? v : 0;

            try
            {
                await attendanceSvc.SaveLogAsync(pin, punchTime, verify, inOut, sn, ct);
                count++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error guardando ATTLOG PIN={Pin}", pin);
            }
        }

        _logger.LogInformation("ATTLOG SN={SN} — {Count} registros guardados", sn, count);
        await resp.SendAsync($"OK: {count}");
    }

    // ── Consola ADMS — emitir evento vía IAdmsEventBus ───────────────────────

    private async Task EmitLogAsync(string direction, string sn, string label, string detail,
        CancellationToken ct = default)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var bus = scope.ServiceProvider.GetService<IAdmsEventBus>();
            if (bus is null) return;
            await bus.PublishAsync(direction, sn, label,
                detail.Length > 600 ? detail[..600] + "…" : detail, ct);
        }
        catch { /* no bloquear el flujo ADMS si la notificación falla */ }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static Dictionary<string, string> ParseQs(string qs)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in qs.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq > 0)
                d[Uri.UnescapeDataString(part[..eq])] = Uri.UnescapeDataString(part[(eq + 1)..]);
        }
        return d;
    }

    /// <summary>Parsea body con líneas "Key=Value\r\n" (formato devicecmd de algunos firmware).</summary>
    private static Dictionary<string, string> ParseLines(string body)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in body.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = line.IndexOf('=');
            if (eq > 0)
                d[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return d;
    }

    /// <summary>Parsea body con formato "Key=Value\tKey2=Value2\t".</summary>
    private static Dictionary<string, string> ParseTabFields(string body)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in body.Split('\t', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq > 0)
                d[part[..eq].Trim()] = part[(eq + 1)..].Trim();
        }
        return d;
    }

    public void Dispose()
    {
        Stop();
        _listener?.Server?.Dispose();
    }
}

/// <summary>Escribe respuestas HTTP/1.1 sobre un NetworkStream TCP crudo.</summary>
internal sealed class AdmsResponse
{
    private readonly Stream _stream;
    private readonly Func<string, Task>? _onSend;

    internal AdmsResponse(Stream stream, Func<string, Task>? onSend = null)
    {
        _stream = stream;
        _onSend = onSend;
    }

    internal async Task SendAsync(string body, int statusCode = 200)
    {
        var bodyBytes  = Encoding.UTF8.GetBytes(body);
        var statusText = statusCode == 200 ? "OK" : "Error";
        var header     = $"HTTP/1.1 {statusCode} {statusText}\r\n" +
                         "Content-Type: text/plain; charset=utf-8\r\n" +
                         $"Content-Length: {bodyBytes.Length}\r\n" +
                         "Connection: close\r\n" +
                         "\r\n";
        await _stream.WriteAsync(Encoding.UTF8.GetBytes(header));
        await _stream.WriteAsync(bodyBytes);
        await _stream.FlushAsync();
        if (_onSend is not null) await _onSend(body);
    }
}
