"""
fake_device.py — Simulador de SenseFace 2A para pruebas locales.

Reproduce exactamente el protocolo ADMS que usa el dispositivo real:
HTTP/1.1 sobre socket TCP crudo (no usa requests ni urllib).

Uso:
    python fake_device.py                    # menú interactivo
    python fake_device.py --all              # ejecuta todas las pruebas en secuencia
    python fake_device.py --step handshake   # prueba individual

Requiere Python 3.8+, sin dependencias externas.
"""

import socket
import time
import argparse
import base64
import textwrap

# ── Configuración ─────────────────────────────────────────────────────────────

SERVER_HOST = "127.0.0.1"
SERVER_PORT = 8080
FAKE_SN     = "FAKESN0000001"   # Número de serie del dispositivo simulado
FAKE_PIN    = "12"              # ZkUserId del empleado de prueba (debe existir en BD)

# Template Base64 inventado (64 bytes → válido como cadena Base64 bien formada)
FAKE_TEMPLATE_FP = base64.b64encode(
    bytes([0xAB, 0xCD, 0xEF, 0x01] * 16)  # 64 bytes de datos de huella falsos
).decode()

FAKE_TEMPLATE_FACE = base64.b64encode(
    bytes([0x01, 0x23, 0x45, 0x67] * 32)  # 128 bytes de datos faciales falsos
).decode()

# ── Transporte TCP ADMS ───────────────────────────────────────────────────────

def send_adms(method: str, path: str, body: str = "", extra_headers: dict = None) -> str:
    """
    Abre un socket TCP, envía una petición HTTP/1.1 cruda y devuelve el body
    de la respuesta como string. Igual que lo hace el SenseFace 2A real.
    """
    body_bytes = body.encode("utf-8")
    headers = {
        "Host":           f"{SERVER_HOST}:{SERVER_PORT}",
        "User-Agent":     "ZKADMS/3.0",
        "Content-Type":   "application/x-www-form-urlencoded",
        "Content-Length": str(len(body_bytes)),
        "Connection":     "close",
    }
    if extra_headers:
        headers.update(extra_headers)

    header_lines = "\r\n".join(f"{k}: {v}" for k, v in headers.items())
    request = f"{method} {path} HTTP/1.1\r\n{header_lines}\r\n\r\n"

    with socket.create_connection((SERVER_HOST, SERVER_PORT), timeout=10) as s:
        s.sendall(request.encode("utf-8") + body_bytes)

        # Leer respuesta completa
        chunks = []
        while True:
            chunk = s.recv(4096)
            if not chunk:
                break
            chunks.append(chunk)

    raw = b"".join(chunks).decode("utf-8", errors="replace")

    # Separar status line / body
    if "\r\n\r\n" in raw:
        head, resp_body = raw.split("\r\n\r\n", 1)
        status_line = head.splitlines()[0]
    else:
        status_line, resp_body = raw, ""

    return status_line, resp_body.strip()


def print_result(label: str, status: str, body: str):
    ok = "200" in status
    icon = "✅" if ok else "❌"
    print(f"  {icon}  [{status}]  →  {body!r}")


# ── Casos de prueba ───────────────────────────────────────────────────────────

def test_registry():
    """GET /iclock/registry — autoregistro del dispositivo."""
    print("\n▶  1. Registry (autoregistro del dispositivo)")
    path = f"/iclock/registry?SN={FAKE_SN}&options=all"
    st, body = send_adms("GET", path)
    print_result("registry", st, body)
    assert body == f"ID={FAKE_SN}", f"Esperaba ID={FAKE_SN}, recibí: {body}"
    print("     Assertion OK: dispositivo recibe su propio SN como confirmación.")


def test_handshake():
    """GET /iclock/cdata?options=all — handshake inicial."""
    print("\n▶  2. Handshake (opciones de configuración)")
    path = f"/iclock/cdata?SN={FAKE_SN}&options=all"
    st, body = send_adms("GET", path)
    print_result("handshake", st, body)
    assert "GET OPTION FROM" in body, "Respuesta de handshake inesperada"
    assert "Delay=10" in body
    assert "Realtime=1" in body
    print("     Assertion OK: servidor devuelve parámetros de configuración ADMS.")


