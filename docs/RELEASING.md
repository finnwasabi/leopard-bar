# Releasing

1. Change `<Version>` in `Directory.Build.props` and give the version a heading with the date in `CHANGELOG.md`. Merge that into `main`.
2. Wait for CI on `main`.
3. Tag that commit and push the tag:

   ```
   git tag -a v1.0.0 -m "Leopard Bar 1.0.0"
   git push origin v1.0.0
   ```

`release.yml` runs all checks again, compares the tag with the version, builds, signs, attests and publishes. Everybody who
has Leopard Bar gets the update within a day, so a tag is final: a mistake is fixed with the next version, not with a moved tag.

## The key

Updates are signed with an ECDSA P-256 key. The private half is the secret `SIGNING_KEY` of the environment `release`,
which only runs for tags that start with `v`, and the maintainer has a copy. The public half is in
`src/LeopardBar.Core/Updates/UpdateManifest.cs` and so in the program.

`scripts/sign-release.ps1` writes `update.json` with the version, the size and the SHA-256 of the installer, signs exactly
those bytes, and stops when the signature does not fit the public key in the source.

A new key reaches people only through a release that is still signed with the old one. If the old one is lost, everybody has
to install the next version by hand.
