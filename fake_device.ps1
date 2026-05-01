<#
.SYNOPSIS
    Simulador de SenseFace 2A para pruebas locales.
.DESCRIPTION
    Reproduce el protocolo ADMS (HTTP/1.1 sobre TCP crudo) que usa el dispositivo real.
    No requiere dependencias externas - solo PowerShell 5.1+.
.EXAMPLES
    .\fake_device.ps1                 # menu interactivo
    .\fake_device.ps1 -All            # todos los tests
    .\fake_device.ps1 -Step handshake # test individual
    .\fake_device.ps1 -Pin 001 -All   # con PIN especifico
#>

param(
    [string] $ServerHost = "127.0.0.1",
    [int]    $ServerPort = 8080,
    [string] $SN         = "FAKESN0000001",
    [string] $Pin        = "12",
    [switch] $All,
    [ValidateSet("registry","handshake","getrequest","attlog","attlog-meta",
                 "enroll-fp","enroll-fp-empty","enroll-fp-null","enroll-fp-nopin",
                 "enroll-fp-unknown","face","devicecmd","operlog","unknown-table")]
    [string] $Step
)

# ── Templates Base64 inventados ───────────────────────────────────────────────

$FakeTemplateFP   = [Convert]::ToBase64String(([byte[]](0xAB,0xCD,0xEF,0x01) * 16))
$FakeTemplateFace = [Convert]::ToBase64String(([byte[]](0x01,0x23,0x45,0x67) * 32))

# ── Transporte TCP crudo ──────────────────────────────────────────────────────

function Send-Adms {
    param(
        [string] $Method,
        [string] $Path,
        [string] $Body = ""
    )

    $bodyBytes   = [System.Text.Encoding]::UTF8.GetBytes($Body)
    $hostHeader  = $ServerHost + ":" + $ServerPort
    $contentLen  = $bodyBytes.Length.ToString()

    $requestText = $Method + " " + $Path + " HTTP/1.1`r`n" +
                   "Host: " + $hostHeader + "`r`n" +
                   "User-Agent: ZKADMS/3.0`r`n" +
                   "Content-Type: application/x-www-form-urlencoded`r`n" +
                   "Content-Length: " + $contentLen + "`r`n" +
                   "Connection: close`r`n" +
                   "`r`n"

    $requestBytes = [System.Text.Encoding]::UTF8.GetBytes($requestText) + $bodyBytes

    $tcp    = New-Object System.Net.Sockets.TcpClient
    $tcp.Connect($ServerHost, $ServerPort)
    $stream = $tcp.GetStream()
    $stream.WriteTimeout = 10000
    $stream.ReadTimeout  = 10000

    $stream.Write($requestBytes, 0, $requestBytes.Length)
    $stream.Flush()

    $ms  = New-Object System.IO.MemoryStream
    $buf = New-Object byte[] 4096
    do {
        $read = $stream.Read($buf, 0, $buf.Length)
        if ($read -gt 0) { $ms.Write($buf, 0, $read) }
    } while ($read -gt 0 -and $tcp.Connected)
    $tcp.Close()

    $raw = [System.Text.Encoding]::UTF8.GetString($ms.ToArray())
    $sepIdx = $raw.IndexOf("`r`n`r`n")
    if ($sepIdx -ge 0) {
        $headSection = $raw.Substring(0, $sepIdx)
        $statusLine  = ($headSection -split "`r`n")[0]
        $respBody    = $raw.Substring($sepIdx + 4).Trim()
    } else {
        $statusLine = ($raw -split "`r`n")[0]; $respBody = ""
    }
    return [PSCustomObject]@{ Status = $statusLine; Body = $respBody }
}

# Helper: construye path con query string sin usar & literal
function New-QueryPath {
    param([string]$Base, [hashtable]$Params)
    $qs = ($Params.GetEnumerator() | ForEach-Object { $_.Key + "=" + $_.Value }) -join [char]38
    return $Base + "?" + $qs
}

# ── Asserts ───────────────────────────────────────────────────────────────────

$script:Passed = 0
$script:Failed = 0

