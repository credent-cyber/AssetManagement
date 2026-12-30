# CredentHR iOS CI/CD Setup Guide (Pure GitHub Actions, Windows — No Mac, No Expo Account)

This guide sets up automated iOS builds and App Store Connect / TestFlight uploads using **pure GitHub Actions (`macos-latest`)** and **Xcode automatic cloud signing** — no Mac and no Expo/EAS account required.

---

## How Day-to-Day Releases Work

Include a release keyword in your commit message when pushing to `master` (or `main`):

| Commit message keyword | Version bump | Example |
|---|---|---|
| `[release]` or `[release:patch]` | Patch (+0.0.1) | `git commit -m "fix: attendance sync [release]"` → `1.0.0` → `1.0.1` |
| `[release:minor]` | Minor (+0.1.0) | `git commit -m "feat: leave calendar [release:minor]"` → `1.0.0` → `1.1.0` |
| `[release:major]` | Major (+1.0.0) | `git commit -m "feat: v2 redesign [release:major]"` → `1.0.0` → `2.0.0` |
| *(no keyword)* | Skipped | Normal pushes do **not** trigger an iOS build |

What `.github/workflows/ios-release.yml` does automatically:
1. Bumps `version` and `runtimeVersion` in `Mobile/package.json` and `Mobile/app.config.js`.
2. Commits the bumped version with `[skip ci]` and pushes a git tag (e.g. `ios-v1.0.1`).
3. Runs `npx expo prebuild --platform ios` + `pod install` on GitHub's `macos-latest` runner.
4. Archives, cloud-signs, and uploads the `.ipa` directly to **App Store Connect / TestFlight** using your App Store Connect API Key (`.p8`).

---

## Required GitHub Secrets

Add these 4 secrets under **Settings → Secrets and variables → Actions**:

| Secret Name | Where to find it |
|---|---|
| `APPLE_TEAM_ID` | https://developer.apple.com/account → **Membership details → Team ID** (10 characters) |
| `ASC_API_KEY_ID` | App Store Connect → **Users and Access → Integrations → App Store Connect API** (10-char Key ID) |
| `ASC_API_ISSUER_ID` | Same page → **Issuer ID** (UUID at top) |
| `ASC_API_KEY_P8_BASE64` | Base64 of your downloaded `AuthKey_XXXXXXXXXX.p8` file |

Also enable **Read and write permissions** under **Settings → Actions → General → Workflow permissions**.
