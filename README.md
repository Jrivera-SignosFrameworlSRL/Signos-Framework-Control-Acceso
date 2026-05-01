# SenseFace 2A — Sistema de Control de Asistencia Biométrica

Sistema de gestión de asistencia y enrolamiento biométrico para dispositivos **ZKTeco SenseFace 2A**, desarrollado en **.NET 8** con ASP.NET Core MVC. Comunicación exclusiva vía protocolo **ADMS HTTP** sobre TCP — sin dependencia de `zkemkeeper.dll`.

---

## Índice

- [Arquitectura](#arquitectura)
- [Proyectos de la solución](#proyectos-de-la-solución)
- [Base de datos](#base-de-datos)
- [Protocolo ADMS](#protocolo-adms)
- [Funcionalidades disponibles](#funcionalidades-disponibles)
- [Módulo de Enrolamiento](#módulo-de-enrolamiento)
- [Módulo de Asistencia](#módulo-de-asistencia)
- [Gestión de Empleados y Dispositivos](#gestión-de-empleados-y-dispositivos)
- [Notificaciones en tiempo real (SignalR)](#notificaciones-en-tiempo-real-signalr)
- [Comportamiento del dispositivo al extraer información](#comportamiento-del-dispositivo-al-extraer-información)
- [Configuración](#configuración)
- [Cómo ejecutar](#cómo-ejecutar)
- [Endpoints API REST](#endpoints-api-rest)
- [Estructura de carpetas](#estructura-de-carpetas)

---

## Arquitectura

```
┌─────────────────────────────────────────────────────┐
│               SenseFace 2A (dispositivo)             │
│  IP: 10.8.12.68  —  ADMS HTTP sobre TCP             │
└──────────────────────┬──────────────────────────────┘
                       │  TCP :8080 (ADMS)
┌──────────────────────▼──────────────────────────────┐
│               SenseFace.Web  (servidor)              │
│  IP: 10.8.12.67  —  Kestrel :5000                   │
│                                                      │
│  ┌─────────────────┐    ┌────────────────────────┐   │
│  │ AdmsHttpServer  │    │  ASP.NET Core MVC      │   │
│  │ (TcpListener)   │    │  + SignalR Hub          │   │
│  └────────┬────────┘    └───────────┬────────────┘   │
│           │                         │                │
│  ┌────────▼─────────────────────────▼────────────┐   │
│  │   SenseFace.Services                          │   │
│  │   AttendanceService · EnrollmentService       │   │
│  │   EnrollmentMonitor (BackgroundService)       │   │
│  └────────────────────────┬──────────────────────┘   │
│                           │                          │
│  ┌────────────────────────▼──────────────────────┐   │
│  │   SenseFace.Infrastructure (EF Core)          │   │
│  │   AppDbContext → SQL Server SenseFaceDB2      │   │
│  └───────────────────────────────────────────────┘   │
└─────────────────────────────────────────────────────┘
```

**Flujo general:**
1. El dispositivo abre conexión TCP al servidor cada ~10 segundos.
2. El servidor responde a los handshakes y sirve comandos pendientes desde la cola `DeviceCommandQueue`.
3. El dispositivo envía registros de asistencia y templates biométricos vía POST.
4. El servidor procesa los datos, los persiste en SQL Server y notifica la UI vía SignalR.

---

## Proyectos de la solución

| Proyecto | Tipo | Propósito |
|---|---|---|
| `SenseFace.Domain` | Class Library | Entidades, DTOs, enums e interfaces |
| `SenseFace.Infrastructure` | Class Library | EF Core, AppDbContext, migraciones |
| `SenseFace.Services` | Class Library | Lógica de negocio: asistencia y enrolamiento |
| `SenseFace.AdmsServer` | Class Library | Servidor TCP ADMS (protocolo ZKTeco) |
| `SenseFace.Web` | ASP.NET Core MVC | UI web + host del servidor ADMS |
| `SenseFace.Api` | ASP.NET Core Web API | REST API (endpoints de asistencia y dispositivos) |
| `SenseFace.Host` | ASP.NET Core | Host consolidado (API + ADMS en un proceso) |
| `SenseFace.Tests` | xUnit | Pruebas unitarias |

---

## Base de datos

**SQL Server** — Base de datos: `SenseFaceDB2`

### Tablas

#### `Devices`
| Columna | Tipo | Descripción |
|---|---|---|
| `Id` | int PK | Identificador interno |
| `Name` | nvarchar(100) | Nombre descriptivo del equipo |
| `IpAddress` | nvarchar(45) unique | Dirección IP del dispositivo |
| `Port` | int | Puerto (por defecto 4370) |
| `SerialNumber` | nvarchar(50) unique | Número de serie ZKTeco |
| `IsActive` | bit | Activo/inactivo para replicación y comandos |
| `CreatedAt` | datetime2 | Fecha de registro |

#### `Employees`
| Columna | Tipo | Descripción |
|---|---|---|
| `Id` | int PK | Identificador interno |
| `ZkUserId` | nvarchar(20) unique | PIN del usuario en el dispositivo ZKTeco |
| `Name` | nvarchar(120) | Nombre completo |
| `Department` | nvarchar(80) | Departamento (opcional) |
| `Privilege` | int | `0` = Usuario, `14` = Administrador |
| `Password` | nvarchar | Contraseña (opcional) |
| `IsActive` | bit | Estado del empleado |
| `CreatedAt` / `UpdatedAt` | datetime2 | Auditoría |

#### `Biometrics`
| Columna | Tipo | Descripción |
|---|---|---|
| `Id` | int PK | Identificador interno |
| `EmployeeId` | int FK | Relación con `Employees` (cascade delete) |
| `Type` | int | `0`=Rostro, `1`=Huella, `2`=Huella duress |
| `FingerIndex` | int | Índice del dedo (0–9); `-1` para rostro |
| `TemplateBase64` | nvarchar(max) | Template biométrico en Base64 |
| `TemplateSize` | int | Longitud del template |
| `EnrolledAt` | datetime2 | Fecha de captura |

#### `AttendanceLogs`
| Columna | Tipo | Descripción |
|---|---|---|
| `Id` | bigint PK | Identificador |
| `EmployeeId` | int FK | Relación con `Employees` (SetNull) |
| `DeviceId` | int FK | Relación con `Devices` (SetNull) |
| `ZkUserId` | nvarchar(20) | PIN raw recibido del dispositivo |
| `PunchTime` | datetime2 | Fecha/hora del marcaje |
| `VerifyMode` | int | `0`=Contraseña, `1`=Huella, `3`=Tarjeta, `15`=Rostro |
| `InOutStatus` | int | `0`=Entrada, `1`=Salida, `2`=BreakOut, `3`=BreakIn, `4`=OvertimeIn, `5`=OvertimeOut |
| `ReceivedAt` | datetime2 | Fecha en que el servidor recibió el registro |

#### `EnrollmentRequests`
| Columna | Tipo | Descripción |
|---|---|---|
| `Id` | int PK | Identificador |
| `EmployeeId` | int FK | Empleado (cascade delete) |
| `EmployeeName` | nvarchar(120) | Nombre en el momento de la solicitud |
| `DeviceSerial` | nvarchar(50) | Dispositivo donde se enrola físicamente |
| `Status` | int | Ver estados abajo |
| `RequestedAt` | datetime2 | Cuándo se solicitó |
| `EnrolledAt` | datetime2? | Cuándo se completó |
| `Notes` | nvarchar(500) | Mensaje de estado visible al usuario |

**Estados de enrolamiento:**

| Valor | Nombre | Descripción |
|---|---|---|
| 0 | `Pending` | Solicitud creada, esperando que el monitor procese |
| 1 | `CommandSent` | Comandos enviados al dispositivo |
| 2 | `WaitingBiometrics` | Esperando siguiente template (reservado) |
| 3 | `Completed` | Enrolamiento completado con éxito |
| 4 | `Failed` | Error durante el proceso |
| 5 | `Cancelled` | Cancelado por el usuario o por nueva solicitud |

#### `DeviceCommandQueue`
| Columna | Tipo | Descripción |
|---|---|---|
| `Id` | int PK | Identificador interno |
| `CommandId` | int | ID secuencial que el dispositivo usa para confirmar |
| `DeviceSerial` | nvarchar(50) | Dispositivo destino |
| `CommandType` | nvarchar(50) | Tipo de comando ADMS |
| `Payload` | nvarchar(max) | Payload completo con prefijo `C:{CommandId}:...` |
| `Status` | int | `0`=Pending, `1`=Sent, `2`=Acknowledged, `3`=Failed |
| `CreatedAt` | datetime2 | Con soporte para `offsetSeconds` (retraso programado) |
| `SentAt` | datetime2? | Cuándo fue enviado al dispositivo |

---

## Protocolo ADMS

El SenseFace 2A **no usa zkemkeeper.dll**. Comunica exclusivamente vía **HTTP/1.1 sobre TCP crudo** (no HttpListener estándar). El dispositivo inicia cada conexión y la cierra al terminar.

### Endpoints implementados

| Método | Ruta | Descripción |
|---|---|---|
| `GET` | `/iclock/cdata?SN=...&options=all` | Handshake inicial — el servidor devuelve parámetros de configuración |
| `POST` | `/iclock/cdata?SN=...&table=ATTLOG` | Registros de asistencia en texto tab-separado |
| `POST` | `/iclock/cdata?SN=...&table=ENROLL_FP` | Template de huella dactilar durante enrolamiento |
| `POST` | `/iclock/cdata?SN=...&table=FACE` | Template facial durante enrolamiento |
| `POST` | `/iclock/cdata?SN=...&table=BIODATA` | Template biométrico genérico |
| `POST` | `/iclock/cdata?SN=...&table=USERINFO` | Sincronización de perfil de usuario (log only) |
| `POST` | `/iclock/cdata?SN=...&table=OPERLOG` | Log operacional del dispositivo (log only) |
| `POST` | `/iclock/cdata?SN=...&table=ATTPHOTO` | Foto del marcaje (log only) |
| `GET` | `/iclock/getrequest?SN=...` | El dispositivo consulta comandos pendientes (cada ~10s) |
| `POST` | `/iclock/devicecmd?SN=...` | Confirmación de comando ejecutado por el dispositivo |
| `GET` | `/iclock/registry?SN=...` | Autoregistro del dispositivo al conectarse |

### Respuesta del handshake (`options=all`)
```
GET OPTION FROM:{SN}
ATTLOGStamp=None
OPERLOGStamp=9999
ATTPHOTOStamp=None
ErrorDelay=30
Delay=10
TransTimes=00:00;14:05
TransInterval=1
TransFlag=TransData AttLog OpLog EnrollUser
Realtime=1
Encrypt=None
```

### Formato de comandos en cola (`/getrequest`)
```
C:{CommandId}:DATA USER PIN={zkUserId}\tName={nombre}\tPassword=\tCard=\tRole={privilegio}\tStartTime=0\tEndTime=0\t
C:{CommandId}:ENROLL_FP PIN={zkUserId}\tFPIndex=1\tDuress=0\t
C:{CommandId}:DATA DELETE tablename=fingertmp PIN={zkUserId}\tFPIndex=255\t
C:{CommandId}:DATA DELETE tablename=userinfo PIN={zkUserId}\t
C:{CommandId}:DATA UPDATE tablename=fingertmp\tPIN={zkUserId}\tNo={idx}\tIndex={idx}\tValid=1\tDuress=0\tType=1\tMajorVer=9\tMinorVer=0\tFormat=0\tTemplate={base64}\t
```

---

## Funcionalidades disponibles

### Dashboard (`/`)
- Conteo de dispositivos activos / total
- Total de empleados registrados
- Marcajes del día (contador)
- Último marcaje recibido
- Tabla de últimos 10 marcajes del día con actualización en tiempo real

### Gestión de Empleados (`/Employee`)
- Listado con DataTables (paginado, filtrable, ordenable)
- Crear empleado con PIN (ZkUserId), nombre, departamento y privilegio
- Editar empleado desde modal AJAX
- Eliminar empleado (cascade a biométricos y logs)
- Validación de PIN único en servidor

### Gestión de Dispositivos (`/Device`)
- Listado en tarjetas
- Registrar nuevo dispositivo (IP, nombre, número de serie)
- Activar / desactivar dispositivo (afecta replicación y envío de comandos)
- Alerta de configuración con IP del servidor y puerto ADMS

### Asistencia (`/Attendance`)
- Tabla de últimas 500 marcajes con modo de verificación e in/out status
- Actualización en tiempo real vía SignalR (nuevas filas se insertan al tope con animación)
- Badge indicador de registros recibidos en vivo

### Enrolamiento Biométrico (`/Enrollment`)
- Listado de empleados con botón de acción por fila
- Selector de dispositivo destino
- Botón **Enrolar** — inicia el proceso en el dispositivo seleccionado
- Botón **Eliminar** — borra biométricos de BD y envía comandos de limpieza al dispositivo
- Modal con barra de progreso y estado actualizado en tiempo real vía SignalR
- Historial de los últimos 50 enrolamientos con estado y fechas

---

## Módulo de Enrolamiento

### Flujo completo (1 dedo — índice derecho)

```
[Usuario hace clic en "Enrolar" en la web]
        │
        ▼
POST /Enrollment/Start
  → Cancela enrolamientos activos del mismo empleado/dispositivo
  → Borra biométricos existentes (pizarra limpia)
  → Encola: DATA DELETE tablename=fingertmp PIN={zkId} FPIndex=255
  → Crea EnrollmentRequest (Status = Pending)
        │
        ▼  (hasta 5 segundos)
EnrollmentMonitor detecta Pending
  → Encola: C:{id}:DATA USER PIN={zkId} Name=...
  → Encola: C:{id+1}:ENROLL_FP PIN={zkId} FPIndex=1 [+3s offset]
  → Status = CommandSent
  → Notifica UI vía SignalR
        │
        ▼  (dispositivo hace GET /getrequest)
Dispositivo recibe ENROLL_FP
  → El dispositivo activa el lector
  → Usuario coloca el dedo índice derecho
        │
        ▼
Dispositivo POST /iclock/cdata?table=ENROLL_FP
  Body: PIN={zkId}\tFPIndex=1\tValid=1\tTemplate={Base64}\t...
  → Se guarda Biometric en BD (upsert)
  → Status = Completed
  → EnrolledAt = UtcNow
  → SignalR notifica "✅ Enrolamiento completo"
  → Se replica a todos los demás dispositivos activos (background)
```

### Eliminación de usuario

```
POST /Enrollment/DeleteUser/{employeeId}
  → Cancela enrolamientos activos
  → DELETE FROM Biometrics WHERE EmployeeId = {id}
  → Por cada dispositivo activo:
      Encola: DATA DELETE tablename=fingertmp PIN={zkId} FPIndex=255
      Encola: DATA DELETE tablename=userinfo  PIN={zkId}
```

> **Nota:** El identificador interno `employeeId` se usa para localizar al empleado en la BD. El comando enviado al dispositivo siempre usa `ZkUserId` (PIN), que es el identificador que el SenseFace 2A reconoce.

### Replicación a otros dispositivos

Cuando un enrolamiento se completa en un dispositivo, el servidor replica automáticamente los biométricos a todos los demás dispositivos activos:

```
Por cada dispositivo activo (excepto el de origen):
  Encola: DATA USER  (registrar perfil)
  Encola: DATA UPDATE tablename=fingertmp  (huella)
  Encola: DATA UPDATE tablename=biodata    (rostro, si aplica)
```

---

## Módulo de Asistencia

### Formato ATTLOG recibido del dispositivo

```
PIN\tFechaHora\tInOutStatus\tVerifyMode\tWorkCode\n
```

Ejemplo real:
```
001\t2026-04-29 08:15:00\t0\t15\t0\n
```

| Campo | Valor en el ejemplo | Significado |
|---|---|---|
| PIN | `001` | ZkUserId del empleado |
| FechaHora | `2026-04-29 08:15:00` | Momento del marcaje |
| InOutStatus | `0` | Entrada (CheckIn) |
| VerifyMode | `15` | Verificación facial |

> El PIN puede venir con metadatos adicionales (`"1 FPIndex=1 Duress=0"`). El servidor extrae solo el número antes del primer espacio.

---

## Gestión de Empleados y Dispositivos

### Parámetros de empleado enviados al dispositivo

Al enrolar o replicar, se envía a cada dispositivo:

```
DATA USER PIN={ZkUserId}\tName={Nombre}\tPassword=\tCard=\tRole={Privilege}\tStartTime=0\tEndTime=0\t
```

| Campo ADMS | Campo en BD | Valores |
|---|---|---|
| `PIN` | `ZkUserId` | Hasta 20 caracteres |
| `Name` | `Name` | Hasta 120 caracteres |
| `Role` | `Privilege` | `0` = Usuario, `14` = Admin |
| `StartTime` / `EndTime` | — | Fijo en `0` (sin restricción horaria) |

---

## Notificaciones en tiempo real (SignalR)

**Hub:** `/hubs/attendance`

| Evento | Datos | Cuándo se emite |
|---|---|---|
| `NewAttendance` | `AttLogDto` (id, pin, nombre, hora, modo, in/out, dispositivo) | Al guardar un nuevo ATTLOG |
| `EnrollmentStatus` | `{ requestId, status, notes }` | En cada transición de estado del enrolamiento |

La UI escucha ambos eventos en `site.js` mediante `window.sfHub.on(...)` con reconexión automática (`withAutomaticReconnect([0, 2000, 5000, 10000, 30000])`).

---

## Comportamiento del dispositivo al extraer información biométrica

Cuando el servidor envía el comando `ENROLL_FP` y el dispositivo captura la huella, el dispositivo hace `POST /iclock/cdata?table=ENROLL_FP` con el template en el body. El servidor maneja los siguientes escenarios:

### Campos tab-separados del body

```
PIN={zkId}\tFPIndex={n}\tValid={0|1}\tDuress={0|1}\tType={n}\tTemplate={Base64}\t
```

### Escenario 1 — Template con valor válido (caso normal)

```
PIN=001\tFPIndex=1\tValid=1\tDuress=0\tTemplate=AAAAABBB...==\t
```

**Comportamiento:** Se extrae el Base64, se hace upsert en la tabla `Biometrics`, se avanza el estado del enrolamiento a `Completed`, y se notifica la UI. El dispositivo recibe respuesta `HTTP 200 OK`.

### Escenario 2 — Campo Template ausente o cadena vacía

```
PIN=001\tFPIndex=1\tValid=0\t
```
o
```
PIN=001\tFPIndex=1\tTemplate=\t
```

**Comportamiento del servidor:**

```csharp
var templateB64 = fields.GetValueOrDefault("Template", string.Empty).Trim();

if (string.IsNullOrEmpty(templateB64))
{
    await resp.SendAsync("OK");
    return;  // ← Se descarta silenciosamente
}
```

- No se guarda ningún registro en `Biometrics`.
- No se avanza el estado del enrolamiento.
- El dispositivo recibe `HTTP 200 OK` igualmente.
- No se registra error ni alerta en los logs.
- **El enrolamiento queda en estado `CommandSent` esperando que el dispositivo reintente o el usuario repita la captura.**

### Escenario 3 — Campo `null` (clave inexistente en el body)

`ParseTabFields()` usa `GetValueOrDefault("Template", string.Empty)`, por lo que una clave ausente se trata como cadena vacía. **Comportamiento idéntico al Escenario 2.**

### Escenario 4 — Campo PIN ausente o vacío

```csharp
var pin = fields.GetValueOrDefault("PIN", string.Empty).Trim();

if (string.IsNullOrEmpty(pin))
{
    await resp.SendAsync("OK");
    return;
}
```

- Se descarta el template completo sin guardarlo.
- Respuesta `HTTP 200 OK` al dispositivo.

### Escenario 5 — PIN con metadatos adicionales

Algunos firmwares envían el PIN con información extra:
```
PIN=001 FPIndex=1 Duress=0\t...
```

El servidor extrae solo el segmento antes del primer espacio:
```csharp
var rawPin = cols[0].Trim();
var pin    = rawPin.Contains(' ') ? rawPin[..rawPin.IndexOf(' ')] : rawPin;
```

### Escenario 6 — Empleado no existe en BD para ese PIN

```csharp
var emp = await db.Employees.FirstOrDefaultAsync(e => e.ZkUserId == pin, ct);

if (emp is null)
{
    _logger.LogWarning("Template recibido para PIN={PIN} pero no existe en BD", pin);
    await resp.SendAsync("OK");
    return;
}
```

- Se registra advertencia en el log.
- No se guarda template.
- El enrolamiento no avanza.
- Respuesta `HTTP 200 OK` al dispositivo.

### Resumen de comportamiento por escenario

| Escenario | Template guardado | Estado avanza | Log | Respuesta |
|---|---|---|---|---|
| Template Base64 válido | ✅ Upsert en BD | ✅ Completed | Info | 200 OK |
| Template cadena vacía | ❌ | ❌ | Sin log | 200 OK |
| Campo Template ausente (null) | ❌ | ❌ | Sin log | 200 OK |
| PIN ausente o vacío | ❌ | ❌ | Sin log | 200 OK |
| PIN no existe en BD | ❌ | ❌ | Warning | 200 OK |
| PIN con metadatos | ✅ (PIN extraído) | ✅ | Info | 200 OK |

> El servidor responde siempre `200 OK` independientemente del resultado, siguiendo el protocolo ADMS que espera `OK` como confirmación de recepción. La lógica de reintento es responsabilidad del dispositivo.

---

## Configuración

### `appsettings.json`

```json
{
  "ConnectionStrings": {
    "Default": "Server=localhost;Database=SenseFaceDB2;User Id=sa;Password=12345678;TrustServerCertificate=True;"
  },
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning",
      "Microsoft.EntityFrameworkCore.Database.Command": "Warning",
      "SenseFace": "Debug"
    }
  }
}
```

### Puertos

| Puerto | Servicio |
|---|---|
| `5000` | UI web + API + SignalR (Kestrel) |
| `8080` | Servidor ADMS TCP (comunicación con el dispositivo) |

### Configuración del dispositivo SenseFace 2A

En el menú del equipo configurar:
- **Server Address:** `10.8.12.67` (IP del servidor)
- **Server Port:** `8080`
- **Protocol:** ADMS

---

## Cómo ejecutar

### Requisitos

- .NET 8 SDK
- SQL Server (local o remoto)
- Dispositivo ZKTeco SenseFace 2A en la misma red

### Pasos

```bash
# 1. Restaurar dependencias
dotnet restore

# 2. Ejecutar migraciones (se aplican automáticamente al iniciar)
#    O manualmente:
dotnet ef database update --project SenseFace.Infrastructure --startup-project SenseFace.Web

# 3. Iniciar la aplicación web
cd SenseFace.Web
dotnet run
```

La aplicación aplica migraciones pendientes automáticamente al arrancar (`Database.Migrate()` en `ApplyMigrations()`).

Acceder en el navegador: `http://localhost:5000`

---

## Endpoints API REST

Base URL: `http://localhost:5000/api`

| Método | Ruta | Descripción |
|---|---|---|
| `GET` | `/api/attendance/today` | Marcajes del día actual |
| `GET` | `/api/devices` | Lista de dispositivos registrados |
| `POST` | `/api/devices` | Registrar nuevo dispositivo |

---

## Estructura de carpetas

```
Sistema SenseFace 2a/
├── SenseFace.Domain/
│   ├── Entities/           # Device, Employee, Biometric, AttendanceLog,
│   │                       # EnrollmentRequest, DeviceCommandQueue
│   ├── DTOs/               # AttLogDto
│   └── Interfaces/         # IAttendanceService, IAttendanceNotifier,
│                           # IEnrollmentNotifier
│
├── SenseFace.Infrastructure/
│   ├── Persistence/        # AppDbContext, AppDbContextFactory
│   ├── Migrations/         # InitialCreate, AddEnrollmentAndCommandQueue
│   └── Extensions/         # InfrastructureExtensions (AddInfrastructure, ApplyMigrations)
│
├── SenseFace.Services/
│   ├── AttendanceService.cs
│   ├── Enrollment/
│   │   ├── EnrollmentService.cs   # State machine + comandos ADMS
│   │   └── EnrollmentMonitor.cs   # BackgroundService polling cada 5s
│   └── Extensions/
│       └── ServicesExtensions.cs
│
├── SenseFace.AdmsServer/
│   └── AdmsHttpServer.cs    # TcpListener :8080, protocolo ADMS completo
│
├── SenseFace.Web/
│   ├── Controllers/         # Home, Attendance, Employee, Device, Enrollment
│   ├── Views/               # Dashboard, Asistencia, Empleados, Dispositivos, Enrolamiento
│   ├── Hubs/                # AttendanceHub (SignalR)
│   ├── Notifications/       # SignalRNotifier, EnrollmentNotifier
│   ├── wwwroot/             # Bootstrap 5, DataTables, site.js, site.css
│   ├── AdmsBackgroundService.cs
│   └── Program.cs
│
├── SenseFace.Api/           # REST API independiente
├── SenseFace.Host/          # Host consolidado (API + ADMS)
├── SenseFace.Tests/         # Pruebas unitarias
└── README.md
```

---

## Tecnologías utilizadas

| Tecnología | Versión | Uso |
|---|---|---|
| .NET / ASP.NET Core | 8.0 | Framework principal |
| Entity Framework Core | 8.x | ORM + migraciones |
| SQL Server | 2019+ | Base de datos |
| SignalR | 8.0 | Notificaciones en tiempo real |
| Bootstrap | 5.3.3 | UI |
| DataTables.net | 1.13.8 | Tablas interactivas |
| Bootstrap Icons | 1.11.3 | Iconografía |
| jQuery | 3.7.1 | AJAX y manipulación DOM |
| ZKTeco ADMS | HTTP/1.1 TCP | Protocolo del dispositivo biométrico |
