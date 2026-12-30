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

When all checks of the last commit on `main` are green, tag it and push the tag:

```bash
git fetch origin
git tag v1.2.3 origin/main
git push origin v1.2.3
```

The tag is the only place with the version. Every other build is `0.0.0-dev`.

The version must be higher than the last release, and the next patch, minor or major version after an existing tag. Otherwise the workflow stops before it publishes
anything. Nobody can move or delete a tag. When a release fails after its first image is published, use the next version.

The release workflow runs the tests, publishes an image for each `src/<Name>/Dockerfile` to Docker Hub as
`yextly/vardhall-<name>`, such as `yextly/vardhall-dependency-track-plugin`, and creates the GitHub release with the collector, its checksums and the SBOMs. A published
version is never overwritten.

## License

Contributions are licensed under the [MIT License](LICENSE).
