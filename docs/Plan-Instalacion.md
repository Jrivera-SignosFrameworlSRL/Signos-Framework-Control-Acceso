# Plan de Instalación — Signos Control Asistencia en Servidor de Producción

## Contexto

El sistema actual corre en modo desarrollo desde Visual Studio / `dotnet run` en la PC del desarrollador. Para llevarlo a producción (servidor Windows que el cliente deja prendido 24/7) hace falta:

- Publicar la aplicación como binario autocontenido (no depender del SDK ni de VS).
- Aprovisionar SQL Server (no LocalDB) para que sobreviva reinicios y permita backups.
- Convertirlo en servicio de Windows (NSSM) para que arranque solo y se reinicie ante fallos.
- Abrir los puertos 5000 (web) y 8080 (ADMS) en el firewall.
- Configurar los SenseFace 2A para que apunten al servidor.

El resultado esperado: el servidor enciende → el servicio levanta solo → los empleados marcan en los equipos → la asistencia aparece en la web sin intervención manual.

---

## Cambios

### #0 — Migración de la BD existente (solo si vienes de `SenseFaceDB2`)

Si ya hay una BD `SenseFaceDB2` con datos de prueba/producción:

```sql
-- Conéctate como sa en SSMS y ejecuta:
ALTER DATABASE SenseFaceDB2 MODIFY NAME = SignosControlAsistencia;
```

O si prefieres empezar limpio: deja `appsettings.json` con la nueva BD; al primer arranque, `ApplyMigrations()` la crea vacía. La vieja `SenseFaceDB2` queda huérfana y la puedes borrar después con `DROP DATABASE SenseFaceDB2`.

### #1 — Documento maestro `docs/Manual-Instalacion.md`

Manual paso a paso que el técnico de campo seguirá. Estructura:

**0. Resumen de arquitectura (1 página)**
   - Diagrama: SenseFace 2A (hardware) → puerto 8080 (ADMS HTTP) → Signos Control Asistencia → SQL Server
   - Puertos: 5000 (UI web), 8080 (ADMS push del dispositivo)
   - Componentes a instalar: SQL Server, .NET 8 Runtime, NSSM, Signos Control Asistencia publicado

**1. Prerrequisitos del servidor**
   - Windows Server 2019/2022 o Windows 10/11 Pro
   - 4 GB RAM mínimo, 20 GB disco libre
   - IP fija en la red local (ej. 10.8.12.67)
   - Cuenta administrador local
   - Acceso a internet para descargar instaladores (o llevarlos en USB)

**2. Instalación de SQL Server**
   - Descargar SQL Server 2022 Express (gratis): `https://www.microsoft.com/sql-server/sql-server-downloads`
   - Tipo de instalación: **Custom → Mixed Mode authentication**
   - Usuario `sa` con contraseña fuerte (ej. la que ya usa el equipo: `12345678`, o cambiarla y actualizar `appsettings.json`)
   - Habilitar TCP/IP en SQL Server Configuration Manager → reiniciar servicio `SQL Server (MSSQLSERVER)` o `(SQLEXPRESS)`
   - Verificar conexión con SSMS (SQL Server Management Studio): `localhost` + sa
   - Nota: si la instancia es `SQLEXPRESS`, ajustar la cadena de conexión a `Server=localhost\SQLEXPRESS;...`

**3. Instalación del runtime .NET 8**
   - Descargar **ASP.NET Core Runtime 8.0** (Hosting Bundle): `https://dotnet.microsoft.com/download/dotnet/8.0`
   - Instalar y reiniciar
   - Verificar: `dotnet --list-runtimes` debe mostrar `Microsoft.AspNetCore.App 8.0.x`

**4. Publicación del proyecto (en máquina de desarrollo)**
   ```powershell
   cd "C:\...\Sistema SenseFace 2a"
   dotnet publish SenseFace.Web -c Release -r win-x64 --self-contained false -o C:\publish\SignosControlAsistencia
   ```
   - Comprimir `C:\publish\SignosControlAsistencia` en un .zip y copiarlo al servidor en `C:\SignosControlAsistencia\`
   - Ajustar `C:\SignosControlAsistencia\appsettings.json` con la cadena de conexión real del servidor
   - Crear (si no existe) la carpeta `C:\SignosControlAsistencia\logs\` con permisos de escritura para `LOCAL SERVICE` o la cuenta del servicio

**5. Primera ejecución manual (smoke test)**
   - Desde PowerShell elevado: `cd C:\SignosControlAsistencia; .\SignosControlAsistencia.exe`
   - Verificar en logs: `Now listening on: http://0.0.0.0:5000`
   - `ApplyMigrations()` crea la BD `SignosControlAsistencia` automáticamente al primer arranque (línea 56 de `Program.cs`)
   - Abrir navegador en `http://localhost:5000` → debe cargar el dashboard
   - Detener con `Ctrl+C`