function Assert-Response {
    param(
        [string]         $Label,
        [PSCustomObject] $Res,
        [string]         $ExpectedBody = $null,
        [string]         $Contains     = $null,
        [string]         $Comment      = ""
    )
    $ok = $Res.Status.IndexOf("200") -ge 0
    if ($null -ne $ExpectedBody) { $ok = $ok -and ($Res.Body -eq $ExpectedBody) }
    if ($null -ne $Contains)     { $ok = $ok -and ($Res.Body.IndexOf($Contains) -ge 0) }

    if ($ok) { $script:Passed++ } else { $script:Failed++ }

    $icon  = if ($ok) { "OK  " } else { "FAIL" }
    $color = if ($ok) { "Green" } else { "Red" }
    $st    = ($Res.Status -split " " | Select-Object -Skip 1) -join " "
    $bodyPreview = $Res.Body.Replace("`r`n", " / ").Replace("`n", " / ")
    if ($bodyPreview.Length -gt 60) { $bodyPreview = $bodyPreview.Substring(0, 60) + "..." }
    Write-Host ("  [{0}]  {1,-32}  HTTP {2,-6}  resp: {3}" -f $icon, $Label, $st, $bodyPreview) -ForegroundColor $color
    if ($Comment) { Write-Host ("         " + $Comment) -ForegroundColor DarkGray }
}

function Write-Section($text) {
    Write-Host ""
    Write-Host ("  >> " + $text) -ForegroundColor Cyan
}

# ── Tests ─────────────────────────────────────────────────────────────────────

function Test-Registry {
    Write-Section "1. Registry - autoregistro del dispositivo"
    $path = New-QueryPath "/iclock/registry" @{ SN=$SN; options="all" }
    $r = Send-Adms "GET" $path
    Assert-Response "registry" $r -ExpectedBody ("ID=" + $SN) `
        -Comment "El dispositivo recibe su propio SN como confirmacion."
}

function Test-Handshake {
    Write-Section "2. Handshake - opciones de configuracion"
    $path = New-QueryPath "/iclock/cdata" @{ SN=$SN; options="all" }
    $r = Send-Adms "GET" $path
    Assert-Response "handshake" $r -Contains "GET OPTION FROM" `
        -Comment "Servidor devuelve Delay=10, Realtime=1, TransFlag, Encrypt=None, etc."
    $preview = $r.Body.Substring(0, [Math]::Min(100, $r.Body.Length)).Replace("`r`n"," | ")
    Write-Host ("         Body: " + $preview) -ForegroundColor DarkGray
}

function Test-GetRequest {
    Write-Section "3. GetRequest - consulta de comandos pendientes"
    $path = New-QueryPath "/iclock/getrequest" @{ SN=$SN }
    $r = Send-Adms "GET" $path
    Assert-Response "getrequest" $r `
        -Comment "Sin cola -> OK. Con comandos pendientes -> devuelve payload del comando."
    Write-Host ("         Respuesta: " + $r.Body) -ForegroundColor DarkGray
}

function Test-Attlog {
    Write-Section "4. ATTLOG - registro de asistencia (entrada facial)"
    $stamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
    $body  = $Pin + "`t" + $stamp + "`t0`t15`t0`n"
    $path  = New-QueryPath "/iclock/cdata" @{ SN=$SN; table="ATTLOG"; Stamp="0" }
    $r = Send-Adms "POST" $path $body
    Assert-Response "attlog/CheckIn+Face" $r `
        -Comment "Formato: PIN TAB Hora TAB InOut TAB VerifyMode. Responde OK: N (N=registros guardados)."
}

function Test-AttlogMeta {
    Write-Section "5. ATTLOG - PIN con metadatos (firmware extendido)"
    $stamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
    $body  = $Pin + " FPIndex=1 Duress=0`t" + $stamp + "`t1`t1`t0`n"
    $path  = New-QueryPath "/iclock/cdata" @{ SN=$SN; table="ATTLOG"; Stamp="0" }
    $r = Send-Adms "POST" $path $body
    Assert-Response "attlog/PIN-con-metadatos" $r `
        -Comment "Servidor extrae solo el numero antes del primer espacio del PIN."
}

function Test-EnrollFpValido {
    Write-Section "6. ENROLL_FP - template Base64 valido (caso normal)"
    $body = "PIN=" + $Pin + "`tFPIndex=1`tValid=1`tDuress=0`tType=1`tMajorVer=9`tMinorVer=0`tFormat=0`tTemplate=" + $FakeTemplateFP + "`t"
    $path = New-QueryPath "/iclock/cdata" @{ SN=$SN; table="ENROLL_FP" }
    $r = Send-Adms "POST" $path $body
    Assert-Response "enroll_fp/valido" $r -ExpectedBody "OK" `
        -Comment "PIN existe en BD -> guarda Biometric (upsert) y avanza estado a Completed."
}

function Test-EnrollFpVacio {
    Write-Section "7. ENROLL_FP - Template vacio (cadena vacia)"
    $body = "PIN=" + $Pin + "`tFPIndex=1`tValid=0`tTemplate=`t"
    $path = New-QueryPath "/iclock/cdata" @{ SN=$SN; table="ENROLL_FP" }
    $r = Send-Adms "POST" $path $body
    Assert-Response "enroll_fp/template-VACIO" $r -ExpectedBody "OK" `
        -Comment "IsNullOrEmpty -> return inmediato. No se guarda nada, no hay error."
}

