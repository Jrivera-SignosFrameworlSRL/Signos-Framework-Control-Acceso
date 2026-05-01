# Sistema SenseFace 2A — Documentación técnica de procesos

**Versión:** 1.0
**Fecha:** 2026-04-30
**Propósito:** Radiografía técnica del sistema para verificación funcional, soporte y handoff. Cubre arquitectura, protocolo ADMS, comandos soportados, flujos completos, eventos en tiempo real, modelo de datos y diagnóstico.

---

## 1. Arquitectura general

El sistema está compuesto por seis proyectos .NET 8 distribuidos en capas:

| Proyecto | Responsabilidad |
|---|---|
| `SenseFace.Domain` | Entidades (Employee, Biometric, EnrollmentRequest, DeviceCommandQueue, Attendance, Device) y enums. Sin dependencias. |
| `SenseFace.Infrastructure` | `AppDbContext` (EF Core) y configuración de tablas (SQL Server LocalDB). |
| `SenseFace.Services` | Lógica de negocio: `EnrollmentService`, `EnrollmentMonitor` (BackgroundService), `AttendanceService`. |
| `SenseFace.AdmsServer` | Servidor TCP propio (`AdmsHttpServer`) que parsea HTTP/1.1 sobre socket crudo en puerto **8080**. Entiende el protocolo ADMS de ZKTeco. |
| `SenseFace.Web` | UI Razor Pages MVC + SignalR (puerto **5000**). Vistas: Home, Employee, Device, Enrollment, DeviceConsole, Attendance. |
| `SenseFace.Host` | Bootstrap del proceso. Levanta `AdmsHttpServer` como `IHostedService` (`AdmsBackgroundService`). |

### Puertos
- **5000** — interfaz web (Kestrel).
- **8080** — servidor ADMS (TCP nativo, no Kestrel — implementación propia con `TcpListener` para tener control total del wire protocol).

### Persistencia
SQL Server LocalDB. Migraciones EF Core aplicadas automáticamente al arranque (`db.Database.Migrate()` en `Program.cs`).

### Logs
- `SenseFace.Web/bin/Debug/net8.0/logs/senseface-YYYYMMDD.log` — log general de la aplicación (Serilog).
- `SenseFace.Web/bin/Debug/net8.0/logs/adms-YYYYMMDD.log` — log filtrado solo del subsystem ADMS (TCP, parsing, comandos).
- `SenseFace.Web/bin/Debug/net8.0/logs/FINGERTMP_*.txt` — snapshot textual de cada respuesta `DATA QUERY FINGERTMP` recibida.
- `SenseFace.Web/bin/Debug/net8.0/logs/USERINFO_*.txt` — snapshot textual de cada respuesta `DATA QUERY USERINFO` recibida.

---

## 2. Protocolo ADMS — Endpoints HTTP

El SenseFace 2A actúa como **cliente HTTP**: se conecta al servidor ADMS y hace polling. Tres endpoints:

### 2.1 `GET /iclock/getrequest?SN={serial}`
- **Quién emite:** dispositivo (cada ~10s).
- **Qué pide:** "¿Tengo un comando pendiente?".
- **Respuesta del servidor:**
  - Si hay comando pendiente para ese SN en `DeviceCommandQueue` con `Status=Pending`:
    - Body: `C:{commandId}:{payload}`
    - El comando pasa a `Status=Sent` con `SentAt=UtcNow`.
  - Si no: respuesta vacía `OK`.

### 2.2 `POST /iclock/cdata?SN={serial}&table={ATTLOG|OPERLOG|FACE|...}&Stamp=...`
- **Quién emite:** dispositivo, cuando tiene datos para enviar.
- **Body:** líneas separadas por `\r\n`. El formato depende del `table`:
  - `ATTLOG` — marcaje: `PIN\tDateTime\tStatus\tVerify\tWorkCode\tReserved`.
  - `OPERLOG` — eventos del equipo (se acumulan durante un `DATA QUERY` activo): incluye `USER PIN=...`, `FP PIN=... FID=... TMP=...`.
  - `FACE` — template facial.
- **Respuesta:** `OK: N` (donde N es el número de registros procesados).