**6. Instalación como servicio Windows con NSSM**
   - Descargar NSSM: `https://nssm.cc/release/nssm-2.24.zip`
   - Extraer `nssm.exe` a `C:\SignosControlAsistencia\`
   - Desde PowerShell elevado:
     ```powershell
     C:\SignosControlAsistencia\nssm.exe install SignosControlAsistencia "C:\SignosControlAsistencia\SignosControlAsistencia.exe"
     C:\SignosControlAsistencia\nssm.exe set SignosControlAsistencia AppDirectory "C:\SignosControlAsistencia"
     C:\SignosControlAsistencia\nssm.exe set SignosControlAsistencia DisplayName "Signos SenseFace 2A"
     C:\SignosControlAsistencia\nssm.exe set SignosControlAsistencia Description "Sistema de control de asistencia biométrica"
     C:\SignosControlAsistencia\nssm.exe set SignosControlAsistencia Start SERVICE_AUTO_START
     C:\SignosControlAsistencia\nssm.exe set SignosControlAsistencia AppStdout "C:\SignosControlAsistencia\logs\service-stdout.log"
     C:\SignosControlAsistencia\nssm.exe set SignosControlAsistencia AppStderr "C:\SignosControlAsistencia\logs\service-stderr.log"
     Start-Service SignosControlAsistencia
     ```
   - Verificar: `Get-Service SignosControlAsistencia` → Status = Running
   - El servicio se reinicia automáticamente si crashea (default NSSM)

**7. Configuración del firewall**
   ```powershell
   New-NetFirewallRule -DisplayName "SignosAsistencia Web 5000"  -Direction Inbound -Protocol TCP -LocalPort 5000 -Action Allow
   New-NetFirewallRule -DisplayName "SignosAsistencia ADMS 8080" -Direction Inbound -Protocol TCP -LocalPort 8080 -Action Allow
   ```
   - El puerto 5000 es para que los usuarios accedan a la UI desde la red.
   - El puerto 8080 es **crítico**: los SenseFace 2A hacen POST a este puerto. Si está cerrado, no hay marcaciones ni enrolamiento.

**8. Configuración de los dispositivos SenseFace 2A**
   - En el menú del equipo: `Comm. Setting → Cloud Server Setting`
   - **Server IP** = IP del servidor (ej. 10.8.12.67)
   - **Server Port** = 8080
   - **Enable Domain Name** = OFF
   - **HTTPS** = OFF
   - **Heartbeat** = 10 (segundos)
   - Guardar y reiniciar el equipo
   - Verificar en la web del servidor (`http://10.8.12.67:5000/Device`) que el dispositivo aparece y empieza a marcar

**9. Acceso desde otras PCs de la red**
   - Cualquier navegador en la LAN: `http://<IP-del-servidor>:5000`
   - Recomendable agregar un acceso directo en escritorios del personal de RRHH

**10. Backups y mantenimiento**
   - SQL Server: tarea programada con SQL Agent o script T-SQL diario (`BACKUP DATABASE SignosControlAsistencia TO DISK = 'D:\Backups\SignosControlAsistencia.bak'`)
   - Logs: rotación automática diaria, retención 30 días (ya configurado en `Program.cs`)
   - Carpeta `logs\FINGERTMP_*.txt` y `USERINFO_*.txt`: limpiar manualmente cada 6 meses

**11. Diagnóstico — qué hacer si...**
   | Síntoma | Dónde mirar | Causa común |
   |---|---|---|
   | La web no abre | `Get-Service SignosControlAsistencia` | Servicio detenido o falla SQL |
   | Servicio no arranca | `logs\service-stderr.log` | Cadena de conexión mal, SQL apagado |
   | Equipos no marcan | `logs\adms-YYYYMMDD.log` (vacío = no llega tráfico) | Puerto 8080 cerrado o IP del servidor mal configurada en el equipo |
   | "Invalid column name X" | Logs SQL | Migración pendiente — ejecutar `ApplyMigrations` o `dotnet ef database update` |
   | Web carga pero no hay datos | SSMS: `SELECT COUNT(*) FROM AttendanceLogs` | BD recién creada o filtro de fechas mal |

