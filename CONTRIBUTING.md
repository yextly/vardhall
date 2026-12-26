# Contributing

Bug reports, ideas and pull requests are welcome. Open an issue before starting a large change.
Everyone follows the [code of conduct](CODE_OF_CONDUCT.md).

## Workflow

1. Fork the repository and create a branch: `feature/<short-name>`
2. Make one focused change, with tests
3. Open a pull request that says what changes and why. A maintainer reviews and merges it

## Rules

- Prefer an existing tool or library over new code
- Dependencies must have a license compatible with MIT
- Commit subjects are short and imperative: `Add npm collector`
- Never include secrets, real SBOMs, or names of customers and internal systems. Samples are synthetic

## Releasing

1. Update `version.txt` in a pull request and merge it
2. Tag that commit on `main` with the same version: `v1.2.3`

The release workflow runs the tests, publishes an image for each `src/<Name>/Dockerfile` to Docker Hub as
`yextly/vardhall-<name>`, such as `yextly/vardhall-dependency-track-plugin`, and creates the GitHub release with the collector, its checksums and the SBOMs. A published
version is never overwritten.

## License

Contributions are licensed under the [MIT License](LICENSE).
