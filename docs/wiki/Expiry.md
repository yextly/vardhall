# Expiry

What nobody uploads, reports or renews any more is probably obsolete. So everything counts for some time only, 30 days [by default](Limits.md), and the pages say what ends.

**In this version it only counts.** Nothing becomes inactive by itself.

## What has a time

| Starts the time | Of |
| --- | --- |
| [`vardhall upload`](Commands.md#upload) | The build |
| [`vardhall link`](Commands.md#link) | What the command names, in that environment or cluster |
| [`vardhall renew`](Commands.md#renew) | The build, or everything that was reported for an environment or a cluster |

- **What is inside counts as long as what holds it.** An environment holds its bundles, a bundle its containers, and a container its applications. Something shared stays until the last one that holds it ends
- The newest build of each name and of each version line stays without a time, and so does everything inside
- A cluster SBOM has no time either, because a cluster has one version. What was reported for the cluster has one
- `--days 90` gives more time. A later call without it never makes that shorter

A bundle also stays while one of its containers runs, because it says what is inside. This does not hold the rest of the bundle.

So a weekly pipeline that runs `vardhall link` for each environment and each cluster is enough. For a delivery that nobody runs yet, use `vardhall renew bundles/contoso-suite/7.1 --days 90`.

## What the pages show

The page "Expiry" lists what ends in the next 7 days ([by default](Limits.md)) and what is over already. The overview, the environment and the build say it too. **Nothing is over before that was shown for the whole 7 days,** also with `--days 1`. Time when Vardhall was stopped does not count.

When a report about an environment is over, something else can run there now. Until somebody takes it away with `vardhall unlink`, its builds are still in use.

Some builds stay although their time is over, because of a doubt, and the page says why:

- Nothing says which [applications are inside](Commands.md#which-applications-are-inside-a-container) of a container that runs, so it could be any of them
- The latest entry of that name has no SBOM, because its upload failed

An administrator can turn it off on the same page. Then the pages do not say what ends.

## After an update

Every active build and every report gets the full time when the new version starts. The limit `environment-age-days` is gone, and `expiry-days` takes its place with the default.
