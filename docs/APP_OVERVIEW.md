# CredentHR — Complete Application & Architecture Overview

---

## 1. High-Level Architecture

### Plain-English Summary
**CredentHR** is an enterprise HRMS, Attendance, Leave Management, and Asset Tracking platform built for Credent Infotech Solutions and its group companies. Employees use the React Native (Expo) mobile app to record daily attendance (with GPS geofencing and facial verification), view work schedules, apply for and track leave requests, chat in real time via Microsoft Teams / Graph integration, view team hierarchies, and participate in peer recognition and performance leaderboards. Administrators and HR personnel access a Blazor WebAssembly portal (or backend APIs) to manage assets, configure work locations and shifts, process approvals, and generate operational reports.

### Architecture Connection Diagram

```
+-------------------------------------------------------------------------------+
|                             CREDENTHR MOBILE APP                              |
|   (React Native 0.86.2 / Expo 57.0.10 - Android & iOS with VisionCamera)      |
+------------------------------------+------------------------------------------+
                                     |
                 HTTPS REST (JWT + X-Api-Key) / WSS (SignalR)
                                     |
                                     v
+-------------------------------------------------------------------------------+
|                       CREDENTHR ASP.NET CORE BACKEND                          |
|                       (.NET 9.0.2 - Web / REST API)                           |
+-------------------+--------------------+--------------------+-----------------+
| Auth & Security   | Background Workers | External & Modules | Realtime Engine |
| - MSAL SSO / JWT  | - TimedHostedServ. | - Attendance       | - SignalR Hubs  |
| - ApiKey Filter   | - AttendanceRemind.| - Leave / Holidays |   (/teamsChatHub|
| - CurrentEmpAcc.  | - GraphSubscript.  | - Announcements    |    /notifHub)   |
| - ReportingLines  | - RefMailScheduler | - Assets / Onboard |                 |
+-------------------+--------------------+--------------------+-----------------+
          |                   |                     |                  |
          v                   v                     v                  v
+-------------------+  +--------------------+ +---------------+  +--------------+
|   MySQL / SQLite  |  |  Microsoft Graph   | |  Azure AD     |  |  Expo Push   |
|  - AppDbContext   |  |  - Teams Chat / Msg| |  (MSAL SSO /  |  |  Gateway     |
|  - AuthDbContext  |  |  - SharePoint Lists| |   OAuth2.0)   |  |  (Push Notif)|
+-------------------+  +--------------------+ +---------------+  +--------------+
```

### End-to-End Technology Stack & Exact Versions

| Component | Technology | Version (from Project Files) |
|---|---|---|
| **Mobile Framework** | React Native | `0.86.2` (React `19.2.3`) |
| **Mobile Toolchain** | Expo SDK | `~57.0.10` (Expo Dev Client `~57.0.10`) |
| **Mobile Camera & AI**| VisionCamera + FaceDetector | `react-native-vision-camera ^4.7.3`, `face-detector ^1.10.2` |
| **Mobile Graphics** | Shopify React Native Skia | `2.6.2` |
| **Mobile Real-Time** | Microsoft SignalR Client | `@microsoft/signalr ^10.0.11` |
| **Mobile Auth Client**| React Native MSAL | `react-native-msal ^4.0.4` |
| **Backend Framework**| ASP.NET Core (.NET Web SDK) | `.NET 9.0` (`net9.0`, SDK `9.0.2`) |
| **ORM / Database** | Entity Framework Core / Pomelo | `Microsoft.EntityFrameworkCore 9.0.2`, `Pomelo.MySql 9.0.0` |
| **Enterprise Auth** | Azure.Identity / MSAL .NET | `Azure.Identity 1.21.0`, `Microsoft.Identity.Client 4.87.0` |
| **Enterprise Cloud** | Microsoft Graph API SDK | `Microsoft.Graph 4.54.0` |
| **Logging Engine** | Serilog | `Serilog 3.1.1`, `Serilog.Extensions.Logging 8.0.0` |
| **Web Portal** | Blazor WebAssembly | `Microsoft.AspNetCore.Components.WebAssembly.Server 9.0.2` |

---

## 2. Mobile Application (`Mobile/`)

### Folder Structure Overview

