"""Read-only USB ADB benchmark for JPEGs and one large file in Camera."""

import concurrent.futures
import shlex
import shutil
import subprocess
import threading
import time

adb = shutil.which("adb")
if not adb:
    raise SystemExit("adb unavailable")
base = [adb, "-d"]
connection = subprocess.run(base + ["get-state"], capture_output=True, text=True, timeout=8)
if connection.returncode != 0 or connection.stdout.strip() != "device":
    raise SystemExit(connection.stderr.strip() or "Connect one authorized USB ADB device.")

root = "/sdcard/DCIM/Camera"
scan = f"find {shlex.quote(root)} -maxdepth 1 -type f -exec stat -c '%s %n' {{}} +"
result = subprocess.check_output(base + ["shell", scan], text=True, encoding="utf-8", timeout=8)
rows = []
for line in result.splitlines():
    size, _, path = line.partition(" ")
    if size.isdecimal() and path.startswith(root + "/") and int(size) > 0:
        rows.append((int(size), path))
print(f"Camera files={len(rows)}", flush=True)


def transfer(items, timeout_seconds=12):
    expected = sum(size for size, _ in items)
    command = "cat -- " + " ".join(shlex.quote(path) for _, path in items)
    start = time.perf_counter()
    with subprocess.Popen(base + ["exec-out", command], stdout=subprocess.PIPE) as proc:
        timed_out = threading.Event()

        def stop_transfer():
            if proc.poll() is None:
                timed_out.set()
                proc.kill()

        watchdog = threading.Timer(timeout_seconds, stop_transfer)
        watchdog.start()
        try:
            first = proc.stdout.read(1)
            first_ms = (time.perf_counter() - start) * 1000
            number = len(first)
            while block := proc.stdout.read(256 * 1024):
                number += len(block)
            exit_code = proc.wait()
            elapsed = time.perf_counter() - start
            if timed_out.is_set() or exit_code != 0 or number != expected:
                reason = f"timeout after {timeout_seconds}s" if timed_out.is_set() else f"adb exit={exit_code}"
                raise RuntimeError(
                    f"{reason}: received {number} of {expected} bytes in {elapsed:.3f}s "
                    f"({number / elapsed / 1e6:.1f} MB/s before stopping)"
                )
        finally:
            watchdog.cancel()
    return number, elapsed, first_ms


images = sorted(
    (row for row in rows if 300 * 1024 <= row[0] <= 4 * 1024**2 and row[1].lower().endswith((".jpg", ".jpeg"))),
    key=lambda row: row[1],
)[:15]


def measure(name, jobs, workers):
    start = time.perf_counter()
    with concurrent.futures.ThreadPoolExecutor(max_workers=workers) as executor:
        results = list(executor.map(transfer, jobs))
    elapsed = time.perf_counter() - start
    total_bytes = sum(result[0] for result in results)
    print(f"JPEG {name} count={len(images)} bytes={total_bytes} sec={elapsed:.3f} first_ms={results[0][2]:.1f}",
          flush=True)


failed = False
if images:
    jobs = [[image] for image in images]
    cases = [("sequential", jobs, 1), ("parallel-2", jobs, 2), ("batched", [images], 1)]
    for name, case_jobs, workers in cases + cases[::-1]:
        try:
            measure(name, case_jobs, workers)
        except RuntimeError as error:
            print(f"JPEG {name} failed: {error}", flush=True)
            failed = True
            break
else:
    print("No suitable JPEG files", flush=True)

large_files = [row for row in rows if 64 * 1024**2 <= row[0] <= 750 * 1024**2]
if large_files:
    large_file = min(large_files, key=lambda row: abs(row[0] - 480_000_000))
    print(f"Large transfer started: bytes={large_file[0]}, timeout=60s", flush=True)
    try:
        size, elapsed, first = transfer([large_file], timeout_seconds=60)
        print(f"Large bytes={size} sec={elapsed:.3f} MB/s={size / elapsed / 1e6:.1f} "
              f"first_ms={first:.1f}", flush=True)
    except RuntimeError as error:
        print(f"Large transfer failed: {error}", flush=True)
        failed = True
else:
    print("No file between 64 and 750 MiB in Camera", flush=True)

if failed:
    raise SystemExit(1)