### 2.3 `POST /iclock/devicecmd`
- **Quién emite:** dispositivo, como ACK/respuesta de un comando recibido.
- **Body:** `ID={commandId}&Return={0|err}&CMD={tipo}` (separado por `&`, terminado con `\n`).
- **Acción del servidor:** marca el comando `CommandId=ID` como `Acknowledged` (o `Failed` si Return≠0). Si era un `DATA QUERY`, dispara el procesamiento del buffer OPERLOG acumulado (persistencia a BD + .txt).

---

## 3. Comandos ADMS soportados

> **IMPORTANTE — separadores:** los comandos usan `\t` (carácter TAB literal, ASCII 9) como separador de campos, **no** espacios. Cada `\t` mostrado abajo es un TAB real.

| Comando | Sintaxis | Propósito | Quién emite | Procesa |
|---|---|---|---|---|
| `DATA USER` | `DATA USER PIN={id}\tName={name}\tPassword=\tCard=\tRole={priv}\tStartTime=0\tEndTime=0\t` | Registra/actualiza perfil de usuario en el equipo. | `EnrollmentService` (Agregar huella, Replicar) | SenseFace 2A |
| `ENROLL_FP` | `ENROLL_FP PIN={id}\tFID={n}\tDuress=0\t` | Activa la pantalla de captura de huella en el equipo. El usuario presiona el dedo y el equipo guarda el template internamente. | `EnrollmentService` al hacer "Agregar huella" | SenseFace 2A |
| `DATA QUERY FINGERTMP` | `DATA QUERY FINGERTMP PIN={id}\tFID={n}` (FID opcional) | Pide al equipo enviar los templates almacenados de un usuario. La respuesta llega como POST OPERLOG. | `EnrollmentMonitor` (cada 20s durante enrolamiento), DeviceConsole manual | SenseFace 2A → POST OPERLOG con líneas `FP PIN=... FID=... TMP=...` |
| `DATA QUERY USERINFO` | `DATA QUERY USERINFO PIN={id}` | Pide datos del perfil de un usuario. | DeviceConsole | SenseFace 2A → POST OPERLOG con líneas `USER PIN=... Name=...` |
| `DATA UPDATE fingertmp` | `DATA UPDATE tablename=fingertmp\tPIN={id}\tNo={n}\tIndex={n}\tValid=1\tDuress=0\tType=1\tMajorVer=9\tMinorVer=0\tFormat=0\tTemplate={base64}\t` | Inserta una huella en el equipo (replicación cuando se comparte un usuario). | `EnrollmentService.ReplicateEmployeesToDeviceAsync` | SenseFace 2A |
| `DATA DELETE userinfo` | `DATA DELETE userinfo PIN={id}\t` | Elimina usuario completo (perfil + todas sus huellas) del equipo en una sola pasada. | `DeleteUserAsync` | SenseFace 2A |
| `REBOOT` | `REBOOT` | Reinicia el dispositivo. | DeviceConsole | SenseFace 2A |
| `INFO` | `INFO` | Solicita información de hardware/firmware. | DeviceConsole | SenseFace 2A |
| `CHECK` | `CHECK` | Verifica conectividad. | DeviceConsole | SenseFace 2A |

> **Nota sobre encolado:** todo comando se almacena en la tabla `DeviceCommandQueue` con `CommandId` único, `DeviceSerial` destino, `Payload` literal (incluyendo el prefijo `C:{id}:`), y `Status` en `Pending → Sent → Acknowledged | Failed`. El servidor entrega los `Pending` cuando el equipo hace `GET /iclock/getrequest`.

---

## 4. Flujo: Agregar huella a un empleado

**Trigger:** clic en el botón "Agregar huella" en `/Enrollment` para un empleado.

