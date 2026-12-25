# Vardhall

[![License](https://img.shields.io/github/license/yextly/vardhall)](LICENSE)

Software security hub: collects SBOMs, tracks known vulnerabilities and end-of-life dates, and shows
which products and environments are affected.

> **Status:** early design. Nothing is usable yet.

## Goals

- Complete [CycloneDX](https://cyclonedx.org) SBOMs for .NET, npm, Python and container builds
- One place to see which products and environments contain a vulnerable or unsupported component
- What could not be checked is shown as such, never as safe

## Approach

Existing tools first, our own code only where they fall short.

## Layout

```
src/      source code
tests/    tests and synthetic samples
docs/     documentation
scripts/  build and release scripts
```

## Documentation

The design and its decisions are in the [wiki](docs/wiki/Home.md).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Report vulnerabilities as described in [SECURITY.md](SECURITY.md).

## License

[MIT](LICENSE)
