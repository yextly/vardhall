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
| `image` | Syft | Packages of the operating system, and tools installed without its package manager |

The tools are pinned in `npm/tool/package-lock.json` and `syft/Dockerfile`.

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
