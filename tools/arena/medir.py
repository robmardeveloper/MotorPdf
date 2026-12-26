"""Mide un adaptador con los corpus de estabilidad y conformidad de pdf-arena, en Windows.

Los arneses de la arena (medir/estabilidad.py y medir/conformidad.py) usan señales y grupos de procesos de macOS y no
corren aquí. Este script copia sus reglas:
  - estabilidad: 45 s por caso, tope de 24 GB. Desenlaces: aguanta (termina, con o sin error), cierre (el proceso muere
    por una excepción nativa o de .NET sin capturar: el equivalente a una señal en macOS), cuelgue y memoria.
  - conformidad: 30 s por prueba. Color medio del 50 % central del PPM frente al objetivo. «bien» si la diferencia
    media por canal es como mucho 16. Si no, «mal». Sin PPM, «sin_salida».
  - un adaptador que no se puede lanzar da «no_arranca», y uno que muere al arrancar da «cierre». El PPM de cada
    prueba se borra antes de lanzarla, así que una imagen vieja nunca cuenta como «bien».
  - el lado de la ronda sale de la semilla como en generar.lado_de (992 o 1008).

Uso: python -I medir.py ADAPTADOR RAIZ_ARENA CARPETA_TMP SALIDA.json
Pruebas del propio script: python -I tools/arena/test_medir.py
"""
import ctypes
import ctypes.wintypes as wt
import json
import os
import random
import subprocess
import sys
import threading
import time

LIMITE_ESTAB, LIMITE_CONF, UMBRAL, MEMORIA_GB = 45, 30, 16.0, 24


class PMC(ctypes.Structure):
    _fields_ = [("cb", wt.DWORD), ("PageFaultCount", wt.DWORD), ("PeakWorkingSetSize", ctypes.c_size_t),
                ("WorkingSetSize", ctypes.c_size_t), ("QuotaPeakPagedPoolUsage", ctypes.c_size_t),
                ("QuotaPagedPoolUsage", ctypes.c_size_t), ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
                ("QuotaNonPagedPoolUsage", ctypes.c_size_t), ("PagefileUsage", ctypes.c_size_t),
                ("PeakPagefileUsage", ctypes.c_size_t), ("PrivateUsage", ctypes.c_size_t)]


k32 = ctypes.WinDLL("kernel32", use_last_error=True)
k32.OpenProcess.restype = wt.HANDLE
k32.K32GetProcessMemoryInfo.argtypes = [wt.HANDLE, ctypes.POINTER(PMC), wt.DWORD]


def memoria(handle):
    c = PMC()
    c.cb = ctypes.sizeof(PMC)
    if not k32.K32GetProcessMemoryInfo(handle, ctypes.byref(c), c.cb):
        return 0, 0
    return c.PrivateUsage, max(c.PeakPagefileUsage, c.PeakWorkingSetSize)


def ejecutar(cmd, limite):
    try:
        proc = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    except OSError as e:  # no existe o no es un programa: es un error, no un caso que aguanta
        return {"estado": "no_arranca", "codigo": None, "real": 0.0, "pico_mb": 0, "json": [], "stderr": [str(e)]}
    h = k32.OpenProcess(0x1000 | 0x0010, False, proc.pid)  # QUERY_LIMITED_INFORMATION | VM_READ
    out, err = [], []
    hilos = [threading.Thread(target=lambda: out.append(proc.stdout.read())),
             threading.Thread(target=lambda: err.append(proc.stderr.read()))]
    for t in hilos:
        t.start()
    t0 = time.perf_counter()
    estado, pico = None, 0
    while proc.poll() is None:
        if time.perf_counter() - t0 > limite:
            estado = "cuelgue"
            proc.kill()
            break
        priv, p = memoria(h)
        pico = max(pico, p, priv)
        if priv > MEMORIA_GB * 2**30:
            estado = "memoria"
            proc.kill()
            break
        time.sleep(0.05)
    proc.wait()
    real = time.perf_counter() - t0
    pico = max(pico, memoria(h)[1])
    k32.CloseHandle(h)
    for t in hilos:
        t.join()
    codigo = proc.returncode & 0xFFFFFFFF
    if estado is None:
        # En Windows, un fallo de memoria, un desbordamiento de pila o una excepción de .NET sin capturar terminan con un
        # código NTSTATUS o de excepción (0xC0000005, 0xC00000FD, 0xE0434352...), todos con el bit alto puesto.
        estado = "cierre" if codigo >= 0x80000000 else "aguanta"
    salida = (out[0] if out else b"").decode("utf-8", "replace").splitlines()
    errores = (err[0] if err else b"").decode("utf-8", "replace").splitlines()
    return {"estado": estado, "codigo": "0x%08X" % codigo, "real": round(real, 3), "pico_mb": round(pico / 2**20),
            "json": salida[-3:], "stderr": [l for l in errores if l.strip()][-4:]}


def leer_ppm(ruta):
    with open(ruta, "rb") as f:
        datos = f.read()
    campos, pos = [], 0
    while len(campos) < 4:
        while datos[pos:pos + 1].isspace():
            pos += 1
        if datos[pos:pos + 1] == b"#":
            pos = datos.index(b"\n", pos) + 1
            continue
        fin = pos
        while not datos[fin:fin + 1].isspace():
            fin += 1
        campos.append(datos[pos:fin])
        pos = fin
    w, h = int(campos[1]), int(campos[2])
    return w, h, datos[pos + 1:pos + 1 + w * h * 3]


