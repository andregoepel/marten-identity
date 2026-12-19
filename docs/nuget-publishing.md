# NuGet publishing behind the Sonar gate

Status: **standby**. Releases still use `pack-and-publish` in `.github/workflows/ci.yml`.
`nuget-prepare.yml` and `nuget-publish.yml` are disabled by `false &&` in their job conditions.

## Target flow

1. CI and the protected `sonar-main` run succeed for the exact `main` commit (`analysisReady=true`).
2. Pushing an annotated `vX.Y.Z` tag on that commit starts **NuGet preparation**. After approval of
   `sonar-nuget-prepare`, it rechecks the Sonar evidence, rebuilds, tests and packs all three packages.
3. **NuGet verified publication** starts from `main`. After approval of `nuget-publish`, it verifies
   the prepared files again, logs in through OIDC and pushes them.

The evidence receipt expires 60 minutes after the Sonar run. Approve both steps within that time.
A failed attempt needs a new `main` commit and a new tag; never rerun an uncertain upload.

## Activation

GitHub assigns the preparation workflow ID only once the file is on `main`, so activation is a
separate pull request.

1. Create the environments `sonar-nuget-prepare` (tag `v*` only) and `nuget-publish` (branch `main`
   only). Both need a required reviewer, no administrator bypass, and the secrets
   `SONAR_SCAN_TOKEN` and `SONAR_VERIFY_TOKEN`.
2. Add a tag ruleset for `refs/tags/v*` that blocks updates and deletions, without bypass actors.
3. In the activation pull request:
   - replace the placeholder workflow ID `0` in `nuget-publish.yml` and remove both `false &&` guards;
   - add `scripts/sonar/nuget-policy.json` with that ID and the SHA-256 of the LF-normalized
     `nuget-prepare.yml`;
   - remove `pack-and-publish` from `ci.yml` and update its `fileSha256` in
     `scripts/sonar/main-policy.json`.
4. Right after that merge, change the nuget.org trusted-publishing policy of this repository from
   `ci.yml` to workflow `nuget-publish.yml` with environment `nuget-publish`. It must cover all three
   `AndreGoepel.Marten.Identity*` packages.