```
┌─────────────────────────────────────────────────────────────────────────────┐
│  Web (Razor + JS)                                                           │
│   1. POST /Enrollment/Start { employeeId, deviceSerial }                    │
└────────────────────────────────┬────────────────────────────────────────────┘
                                 │
                                 ▼
┌─────────────────────────────────────────────────────────────────────────────┐
│  EnrollmentController.Start                                                 │
│   2. enrollmentSvc.CreateRequestAsync(employeeId, deviceSerial)             │
└────────────────────────────────┬────────────────────────────────────────────┘
                                 │
                                 ▼
┌─────────────────────────────────────────────────────────────────────────────┐
│  EnrollmentService.CreateRequestAsync                                       │
│   3. Cancela enrolamientos previos activos para el mismo empleado/SN        │
│   4. Inserta EnrollmentRequest { Status=Pending }                           │
│   5. Devuelve el request al controller                                      │
│   ─ NO borra huellas existentes (cambio reciente)                           │
└────────────────────────────────┬────────────────────────────────────────────┘
                                 │ (espera al ciclo de 5s del monitor)
                                 ▼
┌─────────────────────────────────────────────────────────────────────────────┐
│  EnrollmentMonitor.ProcessPendingRequestsAsync (cada 5s)                    │
│   6. Detecta requests con Status=Pending                                    │
│   7. Calcula nextFid = max(FingerIndex)+1 o 0 (GetNextFingerIndexAsync)     │
│   8. Toma snapshot del count actual de Biometrics del empleado              │
│   9. Llama a EnqueueInitialCommandsAsync                                    │
└────────────────────────────────┬────────────────────────────────────────────┘
                                 │
                                 ▼
┌─────────────────────────────────────────────────────────────────────────────┐
│  EnrollmentService.EnqueueInitialCommandsAsync                              │
│  10. Encola DATA USER PIN=x Name=...               (CmdId=N)                │
│  11. Encola ENROLL_FP PIN=x FID=n Duress=0         (CmdId=N+1, +2s offset)  │
│  12. Encola DATA QUERY FINGERTMP PIN=x FID=n       (CmdId=N+2)              │
│  13. Status del request → CommandSent                                       │
│  14. SignalR EnrollmentStatus → frontend muestra spinner y notas            │
└────────────────────────────────┬────────────────────────────────────────────┘
                                 │
                                 ▼
┌─────────────────────────────────────────────────────────────────────────────┐
│  SenseFace 2A (dispositivo)                                                 │
│  15. GET /iclock/getrequest → recibe DATA USER, ACK con Return=0            │
│  16. (2s después) GET /iclock/getrequest → recibe ENROLL_FP                 │
│      Activa pantalla "Coloca el dedo"                                       │
│  17. Usuario presiona dedo → equipo guarda template internamente            │
│  18. (en próximo getrequest) recibe DATA QUERY FINGERTMP                    │
│  19. POST /iclock/cdata?table=OPERLOG con la huella nueva incluida          │
│      Líneas: FP PIN=x FID=n Size=... TMP=...                                │
│  20. POST /iclock/devicecmd (ACK al DATA QUERY)                             │
└────────────────────────────────┬────────────────────────────────────────────┘
                                 │
                                 ▼
┌─────────────────────────────────────────────────────────────────────────────┐
│  AdmsHttpServer.PersistFingerprintsAsync                                    │
│  21. Parsea cada línea FP del buffer OPERLOG acumulado                      │
│  22. Upsert en Biometrics por (EmployeeId, Type, FingerIndex)               │
│  23. Guarda snapshot textual en logs/FINGERTMP_*.txt                        │
│  24. SignalR BiometricsUpdated → frontend actualiza badge "N huella(s)"     │
└────────────────────────────────┬────────────────────────────────────────────┘
                                 │
                                 ▼
┌─────────────────────────────────────────────────────────────────────────────┐
│  EnrollmentMonitor.PollActiveRequestsAsync (cada 5s)                        │
│  25. Cuenta Biometrics del empleado actual                                  │
│  26. Si count > snapshot → marca Completed, EnrolledAt=UtcNow               │
│  27. SignalR EnrollmentStatus → frontend muestra "Completado"               │
│  28. Lanza ReplicateToAllDevicesAsync en background                         │
└─────────────────────────────────────────────────────────────────────────────┘
```

### Polling y timeouts