function Test-EnrollFpNull {
    Write-Section "8. ENROLL_FP - sin campo Template (equivalente a null)"
    $body = "PIN=" + $Pin + "`tFPIndex=1`tValid=0`t"
    $path = New-QueryPath "/iclock/cdata" @{ SN=$SN; table="ENROLL_FP" }
    $r = Send-Adms "POST" $path $body
    Assert-Response "enroll_fp/template-NULL" $r -ExpectedBody "OK" `
        -Comment "GetValueOrDefault('Template','') -> identico a vacio. Descartado."
}

function Test-EnrollFpSinPin {
    Write-Section "9. ENROLL_FP - sin campo PIN"
    $body = "FPIndex=1`tValid=1`tTemplate=" + $FakeTemplateFP + "`t"
    $path = New-QueryPath "/iclock/cdata" @{ SN=$SN; table="ENROLL_FP" }
    $r = Send-Adms "POST" $path $body
    Assert-Response "enroll_fp/sin-PIN" $r -ExpectedBody "OK" `
        -Comment "PIN vacio -> return inmediato. Template ignorado."
}

function Test-EnrollFpPinDesconocido {
    Write-Section "10. ENROLL_FP - PIN inexistente en BD"
    $body = "PIN=XXXNOTFOUND`tFPIndex=1`tValid=1`tTemplate=" + $FakeTemplateFP + "`t"
    $path = New-QueryPath "/iclock/cdata" @{ SN=$SN; table="ENROLL_FP" }
    $r = Send-Adms "POST" $path $body
    Assert-Response "enroll_fp/PIN-inexistente" $r -ExpectedBody "OK" `
        -Comment "LogWarning en servidor. OK al dispositivo sin guardar template."
}

function Test-Face {
    Write-Section "11. FACE - template facial valido"
    $body = "PIN=" + $Pin + "`tFPIndex=-1`tValid=1`tType=0`tTemplate=" + $FakeTemplateFace + "`t"
    $path = New-QueryPath "/iclock/cdata" @{ SN=$SN; table="FACE" }
    $r = Send-Adms "POST" $path $body
    Assert-Response "face/valido" $r -ExpectedBody "OK" `
        -Comment "Guardado como BiometricType.Face con FingerIndex=-1."
}

function Test-DeviceCmd {
    Write-Section "12. DeviceCmd ACK - confirmacion de comando ejecutado"
    $body = "Return=0" + [char]38 + "CMD=C:1:DATA USER PIN=" + $Pin
    $path = New-QueryPath "/iclock/devicecmd" @{ SN=$SN }
    $r = Send-Adms "POST" $path $body
    Assert-Response "devicecmd/ack" $r -ExpectedBody "OK" `
        -Comment "Si CommandId=1 existe para este SN en BD, pasa a Acknowledged."
}

