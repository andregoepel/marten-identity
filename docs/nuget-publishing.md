# NuGet publishing behind the Sonar gate

`nuget-prepare.yml` and `nuget-publish.yml` are the only way to publish this repository's packages.

## Release flow

1. CI and the protected `sonar-main` run succeed for the exact `main` commit (`analysisReady=true`).
2. Pushing an annotated `vX.Y.Z` tag on that commit starts **NuGet preparation**. After approval of
   `sonar-nuget-prepare`, it rechecks the Sonar evidence, rebuilds, tests and packs all three packages.
3. **NuGet verified publication** starts from `main`. After approval of `nuget-publish`, it verifies
   the prepared files again, logs in through OIDC and pushes them.

The evidence receipt expires 60 minutes after the Sonar run. Approve both steps within that time.
A failed attempt needs a new `main` commit and a new tag; never rerun an uncertain upload.

## Required configuration

- Environments `sonar-nuget-prepare` (tag `v*` only) and `nuget-publish` (branch `main` only), both
  with a required reviewer, no administrator bypass, and the secrets `SONAR_SCAN_TOKEN` and
  `SONAR_VERIFY_TOKEN`.
- A tag ruleset for `refs/tags/v*` that blocks updates and deletions, without bypass actors.
- A nuget.org trusted-publishing policy for this repository that covers all three
  `AndreGoepel.Marten.Identity*` packages: workflow `nuget-publish.yml`, environment `nuget-publish`.

After changing `nuget-prepare.yml`, update `workflowSha256` in `scripts/sonar/nuget-policy.json`.
After changing `ci.yml`, update its `fileSha256` in `scripts/sonar/main-policy.json`. Both are
SHA-256 values of the LF-normalized file.