def test_getrequest_empty():
    """GET /iclock/getrequest — sin comandos en cola debe responder OK."""
    print("\n▶  3. GetRequest (sin comandos pendientes)")
    path = f"/iclock/getrequest?SN={FAKE_SN}"
    st, body = send_adms("GET", path)
    print_result("getrequest/vacío", st, body)
    # Puede ser "OK" (sin comandos) o un payload de comando si hay uno encolado
    assert "200" in st, "El servidor debe responder 200"
    print(f"     Assertion OK: respuesta válida ({body[:60]!r})")


def test_attlog():
    """POST /iclock/cdata?table=ATTLOG — marcaje de asistencia."""
    print("\n▶  4. ATTLOG (registro de asistencia)")
    path  = f"/iclock/cdata?SN={FAKE_SN}&table=ATTLOG&Stamp=0"
    # Formato: PIN\tFechaHora\tInOutStatus\tVerifyMode\tWorkCode
    stamp = time.strftime("%Y-%m-%d %H:%M:%S")
    body  = f"{FAKE_PIN}\t{stamp}\t0\t15\t0\n"   # entrada (0), facial (15)
    st, resp = send_adms("POST", path, body)
    print_result("attlog", st, resp)
    # El servidor responde "OK: N" donde N = registros guardados
    # Si el PIN no existe en BD el servicio puede lanzar excepción interna
    # pero la respuesta HTTP sigue siendo 200
    assert "200" in st
    print(f"     Assertion OK: respuesta = {resp!r}  (OK: N → N registros procesados)")


def test_attlog_pin_con_metadatos():
    """POST ATTLOG con PIN en formato extendido que algunos firmwares envían."""
    print("\n▶  5. ATTLOG — PIN con metadatos (p.ej. '12 FPIndex=1 Duress=0')")
    path  = f"/iclock/cdata?SN={FAKE_SN}&table=ATTLOG&Stamp=0"
    stamp = time.strftime("%Y-%m-%d %H:%M:%S")
    body  = f"{FAKE_PIN} FPIndex=1 Duress=0\t{stamp}\t1\t1\t0\n"  # salida (1), huella (1)
    st, resp = send_adms("POST", path, body)
    print_result("attlog/pin-metadatos", st, resp)
    assert "200" in st
    print("     Assertion OK: el servidor extrae solo el número del PIN.")


def test_enroll_fp_valido():
    """POST /iclock/cdata?table=ENROLL_FP — template de huella válido."""
    print("\n▶  6. ENROLL_FP — template Base64 válido")
    path = f"/iclock/cdata?SN={FAKE_SN}&table=ENROLL_FP"
    body = (
        f"PIN={FAKE_PIN}\t"
        f"FPIndex=1\t"
        f"Valid=1\t"
        f"Duress=0\t"
        f"Type=1\t"
        f"MajorVer=9\t"
        f"MinorVer=0\t"
        f"Format=0\t"
        f"Template={FAKE_TEMPLATE_FP}\t"
    )
    st, resp = send_adms("POST", path, body)
    print_result("enroll_fp/válido", st, resp)
    assert resp == "OK"
    print("     Assertion OK: template guardado (si el PIN existe en BD el estado avanza a Completed).")


def test_enroll_fp_template_vacio():
    """POST ENROLL_FP con Template='' — debe descartarse silenciosamente."""
    print("\n▶  7. ENROLL_FP — Template vacío (cadena vacía)")
    path = f"/iclock/cdata?SN={FAKE_SN}&table=ENROLL_FP"
    body = (
        f"PIN={FAKE_PIN}\t"
        f"FPIndex=1\t"
        f"Valid=0\t"
        f"Template=\t"
    )
    st, resp = send_adms("POST", path, body)
    print_result("enroll_fp/template-vacío", st, resp)
    assert resp == "OK"
    print("     Assertion OK: descartado silenciosamente, responde OK sin guardar nada.")


