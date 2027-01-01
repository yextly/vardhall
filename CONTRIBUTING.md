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

## Slow checks

`chart` and `compose` install Vardhall in environments of their own on GitHub, and touch no other system. They take long, so they do not run for every change:

- **A pull request** runs them only when it changes the files of an installation, as `scripts/find-slow-checks.sh` says. Otherwise GitHub shows them as skipped, and that counts as passed
- **By hand** with "Run workflow" on the page of the workflow "Installation", for any branch
- **A release** always runs both before it publishes anything. So a change of the code that breaks the installation can be found as late as then

## Releasing

The last commit on `main` needs green checks. To know before the tag whether the installation works, start the workflow "Installation" by hand. That is optional: the release runs it too, and publishes nothing when it fails. Its version is lost then, so correct the error and use the next one.

Then tag it and push the tag:

```bash
git fetch origin
git tag v1.2.3 origin/main
git push origin v1.2.3
```

The tag is the only place with the version. Every other build is `0.0.0-dev`.

The version must be higher than the last release, and the next patch, minor or major version after an existing tag. Otherwise the workflow stops before it publishes
anything. Nobody can move or delete a tag. When a release fails after its first image is published, use the next version.

The release workflow runs the tests, publishes an image for each `src/<Name>/Dockerfile` to Docker Hub as
`yextly/vardhall-<name>`, such as `yextly/vardhall-dependency-track-plugin`, then the Helm chart to `ghcr.io/yextly/charts/vardhall`, and creates the GitHub release with the collector, its checksums, the SBOMs and the Compose project for one server. A published
version is never overwritten.

When only the job `chart` or `github-release` fails, choose "Re-run failed jobs" on the page of the run, within 7 days. It publishes the same files, so no new version is needed.

### The first release with the chart

The new package can be private, and then nobody else can download the chart. **When the job `chart` has a warning about that,** an owner of the organization does the second step, once:

1. Before the tag: open <https://github.com/organizations/yextly/settings/packages>, and check that "Package Creation" allows **Public**
2. After the workflow: open <https://github.com/orgs/yextly/packages>, choose `charts/vardhall`, then "Package settings". At the bottom, choose "Change visibility", then **Public**. It cannot be made private again
3. On the same page, under "Manage Actions access", check that this repository is there with the role "Write" or "Admin"

To see that it worked, run this on a computer that is not signed in to `ghcr.io`, with the version of the tag. It has to print that version twice:

```bash
helm show chart oci://ghcr.io/yextly/charts/vardhall --version 1.2.3 | grep -i version:
```

Until it is public, each release has the warning.

## License

Contributions are licensed under the [MIT License](LICENSE).