function Test-Operlog {
    Write-Section "13. OPERLOG - log operacional (ignorado)"
    $stamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
    $body  = "PIN=" + $Pin + "`tDateTime=" + $stamp + "`tOpType=0`tParam1=0`t"
    $path  = New-QueryPath "/iclock/cdata" @{ SN=$SN; table="OPERLOG" }
    $r = Send-Adms "POST" $path $body
    Assert-Response "operlog" $r -ExpectedBody "OK" `
        -Comment "Servidor loguea Information y responde OK sin persistir datos."
}

function Test-TablaDesconocida {
    Write-Section "14. Tabla desconocida - default del switch"
    $body = "datos=cualesquiera`t"
    $path = New-QueryPath "/iclock/cdata" @{ SN=$SN; table="UNKNOWNTABLE" }
    $r = Send-Adms "POST" $path $body
    Assert-Response "unknown-table" $r -ExpectedBody "OK" `
        -Comment "Default en switch: loguea Debug y responde OK."
}

# ── Mapa ──────────────────────────────────────────────────────────────────────

$Tests = [ordered]@{
    "registry"          = { Test-Registry }
    "handshake"         = { Test-Handshake }
    "getrequest"        = { Test-GetRequest }
    "attlog"            = { Test-Attlog }
    "attlog-meta"       = { Test-AttlogMeta }
    "enroll-fp"         = { Test-EnrollFpValido }
    "enroll-fp-empty"   = { Test-EnrollFpVacio }
    "enroll-fp-null"    = { Test-EnrollFpNull }
    "enroll-fp-nopin"   = { Test-EnrollFpSinPin }
    "enroll-fp-unknown" = { Test-EnrollFpPinDesconocido }
    "face"              = { Test-Face }
    "devicecmd"         = { Test-DeviceCmd }
    "operlog"           = { Test-Operlog }
    "unknown-table"     = { Test-TablaDesconocida }
}

function Invoke-AllTests {
    foreach ($entry in $Tests.GetEnumerator()) {
        try   { & $entry.Value }
        catch { Write-Host ("  [FAIL]  " + $entry.Key + " - " + $_.Exception.Message) -ForegroundColor Red; $script:Failed++ }
        Start-Sleep -Milliseconds 250
    }
}

# ── Main ──────────────────────────────────────────────────────────────────────

Write-Host ""
Write-Host "  ============================================" -ForegroundColor Yellow
Write-Host "   SenseFace 2A - Simulador ADMS"             -ForegroundColor Yellow
Write-Host "  ============================================" -ForegroundColor Yellow
Write-Host ("   Servidor : " + $ServerHost + ":" + $ServerPort)
Write-Host ("   SN falso : " + $SN)
Write-Host ("   PIN      : " + $Pin)
Write-Host "  ============================================" -ForegroundColor Yellow

if ($Step) {
    & $Tests[$Step]
}
elseif ($All) {
    Invoke-AllTests
    Write-Host ""
    Write-Host "  ============================================" -ForegroundColor Yellow
    $resColor = if ($script:Failed -eq 0) { "Green" } else { "Red" }
    Write-Host ("   OK: " + $script:Passed + "   Fallaron: " + $script:Failed) -ForegroundColor $resColor
    Write-Host "  ============================================" -ForegroundColor Yellow
}
else {
    Write-Host ""
    Write-Host "  Tests disponibles:" -ForegroundColor Cyan
    $i = 1
    foreach ($name in $Tests.Keys) {
        Write-Host ("   " + ("{0,2}" -f $i) + ". " + $name)
        $i++
    }
    Write-Host "    0. Ejecutar todos"
    Write-Host ""
    $choice = Read-Host "  Selecciona numero"

    if ($choice -eq "0") {
        Invoke-AllTests
    } elseif ($choice -match "^\d+$" -and [int]$choice -ge 1 -and [int]$choice -le $Tests.Count) {
        $name = @($Tests.Keys)[[int]$choice - 1]
        & $Tests[$name]
    } else {
        Write-Host "  Opcion invalida." -ForegroundColor Red
    }
}