- `EnrollmentMonitor.PollActiveRequestsAsync` corre cada 5s.
- Cada 20s (por request activa), si todavía no hay nueva huella, encola otro `DATA QUERY FINGERTMP`.
- A los 60s desde `RequestedAt` sin completar, `TimeoutStaleRequestsAsync` marca el request como `Failed` con notas `"Tiempo agotado: no se detectó la huella en el dispositivo (60s)."`.

### Cálculo del FID
```csharp
// EnrollmentService.GetNextFingerIndexAsync
var max = await db.Biometrics
    .Where(b => b.EmployeeId == employeeId && b.Type == BiometricType.Fingerprint)
    .Select(b => (int?)b.FingerIndex)
    .MaxAsync(ct);
return max.HasValue ? max.Value + 1 : 0;
```
Primer enrolamiento → FID=0. Segundo → FID=1. Y así sucesivamente. Cada huella nueva ocupa un slot incremental, sin sobrescribir las anteriores.

---

## 5. Flujo: Replicación entre equipos

**Trigger:** se completa un enrolamiento exitoso, **o** el usuario marca varios empleados en `/Enrollment`, elige un dispositivo destino y presiona "Compartir".

### Replicación automática (post-enrolamiento)
Al completar un enrolamiento, `EnrollmentMonitor` invoca:
```csharp
EnrollmentService.ReplicateToAllDevicesAsync(employeeId, sourceSerial)
```
que itera los demás dispositivos activos y llama a `ReplicateEmployeesToDeviceAsync` con un solo empleado.

### Replicación manual (botón "Compartir")
1. El usuario marca N empleados con checkboxes.
2. Selecciona un `targetSerial` del dropdown.
3. POST `/Enrollment/Share { employeeIds[], targetSerial }`.
4. Controller invoca `ReplicateEmployeesToDeviceAsync(ids, targetSerial)`.

### Lógica común — `ReplicateEmployeesToDeviceAsync`
Por cada empleado, encola en `DeviceCommandQueue` con destino `targetSerial`:
1. **DATA USER** (registra el perfil del empleado en el destino):
   ```
   DATA USER PIN=x\tName=...\tPassword=\tCard=\tRole=...\tStartTime=0\tEndTime=0\t
   ```
2. **DATA UPDATE fingertmp** (uno por cada `Biometric` del empleado):
   ```
   DATA UPDATE tablename=fingertmp\tPIN=x\tNo={fid}\tIndex={fid}\tValid=1\tDuress=0\tType=1\tMajorVer=9\tMinorVer=0\tFormat=0\tTemplate={base64}\t
   ```

El equipo destino procesa cada comando en su próximo `GET /iclock/getrequest` y los marca como `Acknowledged` con `Return=0`.

---

## 6. Flujo: Eliminación de usuario

**Trigger:** clic en el botón "Eliminar" en `/Enrollment` para un empleado.

`EnrollmentService.DeleteUserAsync` ejecuta:
1. Cancela cualquier `EnrollmentRequest` activo del empleado.
2. Borra todos los `Biometric` del empleado en la BD.
3. Por cada dispositivo activo en BD: encola **un solo** comando:
   ```
   DATA DELETE userinfo PIN=x\t
   ```
   Este comando borra perfil **y** huellas en el equipo en una sola pasada.

> El comando `DATA DELETE tablename=fingertmp ... FPIndex=255` (que borraba solo huellas) fue **eliminado** del sistema. Solo queda el flujo de eliminación completa de usuario.

---

## 7. Flujo: Marcaje (ATTLOG)

**Trigger:** cualquier marcaje hecho directamente en el equipo (huella, rostro, contraseña, tarjeta).

```
1. Usuario presenta credencial al SenseFace 2A
2. Equipo POST /iclock/cdata?SN=...&table=ATTLOG
   Body (líneas TAB-separadas):
     PIN \t YYYY-MM-DD HH:MM:SS \t Status \t Verify \t WorkCode \t Reserved
3. AdmsHttpServer.HandleAttlogAsync parsea cada línea
4. AttendanceService.SaveAsync inserta en tabla Attendance
5. Respuesta: "OK: N"
```

Las marcaciones se ven en `/Attendance` con paginación y filtros por fecha/empleado.

---

## 8. Eventos SignalR (tiempo real)

