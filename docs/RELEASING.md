# Releasing

**Status: planned, not built.** CI produces unsigned MSIX packages as build artifacts today (`ci.yml` → `msix-x64`, `msix-ARM64`). Signed releases and auto-update are the R0 items still to do. This page is the design they follow (PLAN.md §6.3).

## Signing

The app is published by **Substratal Apps LLC**. The package `Publisher` in `src/Substratal.Hub/Package.appxmanifest` is `CN=Substratal Apps LLC, O=Substratal Apps LLC, L=Spokane, S=Washington, C=US`. It must match the signing certificate's subject exactly, character for character.

- **Now (1–3 admins):** a self-signed code-signing certificate, trusted once on each admin machine (`Trusted People`). It costs nothing. Create it with the manifest's subject:
  ```powershell
  $cert = New-SelfSignedCertificate -Type Custom -KeyUsage DigitalSignature `
    -Subject "CN=Substratal Apps LLC, O=Substratal Apps LLC, L=Spokane, S=Washington, C=US" `
    -FriendlyName "Substratal Hub signing" -NotAfter (Get-Date).AddYears(3) `
    -CertStoreLocation "Cert:\CurrentUser\My" `
    -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
  Export-PfxCertificate -Cert $cert -FilePath substratal-hub.pfx -Password (Read-Host -AsSecureString)
  Export-Certificate -Cert $cert -FilePath substratal-hub.cer
  ```
  The `.pfx` (private key) lives only in a GitHub Actions secret, never in the repository (`.gitignore` blocks `*.pfx`). Admin machines get only the `.cer`, imported into `Cert:\LocalMachine\TrustedPeople`. Sign with a timestamp (`signtool sign /tr`) so packages stay valid after the certificate expires. Renew before `NotAfter`.
- **Later (more admins, or outside the team):** Azure Trusted Signing (about $10/month), signed from CI with OIDC. Identity validation for Substratal Apps LLC needs its D-U-N-S number. If the issued certificate's subject differs from the value above, change the manifest `Publisher` to the issued subject before the first signed build.
- **Microsoft Store (if ever):** Partner Center, registered as a company account for Substratal Apps LLC, assigns the `Publisher` and reserves the `Identity Name` (`SubstratalApps.SubstratalHub`). Copy both into the manifest exactly. The name can't change after it's reserved.

## Distribution and updates

- MSIX plus an `.appinstaller` file in an S3 bucket behind CloudFront at `downloads.substratalapps.com`, in the API's AWS account and Terraform. The cost is about $0–1/month.
- The `.appinstaller` checks for updates on launch, so installing once from App Installer keeps every admin current.
- The GLB-03 **Update** button opens the Windows guide in the help center, which links the installer.

## Release steps (once built)

1. Bump `VersionPrefix` in `Directory.Build.props` and the `Identity Version` in `Package.appxmanifest`.
2. Merge to `main`. A `release.yml` workflow builds, signs, uploads the packages and the `.appinstaller` to S3 through OIDC, and invalidates CloudFront.
3. `docs-dispatch.yml` asks the help center to rebuild, so "What's new" shows the release.