```
Mobile/
├── App.js                     # Root component: Session restoration, state stores, navigation, modals
├── app.config.js              # Expo dynamic configuration (MSAL, permissions, plugins, scheme)
├── index.js                   # Application entry registration with registerRootComponent
├── package.json               # Dependencies and postinstall native patch scripts
├── Components/                # UI Screens, modals, and modular reusable widgets
├── Services/                  # Business logic, API network layer, auth, push, and offline queues
├── assets/                    # Static image assets, icons, fonts, and sound files
├── android/                   # Native Android generated project code (Gradle, Manifest, Kotlin)
├── patches/                   # Native patches for MSAL and VisionCamera builds
├── scripts/                   # Post-install automation scripts (MSAL patch, camera fixes)
├── src/                       # Design tokens, theme scaling (`normalize`), runtime API config
└── utils/                     # Time parsers, date formatters, and coordinate math helpers
```
 
### Core Libraries & In-App Usage

* **`react-native-vision-camera` (`^4.7.3`) & `react-native-vision-camera-face-detector` (`^1.10.2`)**:
  - Used in [`AttendancecheckinScreen.js`](file:///c:/Users/Asset%20Management/Mobile/Components/AttendancecheckinScreen.js) and [`AttendancecheckoutScreen.js`](file:///c:/Users/Asset%20Management/Mobile/Components/AttendancecheckoutScreen.js) for live camera streams, real-time facial feature detection, head-tilt validation, and capturing compressed 800px selfie photos.
* **`@shopify/react-native-skia` (`2.6.2`)**:
  - Used in [`AttendancecheckinScreen.js`](file:///c:/Users/Asset%20Management/Mobile/Components/AttendancecheckinScreen.js) to render dynamic animated oval face guides and high-performance visual target overlays over the camera viewfinder.
* **`react-native-msal` (`^4.0.4`)**:
  - Used in [`Services/msal.js`](file:///c:/Users/Asset%20Management/Mobile/Services/msal.js) and [`LoginScreen.js`](file:///c:/Users/Asset%20Management/Mobile/Components/LoginScreen.js) to facilitate single sign-on (SSO) authentication against corporate Microsoft Azure Active Directory.
* **`@microsoft/signalr` (`^10.0.11`)**:
  - Used in [`Services/teamsSignalR.js`](file:///c:/Users/Asset%20Management/Mobile/Services/teamsSignalR.js) and [`Components/Chat.js`](file:///c:/Users/Asset%20Management/Mobile/Components/Chat.js) to connect to `/teamsChatHub` for instantaneous message delivery and typing indicators.
* **`expo-location` (`~57.0.7`)**:
  - Used in [`AttendancecheckinScreen.js`](file:///c:/Users/Asset%20Management/Mobile/Components/AttendancecheckinScreen.js) and [`App.js`](file:///c:/Users/Asset%20Management/Mobile/App.js) to retrieve high-accuracy GPS coordinates for office geofence boundary validation.
* **`expo-image-manipulator` (`~57.0.9`)**:
  - Used in check-in/check-out capture routines to downscale camera output images to 800px width at 70% JPEG quality, minimizing storage and network payload.
* **`@react-native-async-storage/async-storage` (`2.2.0`)**:
  - Used across [`Services/api.js`](file:///c:/Users/Asset%20Management/Mobile/Services/api.js), [`Services/offlineQueue.js`](file:///c:/Users/Asset%20Management/Mobile/Services/offlineQueue.js), and [`App.js`](file:///c:/Users/Asset%20Management/Mobile/App.js) to persist session JWT tokens, user profiles, offline punches, and company settings.
* **`@react-native-community/netinfo` (`12.0.1`)**:
  - Used in [`App.js`](file:///c:/Users/Asset%20Management/Mobile/App.js) to detect internet connectivity resumption and automatically trigger offline punch synchronization.

### Major Screens & Key Functions

| Screen / Component | File | Primary Responsibility & Key Functions |
|---|---|---|
| **Root Shell** | [`App.js`](file:///c:/Users/Asset%20Management/Mobile/App.js) | Session restoration, centralized state, custom navigation stack, notification banners, background fetch registration. |
| **Login** | [`LoginScreen.js`](file:///c:/Users/Asset%20Management/Mobile/Components/LoginScreen.js) | Azure AD SSO login via MSAL, manual token validation, and initial onboarding redirection. |
| **Home** | [`Home.js`](file:///c:/Users/Asset%20Management/Mobile/Components/Home.js) | Dashboard summary: daily attendance status card, quick-action check-in/out, live mood logger, upcoming celebrations, and announcements. |
| **Attendance Check-In** | [`AttendancecheckinScreen.js`](file:///c:/Users/Asset%20Management/Mobile/Components/AttendancecheckinScreen.js) | Geofence verification (`verifyLocation`), facial feature detection (`onFacesDetected`), photo capture & compression (`captureSelfieAndCheckIn`), offline queue fallback (`queueOfflinePunch`). |
| **Attendance Check-Out** | [`AttendancecheckoutScreen.js`](file:///c:/Users/Asset%20Management/Mobile/Components/AttendancecheckoutScreen.js) | Open-session evaluation, overtime/duration calculation, selfie photo capture, and check-out submission. |
| **Attendance Hub** | [`Attendance.js`](file:///c:/Users/Asset%20Management/Mobile/Components/Attendance.js) | Today's timeline, dynamic "On Time" vs "Late by Xm" evaluation (`calculateLateMinutes`), break start/stop toggling, monthly hour summaries. |
| **Attendance History**| [`AttendanceHistory.js`](file:///c:/Users/Asset%20Management/Mobile/Components/AttendanceHistory.js) | Historical monthly calendars, daily punch times, working hours, and regularization requests. |
| **Leave Management** | [`Leave.js`](file:///c:/Users/Asset%20Management/Mobile/Components/Leave.js) | Leave balance tracking, multi-type leave applications (Casual, Sick, Earned), and manager approval workflows. |
| **Manager Hierarchy** | [`ManagerHeirarchy.js`](file:///c:/Users/Asset%20Management/Mobile/Components/ManagerHeirarchy.js) | Visual org chart: skip-level manager, direct manager, peers, and direct reports (`api.getTeamStructure`). |
| **Profile** | [`Profile.js`](file:///c:/Users/Asset%20Management/Mobile/Components/Profile.js) | User profile details, employee ID, designation, reporting manager, and offline queue status inspection. |
| **Chat** | [`Chat.js`](file:///c:/Users/Asset%20Management/Mobile/Components/Chat.js) | Real-time chat list, 1-on-1 Teams conversations, message sending with attachments, and SignalR live updates. |
| **Leaderboard** | [`LeaderboardScreen.js`](file:///c:/Users/Asset%20Management/Mobile/Components/LeaderboardScreen.js) | Monthly performance rankings, attendance regularity scoring, and peer review feedback submission. |

### API Client Functions ([`Mobile/Services/api.js`](file:///c:/Users/Asset%20Management/Mobile/Services/api.js))

| Exported Function | HTTP Method & Backend Endpoint | Description & Usage |
|---|---|---|
| `login(email, token)` | `POST /api/external/auth/login` | Exchanges MSAL token for AM backend JWT access & refresh tokens. |
| `fetchAssetMgmtProfile()` | `GET /api/external/users/me` | Fetches full authenticated user profile, designation, and active reporting manager. |
| `getTodayAttendance()` | `GET /api/external/attendance/today` | Retrieves today's punch records, check-in time, break status, and `lateMinutes`. |
| `checkIn(data)` | `POST /api/external/attendance/check-in` | Submits check-in punch with latitude, longitude, and base64 selfie image. |
| `checkOut(data)` | `POST /api/external/attendance/check-out` | Submits check-out punch with location and base64 selfie image. |
| `startBreak()` | `POST /api/external/attendance/break/start` | Records break commencement timestamp. |
| `endBreak()` | `POST /api/external/attendance/break/end` | Records break conclusion and computes break duration. |
| `getTeamStructure(empId)`| `GET /api/external/users/team[/{id}]` | Loads organizational hierarchy tree for the user or target employee. |
| `getLeaveBalances()` | `GET /api/external/leave/my` | Retrieves employee's active leave balances and recent requests. |
| `applyLeave(payload)` | `POST /api/external/leave/apply` | Submits a new leave application to the backend and SharePoint. |
| `decideLeave(id, decision)`| `POST /api/external/leave/{id}/decide` | Manager action to approve or reject a subordinate's leave request. |
| `getLeaderboard()` | `GET /api/external/performance/leaderboard` | Loads company-wide monthly performance rankings. |
| `submitFeedback(payload)`| `POST /api/external/performance/feedback` | Submits manager/peer monthly evaluation rating. |
| `registerPushToken(token)`| `POST /api/external/users/push-token` | Registers device Expo push token for user email. |

### Navigation & State Architecture

* **Navigation Implementation:**
  - The app uses a custom history-stack state manager within [`App.js`](file:///c:/Users/Asset%20Management/Mobile/App.js): `currentScreen` and `navigationHistory`.
  - Calling `navigation.navigate(screenName, params)` pushes the new screen to `navigationHistory`.
  - **Android Hardware Back Button:** Handled via React Native `BackHandler`. Pressing the hardware back button pops the last screen from `navigationHistory` until reaching `"Home"`, upon which an exit confirmation prompt is presented.
* **App-Wide State Management:**
  - State is lifted to [`App.js`](file:///c:/Users/Asset%20Management/Mobile/App.js) (`userInfo`, `todayAttendance`, `leaveRequests`, `companySettings`, `notifications`).
  - Persistent state is stored in `AsyncStorage` (`accessToken`, `amAccessToken`, `userProfile`, `todayAttendance`, `companySettings`) and rehydrated during splash screen mounting.

---

## 3. Backend Architecture (`AssetManagement/Server/`)

### Project & Solution Structure

```
AssetManagement.sln
├── AssetManagement/
│   ├── Server/                        # ASP.NET Core 9.0 REST API & Blazor host
│   │   ├── Controllers/Api/           # Standard and External API controllers
│   │   ├── Modules/                   # Domain modules (Attendance, Leave, Announcements, Performance)
│   │   ├── Security/                  # CurrentEmployeeAccessor, ReportingLines, ScopedQuery, RBAC
│   │   ├── Service/                   # MSAL Graph, Push notifications, Background services
│   │   └── Program.cs                 # DI container, middleware pipeline, authentication setup
│   ├── Client/                        # Blazor WebAssembly frontend client
│   └── Shared/                        # Shared DTOs, Enums, and ViewModels (AssetManagement.Dto)
├── AssetManagement.DataContext/       # EF Core AppDbContext & AuthDbContext schemas
├── AssetManagement.DataContext.MySqlMigrations/ # MySQL schema migration assemblies
├── AssetManagement.Repositories/      # Repository implementations for data operations
└── AssetManagement.Tests/             # xUnit test suites (Attendance, Leave, Security, Reporting)
```

### Backend Controllers & Endpoints

#### External Mobile API Controllers (`Controllers/Api/External/`)
* [`ExternalAuthController.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Controllers/Api/External/ExternalAuthController.cs):
  - `POST /api/external/auth/login`: Authenticates partner/MSAL SSO token and issues JWT access tokens.
  - `POST /api/external/auth/refresh`: Exchanges refresh token for a new access token.
* [`ExternalUsersController.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Controllers/Api/External/ExternalUsersController.cs):
  - `GET /api/external/users/me`: Returns profile of current user with active reporting manager.
  - `GET /api/external/users/team`: Returns reporting structure (skip-level, manager, self, peers, reports).
  - `POST /api/external/users/manager`: Updates employee reporting manager and syncs to SharePoint.
  - `POST /api/external/users/push-token`: Registers device Expo push notification token.
  - `GET /api/external/users/celebrations`: Returns upcoming birthdays and work anniversaries.
* [`ExternalAttendanceController.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Controllers/Api/External/ExternalAttendanceController.cs):
  - `GET /api/external/attendance/today`: Retrieves today's punch state, break records, and late minutes.
  - `POST /api/external/attendance/check-in`: Validates geofence and records check-in with selfie photo.
  - `POST /api/external/attendance/check-out`: Validates session and records check-out with selfie photo.
  - `POST /api/external/attendance/break/start` & `/break/end`: Records employee break sessions.
  - `GET /api/external/attendance/my-history`: Returns month-by-month attendance history.
  - `GET /api/external/attendance/late-cutoff`: Returns configured check-in grace period and cutoffs.
* [`ExternalLeaveController.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Controllers/Api/External/ExternalLeaveController.cs):
  - `GET /api/external/leave/my`: Returns current user's leave balances and applications.
  - `GET /api/external/leave/types`: Returns company leave types (Casual, Sick, Earned, etc.).
  - `POST /api/external/leave/apply`: Submits a new leave request.
  - `POST /api/external/leave/{id}/decide`: Approves or rejects a subordinate's leave request.
* [`ExternalPerformanceController.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Controllers/Api/External/ExternalPerformanceController.cs):
  - `GET /api/external/performance/leaderboard`: Returns monthly ranked leaderboard.
  - `POST /api/external/performance/feedback`: Submits rating and review feedback for an employee.

#### Internal & Web Portal API Controllers (`Controllers/Api/`)
* [`AuthorizeController.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Controllers/Api/AuthorizeController.cs): Web portal login, register, password reset, and session management.
* [`EmployeeController.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Controllers/Api/EmployeeController.cs): CRUD operations for employee records.
* [`AssetController.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Controllers/Api/AssetController.cs): Physical hardware asset inventory management.
* [`AllocationController.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Controllers/Api/AllocationController.cs): Allocating and unallocating assets to employees.
* [`ReportController.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Controllers/Api/ReportController.cs): Excel report generators for attendance, assets, and audits.

### Background & Scheduled Services

| Service Name | Trigger / Interval | Core Responsibilities |
|---|---|---|
| [`TimedHostedService.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/TimedHostedService.cs) | Daily at `RunAt` (default `00:00`) | 1. Sends onboarding reference reminder emails.<br>2. Auto-promotes employees from Probation to Permanent (`ProbationMonths`).<br>3. Purges expired face photos past retention window (`Attendance:PhotoRetentionDays`).<br>4. Auto-closes forgotten open attendance sessions.<br>5. Dispatches daily birthday and anniversary greetings. |
| [`AttendanceReminderBackgroundService.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Modules/Attendance/AttendanceReminderBackgroundService.cs) | Every 1 minute | 1. **Check-In Reminder (+10m):** Fires 10m after shift start for unpunched employees (skips leave/holidays).<br>2. **Check-Out Reminder (+5m):** Fires 5m after shift end for open punches (skips checked-out). |
| [`ReferenceMailBackgroundService.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Service/ReferenceMailBackgroundService.cs) | Periodic hourly | Evaluates pending candidate onboarding background references and schedules verification emails. |
| [`GraphSubscriptionBackgroundService.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Service/GraphSubscriptionBackgroundService.cs) | Periodic hourly | Auto-renews Microsoft Graph webhook subscriptions to ensure real-time SharePoint change alerts. |

### Database Architecture & Entity Relationships

* **`AppDbContext`** (Operational Data):
  - `Employee`: Master employee table. Contains `Id`, `EmployeeId` (code), `EmailId`, `ReportingTo`, `ManagerId`, `Status` (`Permanent`, `Probation`, `Resigned`), `DateOfJoin`, and `CompanyCode`.
  - **Duplicate / Rejoined Employee Pattern:** When an employee resigns and rejoins, multiple rows exist. Lookups strictly order by active records first (`OrderBy(e => e.Status == EmployeeStatus.Resigned ? 1 : 0).ThenByDescending(e => e.DateOfJoin)`).
  - `Shift` & `AttendanceProfile`: Work timings, grace periods, and employee-shift bindings.
  - `AttendanceDay` & `AttendanceEvent`: Daily attendance summary, punch timestamps, lat/long coordinates, and photo file references.
  - `LeaveRequest` & `LeaveBalance`: Leave allocations, requested dates, and approval states.
* **`AuthDbContext`** (Identity Data):
  - `ApplicationUser`, `ApplicationRole`, `ApplicationUserRole`, and `RolePermission`: Identity user accounts, JWT tokens, and RBAC granular permissions.

### Authentication & Authorization System

1. **Mobile Requests:**
   - Require header `X-Api-Key: am_live_...` validated by [`ApiKeyAttribute`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Security/ApiKeyAttribute.cs) against configured API scopes (`profile.read`, `attendance.punch`, etc.).
   - Require `Authorization: Bearer <JWT Token>` validated by the JWT Bearer authentication scheme.
2. **Current Employee Resolution ([`CurrentEmployeeAccessor.cs`](file:///c:/Users/Asset%20Management/AssetManagement/Server/Security/CurrentEmployeeAccessor.cs)):**
   - Resolves claims (`ClaimTypes.Email`, `preferred_username`) to the active `Employee` record in `AppDbContext`.

---

## 4. End-to-End Data Flow Examples

### 1. Check-In with Selfie & GPS Verification
```
[Mobile App]
  1. Captures GPS location via expo-location and detects face via VisionCamera.
  2. Compresses selfie to 800px width JPEG (~70 KB).
  3. POST /api/external/attendance/check-in with Lat, Long, Base64 Photo.
      │
      ▼
[Server: ExternalAttendanceController.CheckIn]
  4. CurrentEmployeeAccessor resolves active Employee record.
  5. AttendanceService verifies GPS against EmployeeWorkLocation geofence.
  6. AttendancePhotoService writes selfie bytes to App_Data/AttendancePhotos/<guid>.jpg.
  7. Inserts/Updates AttendanceDay and records CheckInAt timestamp.
      │
      ▼
[Response & UI Update]
  8. Returns HTTP 200 with attendance record.
  9. Mobile updates todayAttendance state and switches UI to "Checked In" status.
```

### 2. Leave Request & Approval Flow
```
[Mobile: Employee Applies]
  1. Employee submits dates, leave type, and reason via POST /api/external/leave/apply.
  2. LeaveService validates balance and writes LeaveRequest with Status = Pending.
  3. LeaveManagementService creates corresponding item in SharePoint Leave list.
      │
      ▼
[Mobile: Manager Decides]
  4. Manager opens Leave Approvals screen (GET /api/external/leave/team).
  5. Manager taps "Approve" (POST /api/external/leave/{id}/decide with Decision = Approved).
  6. Backend updates LeaveRequest.Status = Approved, decrements LeaveBalance.
  7. PushNotificationService alerts employee: "Your leave request was approved!".
```

### 3. Real-Time Chat Message via SignalR
```
[Mobile: Sender]
  1. Types message in Chat.js and sends via api.sendChatMessage(chatId, text).
  2. Backend GraphChatService posts message to Microsoft Teams channel/chat.
      │
      ▼
[Server: SignalR Hub]
  3. GraphWebhookController receives Microsoft Graph notification.
  4. TeamsChatHub dispatches ReceiveChatMessage payload to connected clients.
      │
      ▼
[Mobile: Receiver]
  5. teamsSignalR.js listener receives payload and appends new message bubble in Chat.js.
```

---

## 5. Common Errors & Troubleshooting Guide

### 1. Backend Fails to Start
* **Symptom:** Process exits immediately with error or HTTP 500.30 in IIS.
* **Common Causes:**
  - **Missing JWT Key:** `Jwt:Key` in `appsettings.json` must be at least 32 characters (256-bit).
  - **Database Connection Failure:** MySQL/SQLite connection string is invalid or DB server is offline.
  - **KeyPath Permissions:** `DataProtection:KeyPath` directory is not writable by the application pool user.
* **Troubleshooting Action:** Check `appsettings.json` and inspect stdout logs in `logs/stdout_*.log`.

### 2. MSAL Login Failures (Mobile)
* **Symptom:** App shows `MSAL: No active account` or authentication modal cancels immediately.
* **Common Causes:**
  - `clientId` mismatch between `app.config.js` and Azure App Registration.
  - Redirect URI in Azure AD does not match `msauth://com.credent.credenthr/<signature_hash>`.
* **Troubleshooting Action:** Verify Azure AD Redirect URI signature hash matches the APK signing key SHA-1.

### 3. Camera / Facial Detection Capture Failures
* **Symptom:** Camera screen shows black screen, `[CAMERA_DIAG] cameraRef.current is null`, or crashes on capture.
* **Common Causes:**
  - Missing Android runtime camera permissions.
  - Calling deprecated `takePictureAsync()` instead of VisionCamera `takePhoto()`.
* **Troubleshooting Action:** Ensure permissions are granted in OS settings and verify VisionCamera native patch script was executed (`npm run postinstall`).

### 4. Offline Queue Sync Failures
* **Symptom:** Offline punches fail to sync when internet returns (`Network request failed`).
* **Common Causes:**
  - Using standard `FormData` in React Native fetch triggers `"Unsupported FormDataPart implementation"`.
* **Troubleshooting Action:** Ensure `amRequest` uses the `XMLHttpRequest` transport branch when `options.isFormData` is `true`.

### 5. Push Notifications Not Received
* **Symptom:** Employee does not receive Check-In or Check-Out reminders.
* **Common Causes:**
  - Android notification channel `attendance-reminders` was not created.
  - Device Expo push token not registered in `UserPushToken` table for user's email.
  - Employee checked in before reminder window or is on approved leave.
* **Troubleshooting Action:** Check `UserPushToken` database table to verify token exists for `UserEmail`.

### 6. Android Build Failures (`debug` vs `release`)
* **Symptom:** `npx expo run:android` works in debug, but release APK crashes or fails to build.
* **Common Causes:**
  - **ProGuard / R8 Obfuscation:** Stripping native reflection classes required by Skia or VisionCamera.
  - **Keystore / Signature:** Release keystore missing or misconfigured in `android/app/build.gradle`.
* **Troubleshooting Action:** Verify `proguard-rules.pro` contains keep rules for `@shopify/react-native-skia` and `com.mrousavy.camera`.