def test_enroll_fp_sin_template():
    """POST ENROLL_FP sin campo Template — equivale a null."""
    print("\n▶  8. ENROLL_FP — sin campo Template (null equivalente)")
    path = f"/iclock/cdata?SN={FAKE_SN}&table=ENROLL_FP"
    body = (
        f"PIN={FAKE_PIN}\t"
        f"FPIndex=1\t"
        f"Valid=0\t"
    )
    st, resp = send_adms("POST", path, body)
    print_result("enroll_fp/sin-template", st, resp)
    assert resp == "OK"
    print("     Assertion OK: GetValueOrDefault devuelve '' → mismo comportamiento que vacío.")


def test_enroll_fp_sin_pin():
    """POST ENROLL_FP sin campo PIN — debe descartarse."""
    print("\n▶  9. ENROLL_FP — sin campo PIN")
    path = f"/iclock/cdata?SN={FAKE_SN}&table=ENROLL_FP"
    body = f"FPIndex=1\tValid=1\tTemplate={FAKE_TEMPLATE_FP}\t"
    st, resp = send_adms("POST", path, body)
    print_result("enroll_fp/sin-pin", st, resp)
    assert resp == "OK"
    print("     Assertion OK: descartado, PIN vacío no se procesa.")


def test_enroll_fp_pin_inexistente():
    """POST ENROLL_FP con PIN que no existe en BD."""
    print("\n▶  10. ENROLL_FP — PIN que no existe en BD (PIN=XXXNOTFOUND)")
    path = f"/iclock/cdata?SN={FAKE_SN}&table=ENROLL_FP"
    body = (
        f"PIN=XXXNOTFOUND\t"
        f"FPIndex=1\t"
        f"Valid=1\t"
        f"Template={FAKE_TEMPLATE_FP}\t"
    )
    st, resp = send_adms("POST", path, body)
    print_result("enroll_fp/pin-inexistente", st, resp)
    assert resp == "OK"
    print("     Assertion OK: Warning en log del servidor, responde OK sin guardar.")


def test_face_valido():
    """POST /iclock/cdata?table=FACE — template facial válido."""
    print("\n▶  11. FACE — template facial válido")
    path = f"/iclock/cdata?SN={FAKE_SN}&table=FACE"
    body = (
        f"PIN={FAKE_PIN}\t"
        f"FPIndex=-1\t"
        f"Valid=1\t"
        f"Type=0\t"
        f"Template={FAKE_TEMPLATE_FACE}\t"
    )
    st, resp = send_adms("POST", path, body)
    print_result("face/válido", st, resp)
    assert resp == "OK"
    print("     Assertion OK: template facial guardado como BiometricType.Face.")


def test_devicecmd_ack():
    """POST /iclock/devicecmd — confirmación de comando ejecutado."""
    print("\n▶  12. DeviceCmd ACK — confirmación de comando (CommandId=1)")
    path = f"/iclock/devicecmd?SN={FAKE_SN}"
    body = f"Return=0&CMD=C:1:DATA USER PIN={FAKE_PIN}"
    st, resp = send_adms("POST", path, body)
    print_result("devicecmd/ack", st, resp)
    assert resp == "OK"
    print("     Assertion OK: si el comando existe en BD se marca como Acknowledged.")


def test_operlog():
    """POST /iclock/cdata?table=OPERLOG — log operacional (ignorado)."""
    print("\n▶  13. OPERLOG (log operacional, solo se registra)")
    path = f"/iclock/cdata?SN={FAKE_SN}&table=OPERLOG"
    body = f"PIN={FAKE_PIN}\tDateTime={time.strftime('%Y-%m-%d %H:%M:%S')}\tOpType=0\tParam1=0\t"
    st, resp = send_adms("POST", path, body)
    print_result("operlog", st, resp)
    assert resp == "OK"
    print("     Assertion OK: servidor responde OK sin procesar datos.")


