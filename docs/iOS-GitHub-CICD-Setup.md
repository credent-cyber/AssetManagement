# CredentHR iOS CI/CD Setup Guide (GitHub Actions + EAS, Windows — No Mac Needed)

This guide sets up automated iOS builds and App Store Connect / TestFlight deployment using **GitHub Actions** and **Expo Application Services (EAS)** entirely from a **Windows** machine.

---

## How Day-to-Day Releases Work

Once set up, simply include a release keyword in your commit message when pushing to `master` (or `main`):

| Commit message keyword | Version bump | Example |
|---|---|---|
| `[release]` or `[release:patch]` | Patch (+0.0.1) | `git commit -m "fix: attendance sync [release]"` → `1.0.0` → `1.0.1` |
| `[release:minor]` | Minor (+0.1.0) | `git commit -m "feat: leave calendar [release:minor]"` → `1.0.0` → `1.1.0` |
| `[release:major]` | Major (+1.0.0) | `git commit -m "feat: v2 redesign [release:major]"` → `1.0.0` → `2.0.0` |
| *(no keyword)* | Skipped | Normal pushes do **not** trigger an iOS build |

What the pipeline (`.github/workflows/ios-release.yml`) does automatically:
1. Bumps `version` and `runtimeVersion` in `Mobile/package.json` and `Mobile/app.config.js`.
2. Commits the version bump with `[skip ci]` and pushes a git tag (e.g., `ios-v1.0.1`).
3. Runs `eas build --platform ios --profile production --auto-submit --non-interactive` (EAS auto-increments the iOS build number remotely and uploads the `.ipa` directly to **App Store Connect / TestFlight**).

---

## One-Time Setup (All from Windows)

### Step 1: Connect your Credent GitHub repository
If you haven't already pushed this repo to your Credent GitHub org:

```powershell
cd "D:\Project\asset\Asset%20Management"
git remote add github https://github.com/<your-credent-org>/<your-repo>.git
git push github master
```

Also ensure GitHub Actions has write permissions for committing version bumps:
- In GitHub: **Settings → Actions → General → Workflow permissions** → select **Read and write permissions** → **Save**.

---

### Step 2: Create the App in App Store Connect (Browser)
1. Go to [App Store Connect](https://appstoreconnect.apple.com) → **Apps → + (New App)**.
2. Select **iOS**, enter name **CredentHR**, and select Bundle ID `com.credentinfotechsolutions.credenthr`.
3. Once created, go to **App Information** and copy the numeric **Apple ID** (e.g., `6738123456`). This is your `ASC_APP_ID`.

---

### Step 3: Create an App Store Connect API Key (Browser)
1. In App Store Connect, go to **Users and Access → Integrations → App Store Connect API**.
2. Click **+** (Generate API Key):
   - **Name:** `GitHub Actions EAS`
   - **Access:** **App Manager** (or **Admin**)
3. Copy:
   - **Issuer ID** (UUID at top of the page) → `ASC_API_ISSUER_ID`
   - **Key ID** (10-character ID next to your new key) → `ASC_API_KEY_ID`
4. Click **Download API Key** to save `AuthKey_XXXXXXXXXX.p8` (Apple only lets you download it once — keep it safe!).
5. Convert the `.p8` file to Base64 in Windows PowerShell:

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes("C:\path\to\AuthKey_XXXXXXXXXX.p8")) | Set-Clipboard
```

The Base64 string is now copied to your clipboard for `ASC_API_KEY_P8_BASE64`.

---

### Step 4: Generate iOS Signing Credentials via EAS (One-Time, from Windows PowerShell)
EAS generates your Apple Distribution Certificate and App Store Provisioning Profile in the cloud — **no Mac required**:

```powershell
cd "D:\Project\asset\Asset%20Management\Mobile"
npx eas-cli login
npx eas-cli credentials --platform ios
```

Follow the interactive prompts:
- Select **production**
- Sign in with your Apple Developer account (with 2FA)
- Choose **Set up new credentials** (let EAS create and store your Distribution Certificate & Provisioning Profile automatically)

---

### Step 5: Create an Expo Access Token
1. Go to [expo.dev](https://expo.dev) → **Account Settings → Access Tokens**.
2. Click **Create Token**, name it `GitHub Actions iOS`, and copy the token → `EXPO_TOKEN`.

---

### Step 6: Add GitHub Secrets
In your Credent GitHub repository, go to **Settings → Secrets and variables → Actions → New repository secret** and add these 5 secrets:

| Secret Name | Value |
|---|---|
| `EXPO_TOKEN` | Expo Access Token from Step 5 |
| `ASC_APP_ID` | Numeric Apple ID of CredentHR from Step 2 (e.g. `6738123456`) |
| `ASC_API_KEY_ID` | 10-character Key ID from Step 3 |
| `ASC_API_ISSUER_ID` | Issuer UUID from Step 3 |
| `ASC_API_KEY_P8_BASE64` | Base64-encoded `.p8` file contents from Step 3 |

---

### Step 7: Test Your First Automated Release!
Commit any change with `[release]` and push to your GitHub repo:

```powershell
git commit --allow-empty -m "chore: trigger first iOS App Store release [release]"
git push github master
```

Watch the progress under your GitHub repo's **Actions** tab. Within ~15–20 minutes, your build will appear in **App Store Connect → TestFlight** ready for testing or App Store submission.
