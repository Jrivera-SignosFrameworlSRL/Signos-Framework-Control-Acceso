# Signos Control Asistencia

Sistema de gestión de asistencia y enrolamiento biométrico para dispositivos **ZKTeco SenseFace 2A**, desarrollado en **.NET 8** con ASP.NET Core MVC. Comunicación exclusiva vía protocolo **ADMS HTTP** sobre TCP — sin dependencia de `zkemkeeper.dll`.

---

## Índice

- [Arquitectura](#arquitectura)
- [Proyectos de la solución](#proyectos-de-la-solución)
- [Base de datos](#base-de-datos)
- [Protocolo ADMS](#protocolo-adms)
- [Funcionalidades](#funcionalidades)
- [Módulo de Enrolamiento](#módulo-de-enrolamiento)
- [Módulo de Asistencia](#módulo-de-asistencia)
- [Notificaciones en tiempo real SignalR](#notificaciones-en-tiempo-real-signalr)
- [Configuración](#configuración)
- [Cómo ejecutar](#cómo-ejecutar)
- [Endpoints web](#endpoints-web)
- [Estructura de carpetas](#estructura-de-carpetas)
- [Tecnologías utilizadas](#tecnologías-utilizadas)

---

## Arquitectura

```
┌─────────────────────────────────────────────────────┐
│               SenseFace 2A (dispositivo)             │
│  IP: 10.8.12.68  —  ADMS HTTP sobre TCP             │
└──────────────────────┬──────────────────────────────┘
                       │  TCP :8080 (ADMS)
┌──────────────────────▼──────────────────────────────┐
│         Signos Control Asistencia (servidor)         │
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
│  │   AppDbContext → SQL Server SignosControlAsistencia │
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
| `SenseFace.Web` | ASP.NET Core MVC | UI web + host del servidor ADMS (**punto de entrada principal**) |
| `SenseFace.Api` | ASP.NET Core Web API | REST API independiente (legado) |
| `SenseFace.Host` | ASP.NET Core | Host consolidado (legado) |
| `SenseFace.Tests` | xUnit | Pruebas unitarias |

> En producción solo se publica `SenseFace.Web` — ya incorpora ADMS, SignalR, MVC y lógica de negocio en un único proceso.

---

## Base de datos

**SQL Server** — Base de datos: `SignosControlAsistencia`

Las migraciones se aplican automáticamente al arrancar (`ApplyMigrations()` en `Program.cs`).

### Tablas

#### `Devices`
| Columna | Tipo | Descripción |
|---|---|---|
| `Id` | int PK | Identificador interno |
| `Name` | nvarchar(100) | Nombre descriptivo del equipo |
| `IpAddress` | nvarchar(45) unique | Dirección IP del dispositivo |
| `Port` | int | Puerto de comunicación (por defecto 4370) |
| `SerialNumber` | nvarchar(50) unique | Número de serie ZKTeco |
| `IsActive` | bit | Activo/inactivo — afecta envío de comandos |
| `IsEnrolmentMaster` | bit | Solo uno puede ser maestro; dispositivo preseleccionado al enrolar |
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

#### `EmployeeDevices`
Tabla de relación muchos-a-muchos entre empleados y dispositivos. Fuente de verdad de "en qué equipos vive cada empleado".

| Columna | Tipo | Descripción |
|---|---|---|
| `Id` | int PK | Identificador interno |
| `EmployeeId` | int FK | Relación con `Employees` (cascade delete) |
| `DeviceId` | int FK | Relación con `Devices` (cascade delete) |
| `LinkedAt` | datetime2 | Cuándo se estableció el vínculo |
| `LinkSource` | nvarchar(20) | `"Enrollment"` o `"Share"` |

> Índice único compuesto `(EmployeeId, DeviceId)` — un empleado no puede estar dos veces en el mismo equipo.

#### `AttendanceLogs`
| Columna | Tipo | Descripción |
|---|---|---|
| `Id` | bigint PK | Identificador |
| `EmployeeId` | int FK | Relación con `Employees` (SetNull) |
| `DeviceId` | int FK | Relación con `Devices` (SetNull) |
| `ZkUserId` | nvarchar(20) | PIN raw recibido del dispositivo |
| `PunchTime` | datetime2 | Fecha/hora del marcaje |
| `VerifyMode` | int | `0`=Contraseña, `1`=Huella, `3`=Tarjeta, `15`=Rostro |
| `ReceivedAt` | datetime2 | Fecha en que el servidor recibió el registro |

#### `EnrollmentRequests`
| Columna | Tipo | Descripción |
|---|---|---|
| `Id` | int PK | Identificador |
| `EmployeeId` | int FK | Empleado (cascade delete) |
| `EmployeeName` | nvarchar(120) | Nombre en el momento de la solicitud |
| `DeviceSerial` | nvarchar(50) | Dispositivo donde se captura la huella |
| `Status` | int | Ver estados abajo |
| `RequestedAt` | datetime2 | Cuándo se solicitó |
| `EnrolledAt` | datetime2? | Cuándo se completó |
| `Notes` | nvarchar(500) | Mensaje de estado visible al usuario |

**Estados de enrolamiento:**

| Valor | Nombre | Descripción |
|---|---|---|
| 0 | `Pending` | Solicitud creada, esperando que el monitor procese |
| 1 | `CommandSent` | Comandos enviados al dispositivo |
| 2 | `WaitingBiometrics` | Reservado |
| 3 | `Completed` | Huella registrada con éxito |
| 4 | `Failed` | Timeout o error durante el proceso |
| 5 | `Cancelled` | Cancelado por el usuario o por nueva solicitud |

#### `DeviceCommandQueue`
| Columna | Tipo | Descripción |
|---|---|---|
| `Id` | int PK | Identificador interno |
| `CommandId` | int | ID secuencial que el dispositivo usa para confirmar (ACK) |
| `DeviceSerial` | nvarchar(50) | Dispositivo destino |
| `CommandType` | nvarchar(50) | Tipo de comando ADMS (`DATA USER`, `ENROLL_FP`, etc.) |
| `Payload` | nvarchar(max) | Payload completo con prefijo `C:{CommandId}:...` |
| `Status` | int | `0`=Pending, `1`=Sent, `2`=Acknowledged, `3`=Failed |
| `CreatedAt` | datetime2 | Con soporte para `offsetSeconds` (retraso programado) |
| `SentAt` | datetime2? | Cuándo fue enviado al dispositivo |

---

## Protocolo ADMS

El SenseFace 2A **no usa zkemkeeper.dll**. Comunica exclusivamente vía **HTTP/1.1 sobre TCP crudo** (TcpListener, no HttpListener estándar). El dispositivo inicia cada conexión y la cierra al terminar.

### Endpoints implementados

| Método | Ruta | Descripción |
|---|---|---|
| `GET` | `/iclock/cdata?SN=...&options=all` | Handshake inicial — el servidor devuelve parámetros de configuración |
| `POST` | `/iclock/cdata?SN=...&table=ATTLOG` | Registros de asistencia en texto tab-separado |
| `POST` | `/iclock/cdata?SN=...&table=ENROLL_FP` | Template de huella dactilar durante enrolamiento |
| `POST` | `/iclock/cdata?SN=...&table=FACE` | Template facial durante enrolamiento |
| `POST` | `/iclock/cdata?SN=...&table=BIODATA` | Template biométrico genérico |
| `POST` | `/iclock/cdata?SN=...&table=OPERLOG` | Log operacional / respuesta a DATA QUERY |
| `POST` | `/iclock/cdata?SN=...&table=USERINFO` | Sincronización de perfil (log only) |
| `POST` | `/iclock/cdata?SN=...&table=ATTPHOTO` | Foto del marcaje (log only) |
| `GET` | `/iclock/getrequest?SN=...` | El dispositivo consulta comandos pendientes (cada ~10s) |
| `POST` | `/iclock/devicecmd?SN=...` | Confirmación de comando ejecutado por el dispositivo (ACK) |
| `GET` | `/iclock/registry?SN=...` | Autoregistro del dispositivo al conectarse |

### Comandos ADMS soportados

| Comando | Payload (TAB = `\t`) | Propósito |
|---|---|---|
| `DATA USER` | `C:{id}:DATA USER PIN=\tName=\tPassword=\tCard=\tRole=\tStartTime=0\tEndTime=0\t` | Registra/actualiza perfil en el equipo |
| `ENROLL_FP` | `C:{id}:ENROLL_FP PIN=\tFID=\tDuress=0\t` | Activa pantalla de captura de huella |
| `DATA QUERY FINGERTMP` | `C:{id}:DATA QUERY FINGERTMP PIN=\tFID=` | Solicita templates almacenados del usuario |
| `DATA UPDATE fingertmp` | `C:{id}:DATA UPDATE fingertmp\tPIN=\tFID=\tSize=\tValid=1\tTMP=` | Inserta huella en el equipo (replicación) |
| `DATA DELETE userinfo` | `C:{id}:DATA DELETE userinfo PIN=\t` | Elimina usuario completo (perfil + huellas) del equipo |

---

## Funcionalidades

### Dashboard (`/`)
- Contadores: dispositivos activos, total de empleados, marcajes del día, último marcaje
- Tabla de últimos 10 marcajes del día con actualización en tiempo real vía SignalR

### Gestión de Empleados (`/Employee`)
- Listado paginado con DataTables (filtrable, ordenable)
- Crear empleado: PIN (ZkUserId), nombre, departamento, privilegio
- Editar empleado desde modal AJAX
- Eliminar empleado (cascade a Biometrics, EnrollmentRequests y EmployeeDevices)
- Validación de PIN único en servidor

### Gestión de Dispositivos (`/Device`)
- Listado en tarjetas con estado activo/inactivo
- Registrar nuevo dispositivo (nombre, IP, puerto, número de serie)
- **Editar** dispositivo desde el mismo modal
- **Eliminar** dispositivo (limpia comandos en cola; AttendanceLogs quedan con DeviceId=null)
- Activar / Desactivar dispositivo
- **Marcar como Maestro** — dispositivo preseleccionado para enrolamiento (badge `★ Maestro`)

### Historial de Asistencia (`/Attendance`)
- Filtros: rango de fechas (por defecto últimos 7 días) y empleado
- Carga AJAX vía DataTables (hasta 1000 registros por consulta)
- **Exportar CSV** con BOM UTF-8 respetando los filtros activos
- Actualización en tiempo real vía SignalR (nuevas marcas se insertan sin recargar)

### Enrolamiento Biométrico (`/Enrollment`)
- Layout 80/20: tabla de empleados (izquierda) y panel "Compartir con" (derecha)
- **Panel dispositivo maestro** (solo lectura): muestra nombre, SN e IP del equipo maestro
- Si no hay maestro configurado, alerta y botones deshabilitados
- **Columna Dispositivos**: badges con el nombre de cada equipo donde está el empleado; botón **×** por badge para desvincular de ese equipo individualmente
- Botón **Agregar huella** (incremental) — no destruye huellas previas
- Botón **Eliminar** — borra el empleado del sistema y envía `DATA DELETE userinfo` a todos los equipos activos
- **Panel Compartir**: checkboxes por dispositivo, envío paralelo a múltiples equipos
- Modal de progreso con barra animada y estado en tiempo real (SignalR)
- Historial de los últimos 50 enrolamientos con estado y fechas

---

## Módulo de Enrolamiento

### Flujo "Agregar huella" (incremental)

```
[Clic en "Agregar huella" en la web]
        │
        ▼
POST /Enrollment/Start
  → Cancela enrolamientos activos del mismo empleado/dispositivo
  → Crea EnrollmentRequest (Status = Pending)
  → NO borra huellas existentes
        │
        ▼  (hasta 5 segundos)
EnrollmentMonitor detecta Pending
  → Determina nextFid = max(FingerIndex) + 1  (o 0 si sin huellas)
  → Encola: DATA USER PIN={zkId} Name=...
  → Encola: ENROLL_FP PIN={zkId} FID={nextFid} [offset +2s]
  → Encola: DATA QUERY FINGERTMP PIN={zkId} FID={nextFid}
  → Status = CommandSent
  → Notifica UI vía SignalR
        │
        ▼  (dispositivo hace GET /getrequest)
Dispositivo recibe DATA USER → ENROLL_FP → activa pantalla de captura
  → Usuario coloca el dedo en el lector
        │
        ▼  (cada 20s)
EnrollmentMonitor reenvía DATA QUERY FINGERTMP
  → Cuando count(Biometrics) > snapshot inicial → Status = Completed
  → Upsert en EmployeeDevices (vínculo empleado ↔ dispositivo)
  → SignalR notifica "Enrolamiento completado"
  → Timeout a los 60s sin nueva huella → Status = Failed
```

### Eliminación de usuario (`/Enrollment/DeleteUser/{id}`)

```
→ Por cada dispositivo activo:
    Encola: DATA DELETE userinfo PIN={zkId}  (borra perfil + huellas del equipo)
→ Elimina Employee de BD
→ Cascade: Biometrics, EnrollmentRequests, EmployeeDevices
→ AttendanceLogs quedan con EmployeeId=null (historial preservado)
```

### Desvinculación de un solo dispositivo (`/Enrollment/RemoveFromDevice`)

```
→ Encola: DATA DELETE userinfo PIN={zkId}  (solo al dispositivo seleccionado)
→ Elimina fila de EmployeeDevices para ese (employeeId, deviceId)
→ No toca Biometrics ni otros dispositivos
```

### Replicación a dispositivos (`/Enrollment/Share`)

```
Por cada empleado seleccionado y cada dispositivo destino:
  → Encola: DATA USER  (registrar perfil)
  → Encola: DATA UPDATE fingertmp  (una por cada huella almacenada, offset +2s)
  → Upsert en EmployeeDevices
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

| Campo | Valor | Significado |
|---|---|---|
| PIN | `001` | ZkUserId del empleado |
| FechaHora | `2026-04-29 08:15:00` | Momento del marcaje |
| InOutStatus | `0` | Entrada (solo en el protocolo del dispositivo; no se almacena en BD) |
| VerifyMode | `15` | Verificación facial |

> El PIN puede venir con metadatos adicionales (`"1 FPIndex=1 Duress=0"`). El servidor extrae solo el número antes del primer espacio.

---

## Notificaciones en tiempo real (SignalR)

**Hub:** `/hubs/attendance`

| Evento | Payload | Cuándo se emite | Pantalla |
|---|---|---|---|
| `NewAttendance` | `AttLogDto` (id, pin, nombre, hora, modo, dispositivo) | Al guardar nuevo ATTLOG | Dashboard, Asistencia |
| `EnrollmentStatus` | `{ requestId, status, notes }` | En cada transición del enrolamiento | Enrolamiento |
| `BiometricsUpdated` | `{ employeeId, biometricsCount }` | Cuando suben o bajan los biométricos de un empleado | Enrolamiento |
| `AdmsLog` | `{ message }` | Actividad del servidor ADMS | (consola interna) |

La UI escucha en `site.js` mediante `window.sfHub.on(...)` con reconexión automática (`withAutomaticReconnect([0, 2000, 5000, 10000, 30000])`).

---

## Configuración

### `SenseFace.Web/appsettings.json`

```json
{
  "ConnectionStrings": {
    "Default": "Server=localhost;Database=SignosControlAsistencia;User Id=sa;Password=12345678;TrustServerCertificate=True;"
  },
  "Serilog": {
    "MinimumLevel": {
      "Default": "Information",
      "Override": {
        "Microsoft.AspNetCore": "Warning",
        "Microsoft.EntityFrameworkCore.Database.Command": "Warning",
        "SenseFace": "Debug"
      }
    }
  }
}
```

### Puertos

| Puerto | Servicio | Dónde se configura |
|---|---|---|
| `5000` (dev) | UI web + SignalR (Kestrel) | `Properties/launchSettings.json` o `appsettings.json` sección `Kestrel` |
| `8080` | Servidor ADMS TCP | `AdmsBackgroundService.cs` línea `port: 8080` |

### Logs

Ubicación: `bin/Debug/net8.0/logs/` (o junto al ejecutable en producción)

| Archivo | Contenido |
|---|---|
| `senseface-YYYYMMDD.log` | Log general del sistema |
| `adms-YYYYMMDD.log` | Solo tráfico ADMS del dispositivo |
| `FINGERTMP_*.txt` | Snapshot de respuesta DATA QUERY FINGERTMP |
| `USERINFO_*.txt` | Snapshot de respuesta DATA QUERY USERINFO |

### Configuración del dispositivo SenseFace 2A

En el menú del equipo: `Comm. Setting → Cloud Server Setting`

| Parámetro | Valor |
|---|---|
| Server IP | IP del servidor (ej. `10.8.12.67`) |
| Server Port | `8080` |
| Enable Domain Name | OFF |
| HTTPS | OFF |
| Heartbeat | `10` segundos |

---

## Cómo ejecutar

### Requisitos

- .NET 8 SDK
- SQL Server (Express o superior)
- Dispositivo ZKTeco SenseFace 2A en la misma red

### Pasos

```powershell
# 1. Restaurar dependencias
dotnet restore

# 2. Iniciar la aplicación (las migraciones se aplican automáticamente)
cd SenseFace.Web
dotnet run
```

### Migraciones manuales (si se requiere)

```powershell
dotnet ef database update --project SenseFace.Infrastructure --startup-project SenseFace.Web
```

### Publicar para producción

```powershell
dotnet publish SenseFace.Web -c Release -r win-x64 --self-contained false -o C:\SignosControlAsistencia
```

Ver `docs/Plan-Instalacion.md` para el proceso completo de instalación en servidor con NSSM o IIS.

---

## Endpoints web

Base URL: `http://localhost:5000`

| Método | Ruta | Descripción |
|---|---|---|
| `GET` | `/` | Dashboard |
| `GET` | `/Attendance` | Historial de asistencia |
| `GET` | `/Attendance/GetJson` | JSON filtrado (from, to, employeeId) |
| `GET` | `/Attendance/ExportCsv` | CSV exportado con los filtros activos |
| `GET` | `/Employee` | Listado de empleados |
| `POST` | `/Employee/Create` | Crear empleado |
| `POST` | `/Employee/Edit/{id}` | Editar empleado |
| `POST` | `/Employee/Delete/{id}` | Eliminar empleado |
| `GET` | `/Device` | Listado de dispositivos |
| `POST` | `/Device/Create` | Registrar dispositivo |
| `GET` | `/Device/Get/{id}` | Obtener datos de un dispositivo (JSON) |
| `POST` | `/Device/Update/{id}` | Editar dispositivo |
| `POST` | `/Device/Delete/{id}` | Eliminar dispositivo |
| `POST` | `/Device/Toggle/{id}` | Activar/desactivar dispositivo |
| `POST` | `/Device/SetMaster/{id}` | Marcar como dispositivo maestro |
| `GET` | `/Enrollment` | Pantalla de enrolamiento |
| `POST` | `/Enrollment/Start` | Iniciar captura de huella |
| `GET` | `/Enrollment/Status/{id}` | Estado de un enrolamiento (polling fallback) |
| `POST` | `/Enrollment/Cancel/{id}` | Cancelar enrolamiento |
| `POST` | `/Enrollment/DeleteUser/{id}` | Eliminar empleado del sistema y todos los equipos |
| `POST` | `/Enrollment/RemoveFromDevice` | Quitar empleado de un solo dispositivo |
| `POST` | `/Enrollment/Share` | Compartir empleados con dispositivos destino |
| `GET` | `/Enrollment/History` | Últimos 50 enrolamientos |

---

## Estructura de carpetas

```
Sistema SenseFace 2a/
├── SenseFace.Domain/
│   ├── Entities/           # Device, Employee, Biometric, AttendanceLog,
│   │                       # EnrollmentRequest, DeviceCommandQueue, EmployeeDevice
│   ├── DTOs/               # AttLogDto
│   └── Interfaces/         # IAttendanceService, IAttendanceNotifier,
│                           # IEnrollmentNotifier, IAdmsEventBus
│
├── SenseFace.Infrastructure/
│   ├── Persistence/        # AppDbContext, AppDbContextFactory
│   ├── Migrations/         # InitialCreate, AddEnrollmentAndCommandQueue,
│   │                       # AddIsEnrolmentMaster, RemoveInOutStatus, AddEmployeeDevices
│   └── Extensions/         # InfrastructureExtensions (AddInfrastructure, ApplyMigrations)
│
├── SenseFace.Services/
│   ├── AttendanceService.cs
│   ├── Enrollment/
│   │   ├── EnrollmentService.cs   # Comandos ADMS + UpsertEmployeeDevice + RemoveFromDevice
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
│   ├── Models/              # DeviceFormModel, EmployeeFormModel, DashboardViewModel
│   ├── wwwroot/             # Bootstrap 5, DataTables, site.js, site.css
│   ├── AdmsBackgroundService.cs
│   └── Program.cs
│
├── SenseFace.Api/           # REST API independiente (legado)
├── SenseFace.Host/          # Host consolidado (legado)
├── SenseFace.Tests/         # Pruebas unitarias
├── docs/
│   └── Plan-Instalacion.md  # Manual de instalación en servidor de producción
└── README.md
```

---

## Tecnologías utilizadas

| Tecnología | Versión | Uso |
|---|---|---|
| .NET / ASP.NET Core | 8.0 | Framework principal |
| Entity Framework Core | 8.x | ORM + migraciones automáticas |
| SQL Server | 2019+ | Base de datos principal |
| SignalR | 8.0 | Notificaciones en tiempo real |
| Serilog | — | Logging estructurado con archivos rotativos |
| Bootstrap | 5.3.3 | UI responsiva |
| DataTables.net | 1.13.8 | Tablas interactivas con paginado y búsqueda |
| Bootstrap Icons | 1.11.3 | Iconografía |
| jQuery | 3.7.1 | AJAX y manipulación DOM |
| NSSM | 2.24 | Servicio Windows en producción |
| ZKTeco ADMS | HTTP/1.1 TCP | Protocolo del dispositivo biométrico |