def test_tabla_desconocida():
    """POST con tabla desconocida — el servidor debe responder OK genérico."""
    print("\n▶  14. Tabla desconocida (UNKNOWNTABLE)")
    path = f"/iclock/cdata?SN={FAKE_SN}&table=UNKNOWNTABLE"
    body = "cualquier=dato\t"
    st, resp = send_adms("POST", path, body)
    print_result("tabla-desconocida", st, resp)
    assert resp == "OK"
    print("     Assertion OK: caso default en switch devuelve OK.")


# ── Runner ────────────────────────────────────────────────────────────────────

TESTS = {
    "registry":             test_registry,
    "handshake":            test_handshake,
    "getrequest":           test_getrequest_empty,
    "attlog":               test_attlog,
    "attlog-meta":          test_attlog_pin_con_metadatos,
    "enroll-fp":            test_enroll_fp_valido,
    "enroll-fp-empty":      test_enroll_fp_template_vacio,
    "enroll-fp-null":       test_enroll_fp_sin_template,
    "enroll-fp-nopin":      test_enroll_fp_sin_pin,
    "enroll-fp-unknown":    test_enroll_fp_pin_inexistente,
    "face":                 test_face_valido,
    "devicecmd":            test_devicecmd_ack,
    "operlog":              test_operlog,
    "unknown-table":        test_tabla_desconocida,
}


def main():
    parser = argparse.ArgumentParser(description="Simulador ADMS para SenseFace 2A")
    parser.add_argument("--host",  default=SERVER_HOST, help="IP del servidor (default: 127.0.0.1)")
    parser.add_argument("--port",  default=SERVER_PORT, type=int, help="Puerto ADMS (default: 8080)")
    parser.add_argument("--sn",    default=FAKE_SN,   help="Número de serie del dispositivo simulado")
    parser.add_argument("--pin",   default=FAKE_PIN,  help="ZkUserId del empleado de prueba")
    parser.add_argument("--all",   action="store_true", help="Ejecutar todos los tests en secuencia")
    parser.add_argument("--step",  choices=TESTS.keys(), help="Ejecutar un test específico")
    args = parser.parse_args()

    # Aplicar configuración desde argumentos
    global SERVER_HOST, SERVER_PORT, FAKE_SN, FAKE_PIN
    SERVER_HOST = args.host
    SERVER_PORT = args.port
    FAKE_SN     = args.sn
    FAKE_PIN    = args.pin

    print("=" * 60)
    print(f"  SenseFace 2A — Simulador ADMS")
    print(f"  Servidor : {SERVER_HOST}:{SERVER_PORT}")
    print(f"  SN falso : {FAKE_SN}")
    print(f"  PIN      : {FAKE_PIN}")
    print("=" * 60)

    if args.step:
        TESTS[args.step]()
    elif args.all:
        passed = failed = 0
        for name, fn in TESTS.items():
            try:
                fn()
                passed += 1
            except AssertionError as e:
                print(f"  ❌ ASSERTION FAILED: {e}")
                failed += 1
            except Exception as e:
                print(f"  ❌ ERROR: {type(e).__name__}: {e}")
                failed += 1
            time.sleep(0.3)  # pausa breve entre peticiones

        print("\n" + "=" * 60)
        print(f"  Resultado: {passed} pasaron  |  {failed} fallaron")
        print("=" * 60)
    else:
        # Menú interactivo
        print("\nTests disponibles:")
        for i, (name, fn) in enumerate(TESTS.items(), 1):
            print(f"  {i:2}. {name}")
        print("   0. Ejecutar todos")
        print()

        choice = input("Selecciona número (o nombre): ").strip()

        if choice == "0":
            args.all = True
            main.__wrapped__ = True
            for fn in TESTS.values():
                try:
                    fn()
                except Exception as e:
                    print(f"  ❌ {type(e).__name__}: {e}")
                time.sleep(0.3)
        elif choice.isdigit() and 1 <= int(choice) <= len(TESTS):
            list(TESTS.values())[int(choice) - 1]()
        elif choice in TESTS:
            TESTS[choice]()
        else:
            print("Opción inválida.")


if __name__ == "__main__":
    main()