**12. Actualizaciones futuras**
   - Detener servicio: `Stop-Service SignosControlAsistencia`
   - Hacer backup de BD
   - Reemplazar archivos en `C:\SignosControlAsistencia\` con los nuevos publicados (preservar `appsettings.json` y `logs\`)
   - Iniciar servicio: `Start-Service SignosControlAsistencia`
   - Las migraciones EF se aplican solas en el primer arranque

### #2 — Script `docs/publish.ps1`

Automatiza el paso 4 desde la PC de desarrollo:

```powershell
param([string]$OutDir = "C:\publish\SignosControlAsistencia")
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot\..
dotnet publish SenseFace.Web -c Release -r win-x64 --self-contained false -o $OutDir
Compress-Archive -Path "$OutDir\*" -DestinationPath "$OutDir\..\SignosControlAsistencia-Publish-$(Get-Date -Format yyyyMMdd-HHmm).zip" -Force
Pop-Location
Write-Host "Publicación lista en: $OutDir"
```

### #3 — Script `docs/install-service.ps1` (ejecutar en el servidor)

Automatiza pasos 6 y 7. Recibe la ruta donde está extraído `SignosControlAsistencia.exe`:

```powershell
param(
  [Parameter(Mandatory)][string]$InstallPath,    # ej. C:\SignosControlAsistencia
  [string]$ServiceName = "SignosControlAsistencia",
  [string]$NssmPath    = "$PSScriptRoot\nssm.exe"
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path "$InstallPath\SignosControlAsistencia.exe")) {
    throw "No existe SignosControlAsistencia.exe en $InstallPath"
}
& $NssmPath install $ServiceName "$InstallPath\SignosControlAsistencia.exe"
& $NssmPath set $ServiceName AppDirectory $InstallPath
& $NssmPath set $ServiceName DisplayName "Signos SenseFace 2A"
& $NssmPath set $ServiceName Start SERVICE_AUTO_START
& $NssmPath set $ServiceName AppStdout "$InstallPath\logs\service-stdout.log"
& $NssmPath set $ServiceName AppStderr "$InstallPath\logs\service-stderr.log"

New-NetFirewallRule -DisplayName "SenseFace Web 5000"  -Direction Inbound -Protocol TCP -LocalPort 5000 -Action Allow -ErrorAction SilentlyContinue
New-NetFirewallRule -DisplayName "SenseFace ADMS 8080" -Direction Inbound -Protocol TCP -LocalPort 8080 -Action Allow -ErrorAction SilentlyContinue

Start-Service $ServiceName
Write-Host "Servicio '$ServiceName' instalado y arrancado."
```

### #4 — `docs/appsettings.Production.example.json`

Plantilla del archivo de configuración real que el técnico edita en el servidor. Incluye comentarios sobre dónde poner el host SQL, contraseña, y nivel de logs en producción (solo `Information` y arriba, no `Debug`).

### #5 — Generar `docs/Manual-Instalacion.docx`

Convertir el .md a Word con el script existente `docs/build-docx.ps1` (ya creado en plan anterior) o pandoc, para entregable formal al cliente.

---

## Verificación

Para confirmar que el plan ejecutado funciona end-to-end en el servidor de producción:

1. **Servicio arranca solo:** reiniciar el servidor → `Get-Service SignosControlAsistencia` reporta Running sin login.
2. **Web accesible desde otra PC de la LAN:** abrir `http://<IP-servidor>:5000` desde un equipo distinto → carga el dashboard.
3. **Dispositivo conecta:** prender un SenseFace 2A configurado → en `logs\adms-YYYYMMDD.log` aparece `GET /iclock/getrequest?SN=...` cada heartbeat.
4. **Marcaje completa el ciclo:** un empleado marca en el equipo → en menos de 5s aparece en la pantalla "Asistencia" en tiempo real (SignalR).
5. **Enrolamiento end-to-end:** desde la web, "Agregar huella" sobre un empleado → el equipo activa la captura, el empleado presiona el dedo, en ~30s la web muestra "1 huella".
6. **Persistencia tras reinicio:** reiniciar el servidor → los datos siguen ahí, los equipos reconectan solos.
7. **Backup restaurable:** restaurar el .bak de SQL en otra instancia → datos íntegros.

---

## Archivos modificados / creados

| Archivo | Tipo | Cambios |
|---|---|---|
| `docs/Manual-Instalacion.md` | Crear | Manual maestro de 12 secciones |
| `docs/publish.ps1` | Crear | Script de publicación desde dev |
| `docs/install-service.ps1` | Crear | Script de instalación de servicio en servidor |
| `docs/appsettings.Production.example.json` | Crear | Plantilla de configuración |
| `docs/Manual-Instalacion.docx` | Generar | Versión Word entregable al cliente |

## Notas

- **No usamos IIS** porque NSSM + Kestrel es más simple para este escenario (un solo proceso, un solo puerto público en LAN, no hay reverse proxy ni HTTPS público). Si más adelante el cliente necesita HTTPS o múltiples sitios, se migra a IIS con el ASP.NET Core Module.
- **No usamos Docker** porque el cliente típico de control de asistencia tiene un Windows Server tradicional y prefiere un .exe con servicio Windows clásico.
- El `ApplyMigrations()` automático en `Program.cs:56` significa que el técnico **no** ejecuta `dotnet ef database update` en el servidor. Solo crea la BD vacía manualmente (o deja que EF la cree con `EnsureCreated` si ese fallback existe — verificar `ApplyMigrations` en `SenseFace.Infrastructure.Extensions`).
- **`SenseFace.Host`, `SenseFace.Api`, `SenseFace.AdmsServer` son proyectos legados** del refactor previo. En producción solo se publica `SenseFace.Web` (que ya incorpora ADMS, SignalR, web y API en un solo proceso vía `AdmsBackgroundService`).
- **Contraseña SQL:** el `appsettings.json` actual tiene `Password=12345678` hardcodeado. En el manual recomendar cambiarla en producción y actualizar el archivo en el servidor (no commitear el cambio).
