"""Measures an adapter with the stability and conformance corpora of pdf-arena, on Windows.

The pdf-arena harnesses (medir/estabilidad.py and medir/conformidad.py) use macOS signals and process groups and do not
run here. This script applies the same rules:
  - stability: 45 s per case, 24 GB cap. Outcomes: survives (it ends, with or without an error), crash (the process
    dies from an uncaught native or .NET exception, the Windows counterpart of a signal on macOS), hang and memory.
  - conformance: 30 s per test. Mean colour of the central 50 % of the PPM against the target. "ok" if the mean
    difference per channel is 16 at most. If not, "wrong". With no PPM, "no_output".
  - an adapter that cannot be started gives "wont_start", and one that dies on start gives "crash". The PPM of each
    test is deleted before it runs, so an old image never counts as "ok".
  - the side of the round comes from the seed as in generar.lado_de in pdf-arena (992 or 1008).

Usage: python -I measure.py ADAPTER PDF_ARENA_ROOT TMP_FOLDER RESULT.json
Tests of the script itself: python -I tools/harness/test_measure.py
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

STABILITY_LIMIT, CONFORMANCE_LIMIT, THRESHOLD, MEMORY_GB = 45, 30, 16.0, 24


class PMC(ctypes.Structure):
    _fields_ = [("cb", wt.DWORD), ("PageFaultCount", wt.DWORD), ("PeakWorkingSetSize", ctypes.c_size_t),
                ("WorkingSetSize", ctypes.c_size_t), ("QuotaPeakPagedPoolUsage", ctypes.c_size_t),
                ("QuotaPagedPoolUsage", ctypes.c_size_t), ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t),
                ("QuotaNonPagedPoolUsage", ctypes.c_size_t), ("PagefileUsage", ctypes.c_size_t),
                ("PeakPagefileUsage", ctypes.c_size_t), ("PrivateUsage", ctypes.c_size_t)]


k32 = ctypes.WinDLL("kernel32", use_last_error=True)
k32.OpenProcess.restype = wt.HANDLE
k32.K32GetProcessMemoryInfo.argtypes = [wt.HANDLE, ctypes.POINTER(PMC), wt.DWORD]


def memory(handle):
    c = PMC()
    c.cb = ctypes.sizeof(PMC)
    if not k32.K32GetProcessMemoryInfo(handle, ctypes.byref(c), c.cb):
        return 0, 0
    return c.PrivateUsage, max(c.PeakPagefileUsage, c.PeakWorkingSetSize)


def run(cmd, limit):
    try:
        proc = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    except OSError as e:  # missing or not a program: an error, not a case that survives
        return {"outcome": "wont_start", "code": None, "seconds": 0.0, "peak_mb": 0, "json": [], "stderr": [str(e)]}
    h = k32.OpenProcess(0x1000 | 0x0010, False, proc.pid)  # QUERY_LIMITED_INFORMATION | VM_READ
    out, err = [], []
    threads = [threading.Thread(target=lambda: out.append(proc.stdout.read())),
               threading.Thread(target=lambda: err.append(proc.stderr.read()))]
    for t in threads:
        t.start()
    t0 = time.perf_counter()
    outcome, peak = None, 0
    while proc.poll() is None:
        if time.perf_counter() - t0 > limit:
            outcome = "hang"
            proc.kill()
            break
        priv, p = memory(h)
        peak = max(peak, p, priv)
        if priv > MEMORY_GB * 2**30:
            outcome = "memory"
            proc.kill()
            break
        time.sleep(0.05)
    proc.wait()
    seconds = time.perf_counter() - t0
    peak = max(peak, memory(h)[1])
    k32.CloseHandle(h)
    for t in threads:
        t.join()
    code = proc.returncode & 0xFFFFFFFF
    if outcome is None:
        # On Windows, an access violation, a stack overflow or an uncaught .NET exception ends with an NTSTATUS or
        # exception code (0xC0000005, 0xC00000FD, 0xE0434352...), all with the high bit set.
        outcome = "crash" if code >= 0x80000000 else "survives"
    stdout = (out[0] if out else b"").decode("utf-8", "replace").splitlines()
    stderr = (err[0] if err else b"").decode("utf-8", "replace").splitlines()
    return {"outcome": outcome, "code": "0x%08X" % code, "seconds": round(seconds, 3), "peak_mb": round(peak / 2**20),
            "json": stdout[-3:], "stderr": [l for l in stderr if l.strip()][-4:]}


def read_ppm(path):
    with open(path, "rb") as f:
        data = f.read()
    fields, pos = [], 0
    while len(fields) < 4:
        while data[pos:pos + 1].isspace():
            pos += 1
        if data[pos:pos + 1] == b"#":
            pos = data.index(b"\n", pos) + 1
            continue
        end = pos
        while not data[end:end + 1].isspace():
            end += 1
        fields.append(data[pos:end])
        pos = end
    w, h = int(fields[1]), int(fields[2])
    return w, h, data[pos + 1:pos + 1 + w * h * 3]


def centre_colour(path):
    w, h, px = read_ppm(path)
    total, n = [0, 0, 0], 0
    for y in range(h // 4, h - h // 4):
        row = px[(y * w + w // 4) * 3:(y * w + w - w // 4) * 3]
        for c in range(3):
            total[c] += sum(row[c::3])
        n += len(row) // 3
    return [s / n for s in total]


def measure_conformance(cmd, pdf, side, prefix, target, limit=CONFORMANCE_LIMIT):
    """One conformance test. cmd is the adapter as a list (the program and, if needed, its first arguments). It only
    gives "ok" with a PPM written in this run and a process that ends."""
    ppm = prefix + "_p1.ppm"
    try:
        os.remove(ppm)
    except OSError:
        pass
    r = run(cmd + [pdf, str(side), prefix, "1"], limit)
    diff = mean = None
    if r["outcome"] != "survives":
        verdict = r["outcome"]
    elif os.path.exists(ppm):
        try:
            mean = centre_colour(ppm)
            diff = sum(abs(m - t) for m, t in zip(mean, target)) / 3
            verdict = "ok" if diff <= THRESHOLD else "wrong"
            mean, diff = [round(x) for x in mean], round(diff, 1)
        except Exception:
            verdict = "no_output"
    else:
        verdict = "no_output"
    r.update({"verdict": verdict, "diff": diff, "mean": mean, "target": list(target)})
    try:
        os.remove(ppm)
    except OSError:
        pass
    return r


def stability():
    folder = os.path.join(ROOT, "out", "hostil")
    sys.path.insert(0, ROOT)
    import hostil
    res = []
    for case in hostil.CASOS:
        prefix = os.path.join(TMP, "stab_" + case)
        r = run([ADAPTER, os.path.join(folder, case + ".pdf"), "1000", prefix, "1"], STABILITY_LIMIT)
        r["case"] = case
        res.append(r)
        print("stab  %-22s %-8s %s %6.1fs %6d MB" % (case, r["outcome"], r["code"], r["seconds"], r["peak_mb"]),
              flush=True)
        try:
            os.remove(prefix + "_p1.ppm")
        except OSError:
            pass
    fuzz = []
    fuzz_dir = os.path.join(folder, "fuzz")
    for f in sorted(os.listdir(fuzz_dir)) if os.path.isdir(fuzz_dir) else []:
        if not f.endswith(".pdf"):
            continue
        prefix = os.path.join(TMP, "fuzz")
        r = run([ADAPTER, os.path.join(fuzz_dir, f), "1000", prefix, "1"], STABILITY_LIMIT)
        r["case"] = f
        fuzz.append(r)
        if r["outcome"] != "survives":
            print("fuzz  %-22s %-8s %s" % (f, r["outcome"], r["code"]), flush=True)
        try:
            os.remove(prefix + "_p1.ppm")
        except OSError:
            pass
    return res, fuzz


def conformance():
    folder = os.path.join(ROOT, "out", "conforme")
    with open(os.path.join(folder, "objetivos.json"), encoding="utf-8") as f:
        manifest = json.load(f)
    seed = manifest.get("semilla")
    side = 1000 if seed is None else random.Random(f"pdf-arena:{seed}:lado").choice((992, 1008))
    sys.path.insert(0, ROOT)
    import conforme
    res = []
    for name in conforme.PRUEBAS:
        target = manifest["objetivos"].get(name, conforme.PRUEBAS[name][2])
        r = measure_conformance([ADAPTER], os.path.join(folder, name + ".pdf"), side,
                                os.path.join(TMP, "conf_" + name), target)
        r.update({"test": name, "category": conforme.PRUEBAS[name][0]})
        res.append(r)
        print("conf  %-22s %-10s diff=%s mean=%s target=%s" % (name, r["verdict"], r["diff"], r["mean"],
                                                               r["target"]), flush=True)
    return res, side, seed


if __name__ == "__main__":
    ADAPTER, ROOT, TMP, RESULT = sys.argv[1:5]
    os.makedirs(TMP, exist_ok=True)
    stab, fuzz = stability()
    conf, side, seed = conformance()
    summary = {
        "adapter": ADAPTER, "seed": seed, "side": side,
        "stability": f"{sum(r['outcome'] == 'survives' for r in stab)}/{len(stab)}",
        "fuzz": f"{sum(r['outcome'] == 'survives' for r in fuzz)}/{len(fuzz)}",
        "conformance": f"{sum(r['verdict'] == 'ok' for r in conf)}/{len(conf)}",
    }
    print(json.dumps(summary, ensure_ascii=False))
    with open(RESULT, "w", encoding="utf-8") as f:
        json.dump({"summary": summary, "stability": stab, "fuzz": fuzz, "conformance": conf}, f, ensure_ascii=False,
                  indent=1)