Hub: `/sf-hub` (configurado en `Program.cs`). Cliente JS: `window.sfHub`.

| Evento | Payload | Emisor | Pantallas que escuchan |
|---|---|---|---|
| `EnrollmentStatus` | `{ requestId, status, notes }` | `EnrollmentNotifier.NotifyStatusAsync` (después de cada cambio de Status) | Modal de enrolamiento — actualiza barra de progreso y notas |
| `BiometricsUpdated` | `{ employeeId, biometricsCount }` | `AdmsHttpServer.PersistFingerprintsAsync` (tras upsert exitoso) | `/Enrollment/Index` — actualiza el badge "N huella(s)" |
| `AdmsLog` | `{ direction, timestamp, summary, payload }` | `AdmsHttpServer.EmitLogAsync` (cada IN/OUT del servidor ADMS) | `/DeviceConsole/Index` — consola en vivo del tráfico |

---

## 9. Modelo de datos

### `Employees`
- `Id` (PK), `ZkUserId` (UNIQUE, max 20 — el PIN que entiende el equipo), `Name` (max 120), `Department` (max 80), `Privilege` (0=usuario, 14=admin), `IsActive`, timestamps.

### `Biometrics`
- `Id` (PK), `EmployeeId` (FK), `Type` (`Fingerprint=1`, `Face=2`), `FingerIndex` (0–9), `TemplateBase64` (nvarchar max), `TemplateSize`, `EnrolledAt`.
- Upsert key: `(EmployeeId, Type, FingerIndex)`.

### `EnrollmentRequest`
- `Id`, `EmployeeId` (FK), `EmployeeName`, `DeviceSerial` (max 50), `Status` (enum), `RequestedAt`, `EnrolledAt?`, `Notes` (max 500).
- Status: `Pending=0, CommandSent=1, WaitingBiometrics=2, Completed=3, Failed=4, Cancelled=5`.

### `DeviceCommandQueue`
- `Id`, `CommandId` (entero único, usado en `C:{id}:` y en el ACK `ID={id}`), `DeviceSerial`, `CommandType`, `Payload` (nvarchar max), `Status` (`Pending=0, Sent=1, Acknowledged=2, Failed=3`), `CreatedAt`, `SentAt?`, `AcknowledgedAt?`.
- Índice: `(DeviceSerial, Status)` — para que el `getrequest` sea rápido.

### `Attendance`
- `Id`, `EmployeeId?` (FK nullable), `DeviceId?` (FK nullable, OnDelete=SetNull), `ZkUserId` (max 20), `PunchTime`, `Status`, `Verify`, `WorkCode`.
- Índice: `PunchTime`.

### `Devices`
- `Id`, `Name` (max 100), `IpAddress` (UNIQUE, max 45), `Port`, `SerialNumber` (UNIQUE, max 50), `IsActive`.

---

## 10. Diagnóstico y troubleshooting

### Cómo seguir un enrolamiento en los logs

Filtrar `adms-YYYYMMDD.log` por `PIN=x` (donde `x` es el ZkUserId). Secuencia esperada:

```
[INF] Comando enviado a SN=...: [DATA USER]    CmdId=N
[INF] Comando enviado a SN=...: [ENROLL_FP]    CmdId=N+1
[INF] Comando enviado a SN=...: [DATA QUERY]   CmdId=N+2
[DBG] OPERLOG acumulado para DATA QUERY SN=...
[INF] DATA QUERY FINGERTMP guardado en: .../FINGERTMP_*.txt
[INF] FINGERTMP upsert: PIN=x EmpId=Y FID=n Size=...
[INF] Enrolamiento {id} completado: PIN=x (huellas N→N+1)
```

Si después de `ENROLL_FP` no llega ningún OPERLOG con templates en 60s:

```
[WRN] EnrollmentMonitor: timeout request {id} (empleado N)
```

### Síntomas comunes

