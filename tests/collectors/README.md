# Collector tests

Runs the existing SBOM tools on synthetic samples, in containers, and compares the result with lists checked by hand.
Upgrade a tool only when these tests pass.

```powershell
Invoke-Pester tests/collectors
```

It needs Docker, PowerShell 7.4 and Pester 5.5.

| Folder | Tool | What the sample covers |
| --- | --- | --- |
| `npm` | CycloneDX npm | Workspaces, development packages, two versions of one package, an alias, a peer dependency out of range |
| `python` | CycloneDX Python | Indirect packages, an extra, a package only for Windows, names written in different ways, development packages |
| `image` | Syft | Packages of the operating system, and tools installed without its package manager |

The tools are pinned in `npm/tool/package-lock.json`, `python/tool/requirements.txt` and `syft/Dockerfile`.

## Syft

```bash
SYFT_FILE_METADATA_SELECTION=none syft my-image --output cyclonedx-json=image.cdx.json
```

- The setting leaves out the single files. The tests check that all packages are still there

## npm

```bash
cyclonedx-npm --package-lock-only --ignore-npm-errors --output-reproducible --output-file app.cdx.json
```

- It reads `package.json` and `package-lock.json`. Nothing is installed
- Without `--ignore-npm-errors` it stops at a peer dependency out of range, which is common in real projects
- With it, a damaged lock file can give a nearly empty SBOM and exit code 0. Run it after the build, which has already
  proved that the lock file is good
- Do not run `npm install` again on the sample: it repairs the peer dependency that the test needs. To rebuild the lock
  file, add `--package-lock-only --legacy-peer-deps`

## Python

```bash
python -m venv --without-pip app-env
pip --python app-env/bin/python install --requirement requirements.txt
cyclonedx-py environment --output-reproducible --output-file app.cdx.json app-env/bin/python
```

- It lists what is installed in the environment. Use a new one with only the packages of the application: development
  packages are listed too, and nothing marks them
- Without `--without-pip`, pip is listed as well
- Install the tool in another environment, or it lists itself
- Use the operating system and the Python version of the target: they decide which packages are installed
- `cyclonedx-py requirements` is not enough. It lists only the lines of the file: no indirect packages, and also the
  packages meant for another operating system
- The sample is installed from lock files with hashes. To rebuild them, run this in `python/sample` with uv 0.14.0, then
  check `expected.txt` again:

```bash
uv pip compile --universal --python-version 3.15 --generate-hashes --no-annotate requirements.txt -o requirements.lock
uv pip compile --universal --python-version 3.15 --generate-hashes --no-annotate requirements-dev.txt -o requirements-dev.lock
```
