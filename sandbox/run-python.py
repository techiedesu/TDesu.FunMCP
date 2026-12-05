import json
from pathlib import Path
import sys


MAX_FRAME = 256 * 1024


class ProtocolOutput:
    def __init__(self):
        self.pending = bytearray()
        self.overflow = False

    def write(self, data):
        if self.overflow:
            return -1
        start = 0
        while start < len(data):
            end = data.find(b"\n", start)
            stop = len(data) if end < 0 else end + 1
            if len(self.pending) + stop - start > MAX_FRAME:
                self.pending.clear()
                self.overflow = True
                return -1
            self.pending.extend(memoryview(data)[start:stop])
            if end >= 0:
                sys.stdout.buffer.write(self.pending)
                sys.stdout.buffer.flush()
                self.pending.clear()
            start = stop
        return len(data)


def run(output):
    from wasmtime import Config, Engine, Linker, Module, Store, WasiConfig

    sandbox = Path(__file__).resolve().parent
    runtime = sandbox.parent / "artifacts" / "python" / "runtime"
    config = Config()
    config.consume_fuel = True
    config.wasm_exceptions = True
    engine = Engine(config)
    store = Store(engine)
    store.set_fuel(2_000_000_000)

    wasi = WasiConfig()
    wasi.argv = ["/runtime/python", "-B", "-P", "-S", "-u", "-c", (sandbox / "python-guest.py").read_text(encoding="utf-8")]
    wasi.env = [("PYTHONHOME", "/runtime"), ("PYTHONUTF8", "1")]
    wasi.preopen_dir(str(runtime / "lib"), "/runtime/lib", fs_mutable=False)
    wasi.inherit_stdin()
    wasi.stdout_custom = output.write
    wasi.stderr_custom = len
    store.set_wasi(wasi)
    linker = Linker(engine)
    linker.define_wasi()
    instance = linker.instantiate(store, Module.from_file(engine, str(runtime / "python.wasm")))
    instance.exports(store)["_start"](store)


def fail(message):
    print(json.dumps({"type": "error", "error": message}), flush=True)


output = ProtocolOutput()
try:
    run(output)
except Exception as error:
    if output.overflow:
        fail("Python worker exceeded its protocol output limit.")
    elif "all fuel consumed" in str(error):
        fail("Python execution limit exceeded the WASM fuel budget.")
    else:
        print(str(error), file=sys.stderr, flush=True)
        fail("Python WASI worker failed. Run npm run setup:python and check the runtime installation.")
else:
    if output.overflow:
        fail("Python worker exceeded its protocol output limit.")