| Síntoma | Causa probable | Acción |
|---|---|---|
| Modal queda en "Coloca el dedo" 60s y falla | El usuario no presionó el dedo, o el equipo perdió conectividad antes del polling | Reintentar; verificar que el SN sea correcto; revisar `/iclock/getrequest` en logs |
| El badge no se actualiza tras enrolar | `BiometricsUpdated` no llegó, conexión SignalR caída | F5 a la pantalla; verificar consola del navegador (`window.sfHub`) |
| Enrolamiento queda en `Pending` | El monitor no está corriendo (BackgroundService caído) | Reiniciar la app web; revisar `senseface-*.log` para excepciones |
| El equipo no responde a comandos | El SerialNumber en BD no coincide con el real del equipo | Verificar `Devices.SerialNumber` vs el SN real |
| Comando con espacios en lugar de TAB | Se editó el preset del DeviceConsole reemplazando TAB con espacios | Volver a aplicar el preset (el botón "Aplicar preset" inserta TABs literales) |

### Herramientas

- `/DeviceConsole` — consola en vivo del tráfico ADMS. Ve los IN/OUT y permite enviar comandos manuales. Útil para reproducir escenarios.
- Snapshots `FINGERTMP_*.txt` y `USERINFO_*.txt` — guardan literalmente lo que el equipo respondió a cada DATA QUERY. Útil para comparar lo que el equipo envió vs lo que la BD guardó.
- `tools/fake_device.ps1` — simulador de dispositivo SenseFace 2A. Permite probar el servidor ADMS sin hardware físico (envía POST/GET emulando el wire protocol).

---

## 11. Tabla resumen de cambios recientes (referencia)

| Fecha | Cambio | Archivo |
|---|---|---|
| 2026-04-30 | Eliminado borrado destructivo en `CreateRequestAsync` (ya no borra huellas existentes al iniciar) | `EnrollmentService.cs` |
| 2026-04-30 | Eliminado método `EnqueueCleanupAsync` (huérfano) | `EnrollmentService.cs` |
| 2026-04-30 | Quitado `DATA DELETE tablename=fingertmp ... FPIndex=255` de `DeleteUserAsync` (queda solo `DATA DELETE userinfo`) | `EnrollmentService.cs` |
| 2026-04-30 | Agregado `ENROLL_FP` con offset 2s en `EnqueueInitialCommandsAsync` | `EnrollmentService.cs` |
| 2026-04-30 | Botón "Enrolar" → "Agregar huella" en `/Enrollment` | `Views/Enrollment/Index.cshtml` |
| 2026-04-30 | Eliminado preset `DATA DELETE fingertmp` del DeviceConsole | `Views/DeviceConsole/Index.cshtml` |
| 2026-04-30 | Preset `ENROLL_FP` actualizado a sintaxis `FID={n}` (era `FPIndex={n}`) | `Views/DeviceConsole/Index.cshtml` |

---

## 12. Verificación funcional end-to-end

Lista de verificación para validar el sistema en producción:

- [ ] **Crear empleado** desde `/Employee` → aparece en la lista con PIN único.
- [ ] **Agregar primera huella** → modal "Agregando huella adicional" → equipo activa pantalla → usuario presiona dedo → en 20-40s badge muestra "1 huella(s)".
- [ ] **Agregar segunda huella** al mismo empleado → en logs aparece `ENROLL_FP PIN=x FID=1` (incremental, no FID=0). Badge sube a "2 huella(s)" sin perder la primera.
- [ ] **Verificar en logs** que NO aparece ningún `DATA DELETE tablename=fingertmp` durante el enrolamiento.
- [ ] **Compartir empleado** con otro equipo → seleccionar checkbox + dispositivo destino → en `DeviceCommandQueue` aparecen `DATA USER` + N×`DATA UPDATE fingertmp` para el SN destino.
- [ ] **Eliminar empleado** → en logs aparece UN solo `DATA DELETE userinfo PIN=x` (no dos comandos). Empleado desaparece del equipo y de la BD.
- [ ] **Marcaje físico en el equipo** → en 1-2s aparece en `/Attendance` con el nombre del empleado correcto.
- [ ] **DeviceConsole** sin preset "DATA DELETE fingertmp" pero con todos los demás (DATA USER, DATA DELETE userinfo, ENROLL_FP, DATA QUERY USERINFO/FINGERTMP, REBOOT, INFO, CHECK).

---

**Fin del documento.**
