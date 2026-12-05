from hashlib import file_digest
from pathlib import Path
from shutil import copyfileobj
from subprocess import check_call
import os
import sys
from tempfile import TemporaryDirectory
from urllib.request import urlopen
from zipfile import ZipFile


URL = "https://github.com/brettcannon/cpython-wasi-build/releases/download/v3.15.2/python-3.15.2-wasi_sdk-33.zip"
SHA256 = "b8a63559c56760bbdc310dedb74fd69d10bcbafae26b705bea0ad353ad256888"
WASMTIME = "wasmtime==51.0.0"


def main():
    root = Path(__file__).resolve().parent.parent / "artifacts" / "python"
    runtime = root / "runtime"
    runtime.mkdir(parents=True, exist_ok=True)
    if not (runtime / "python.wasm").is_file():
        with TemporaryDirectory(dir=root) as tmp:
            archive = Path(tmp) / "cpython.zip"
            with urlopen(URL, timeout=30) as response, archive.open("wb") as target:
                copyfileobj(response, target)
            with archive.open("rb") as source:
                if file_digest(source, "sha256").hexdigest() != SHA256:
                    raise SystemExit("CPython WASI archive checksum mismatch.")
            with ZipFile(archive) as package:
                package.extractall(runtime)
    host = root / "host"
    interpreter = host / ("Scripts/python.exe" if os.name == "nt" else "bin/python")
    if not interpreter.is_file():
        check_call([sys.executable, "-m", "venv", str(host)])
    check_call([str(interpreter), "-m", "pip", "--disable-pip-version-check", "install", WASMTIME])
    print("Python execution runtime installed.")


if __name__ == "__main__":
    main()