def color_centro(ruta):
    w, h, px = leer_ppm(ruta)
    suma, n = [0, 0, 0], 0
    for y in range(h // 4, h - h // 4):
        fila = px[(y * w + w // 4) * 3:(y * w + w - w // 4) * 3]
        for c in range(3):
            suma[c] += sum(fila[c::3])
        n += len(fila) // 3
    return [s / n for s in suma]


def medir_conforme(cmd, pdf, lado, prefijo, objetivo, limite=LIMITE_CONF):
    """Una prueba de conformidad. cmd es el adaptador como lista (el programa y, si hace falta, sus primeros
    argumentos). Solo da «bien» con un PPM escrito en esta pasada y un proceso que termina."""
    ppm = prefijo + "_p1.ppm"
    try:
        os.remove(ppm)
    except OSError:
        pass
    r = ejecutar(cmd + [pdf, str(lado), prefijo, "1"], limite)
    dif = medio = None
    if r["estado"] != "aguanta":
        clase = r["estado"]
    elif os.path.exists(ppm):
        try:
            medio = color_centro(ppm)
            dif = sum(abs(m - o) for m, o in zip(medio, objetivo)) / 3
            clase = "bien" if dif <= UMBRAL else "mal"
            medio, dif = [round(x) for x in medio], round(dif, 1)
        except Exception:
            clase = "sin_salida"
    else:
        clase = "sin_salida"
    r.update({"clase": clase, "dif": dif, "medio": medio, "objetivo": list(objetivo)})
    try:
        os.remove(ppm)
    except OSError:
        pass
    return r


def estabilidad():
    carpeta = os.path.join(RAIZ, "out", "hostil")
    sys.path.insert(0, RAIZ)
    import hostil
    res = []
    for caso in hostil.CASOS:
        prefijo = os.path.join(TMP, "estab_" + caso)
        r = ejecutar([ADAPTADOR, os.path.join(carpeta, caso + ".pdf"), "1000", prefijo, "1"], LIMITE_ESTAB)
        r["caso"] = caso
        res.append(r)
        print("estab %-22s %-8s %s %6.1fs %6d MB" % (caso, r["estado"], r["codigo"], r["real"], r["pico_mb"]), flush=True)
        try:
            os.remove(prefijo + "_p1.ppm")
        except OSError:
            pass
    fuzz = []
    dir_fuzz = os.path.join(carpeta, "fuzz")
    for f in sorted(os.listdir(dir_fuzz)) if os.path.isdir(dir_fuzz) else []:
        if not f.endswith(".pdf"):
            continue
        prefijo = os.path.join(TMP, "fuzz")
        r = ejecutar([ADAPTADOR, os.path.join(dir_fuzz, f), "1000", prefijo, "1"], LIMITE_ESTAB)
        r["caso"] = f
        fuzz.append(r)
        if r["estado"] != "aguanta":
            print("fuzz  %-22s %-8s %s" % (f, r["estado"], r["codigo"]), flush=True)
        try:
            os.remove(prefijo + "_p1.ppm")
        except OSError:
            pass
    return res, fuzz


def conformidad():
    carpeta = os.path.join(RAIZ, "out", "conforme")
    with open(os.path.join(carpeta, "objetivos.json"), encoding="utf-8") as f:
        man = json.load(f)
    semilla = man.get("semilla")
    lado = 1000 if semilla is None else random.Random(f"pdf-arena:{semilla}:lado").choice((992, 1008))
    sys.path.insert(0, RAIZ)
    import conforme
    res = []
    for nombre in conforme.PRUEBAS:
        objetivo = man["objetivos"].get(nombre, conforme.PRUEBAS[nombre][2])
        r = medir_conforme([ADAPTADOR], os.path.join(carpeta, nombre + ".pdf"), lado,
                           os.path.join(TMP, "conf_" + nombre), objetivo)
        r.update({"prueba": nombre, "categoria": conforme.PRUEBAS[nombre][0]})
        res.append(r)
        print("conf  %-22s %-10s dif=%s medio=%s objetivo=%s" % (nombre, r["clase"], r["dif"], r["medio"],
                                                                 r["objetivo"]), flush=True)
    return res, lado, semilla


if __name__ == "__main__":
    ADAPTADOR, RAIZ, TMP, SALIDA = sys.argv[1:5]
    os.makedirs(TMP, exist_ok=True)
    est, fuzz = estabilidad()
    conf, lado, semilla = conformidad()
    resumen = {
        "adaptador": ADAPTADOR, "semilla": semilla, "lado": lado,
        "estabilidad": f"{sum(r['estado'] == 'aguanta' for r in est)}/{len(est)}",
        "fuzz": f"{sum(r['estado'] == 'aguanta' for r in fuzz)}/{len(fuzz)}",
        "conformidad": f"{sum(r['clase'] == 'bien' for r in conf)}/{len(conf)}",
    }
    print(json.dumps(resumen, ensure_ascii=False))
    with open(SALIDA, "w", encoding="utf-8") as f:
        json.dump({"resumen": resumen, "estabilidad": est, "fuzz": fuzz, "conformidad": conf}, f, ensure_ascii=False,
                  indent=1)
