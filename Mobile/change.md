# Project Changes Log (change.md)

This log details the changes made in the React Native frontend application (`attendance`) to integrate it with the ASP.NET Core backend (`PresenceApp`).

## 1. Modular Configuration & Authentication State (New Files)
- Created **[config.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/src/config.js)** inside the new `src/` directory to manage environment settings:
  - Defines `API_BASE_URL` using device platform logic (`10.0.2.2` for Android emulator and `localhost` for iOS/Web on port `5024`).
  - Exports standard `DEMO_ACCOUNTS` for quick testing.
- Created **[auth.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/src/auth.js)** inside `src/` to isolate authentication token state management:
  - Exports helper functions `getAuthToken()`, `setAuthToken(token)`, and `clearAuthToken()` to securely fetch and update session tokens.

## 2. API Layer Updates
- Modified **[api.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Services/api.js)** to:
  - Import the dynamic `API_BASE_URL` from `../src/config.js`.
  - Import and re-export `getAuthToken` and `setAuthToken` from `../src/auth.js` for backward compatibility with `App.js`.
  - Updated the global fetch request intercept logic to call `getAuthToken()` instead of checking a local state variable.

## 3. Dummy Data Cleanup
- Modified **[App.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/App.js)**:
  - Cleared all hardcoded mock arrays (`INITIAL_LEAVE_REQUESTS`, `MOCK_ANNOUNCEMENTS`, `MOCK_BIRTHDAYS`, `MOCK_ANNIVERSARIES`, `MOCK_EVENTS`, `MOCK_POSTS`) and replaced them with empty arrays. Data will now load dynamically from the connected backend services.
  - Added role verification (`SuperAdmin`, `Admin`, or `DepartmentHead`) before invoking `api.getUsers()` to prevent 403 Forbidden errors when regular employees sign in.

## 4. Screen Fixes
- Modified **[AttendancecheckinScreen.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/AttendancecheckinScreen.js)**:
  - Removed circular self-import that blocked Metro compiler builds.
  - Added import for `api` so check-in triggers network calls correctly.
  - Replaced the static fingerprint verification flow with an interactive **Hold to Verify Presence** mechanism.
  - Integrated dynamic checklist animations that update as the user holds the button (Capturing Time -> Capturing Location -> Capturing Photo).
  - Added a 4-second delay during verification telemetry scans before taking a selfie.
  - Implemented a camera flash visual effect (screen flash) and dynamic selfie preview box upon successful capture.
  - Configured the scanning circle to run its green line scanning animation only when the button is actively held, and replaced the fingerprint icon with the PulseHR heart activity logo.
- Modified **[Attendance.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/Attendance.js)**:
  - Added missing `useState` and `useEffect` React hooks imports.
  - Imported `api` client to fetch daily logs.
- Modified **[ManagerHeirarchy.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/ManagerHeirarchy.js)**:
  - Updated props destructured variables to receive `usersList` directly from the parent container.
  - Added support for backend raw JSON response arrays (bypassing `.isSuccess` and `.data` wrapping checks).
  - Swapped array-based `roles?.includes(...)` checks for the backend's singular DTO `role` string properties.
  - Aligned department filtering to use `department` instead of `nationality` database properties.
  - Resolved a JSX style syntax crash where `style={report.userName}` was erroneously passed instead of `styles.reportName`.
- Modified **[Leave.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/Leave.js)**:
  - Fixed a React Native console warning by changing `isFeatherLeaveIcon` to `false` for Casual Leave, so it is rendered using Ionicons (`umbrella-outline`) rather than Feather (which has no `umbrella-outline` icon).

## 5. Backend Database Configuration Fix
- Modified **[Program.cs](file:///c:/Users/TanmayRastogi/source/repos/PresenceApp/PresenceApp/Program.cs)**:
  - Resolved SQLite relative connection paths dynamically using `builder.Environment.ContentRootPath`. This fixes the `SQLite Error 14: unable to open database file` exception that occurs when running the backend from directory locations other than the project root (such as the solution folder root).
  - Added checks to automatically detect and create the `App_Data` folder relative to the project content root if it is missing, preventing SQLite setup failures.

## 6. CIS (Credent Infotech Solutions) Rebranding & Check-In Customizations
- Rebranded all occurrences of **"PulseHR"** to **"CIS"** and **"Acme Solutions Pvt. Ltd."** to **"Credent Infotech Solutions"** in all React Native headers, login screens, and profile pages:
  - Modified **[LoginScreen.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/LoginScreen.js)**
  - Modified **[Home.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/Home.js)**
  - Modified **[Attendance.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/Attendance.js)**: Replaced hardcoded "Bangalore, India" values with dynamic `todayAttendance.checkInLocation` and `checkOutLocation` parameters.
  - Modified **[Leave.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/Leave.js)**
  - Modified **[Activity.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/Activity.js)**
  - Modified **[Profile.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/Profile.js)**
  - Modified **[ManagerHeirarchy.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/ManagerHeirarchy.js)**
  - Modified **[AttendancecheckinScreen.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/AttendancecheckinScreen.js)**: Removed the fingerprint icon from the header logoRow, keeping only the brand text "CIS".
  - Modified **[AttendancecheckoutScreen.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/AttendancecheckoutScreen.js)**: Removed the fingerprint icon next to "CIS" in the header.
- Customized **[AttendancecheckinScreen.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/AttendancecheckinScreen.js)**:
  - Replaced the pulse heartbeat logo inside the circular scanner with the **Fingerprint** icon (`Ionicons` `finger-print` with blue styling) to represent biometric scanning as requested.
  - Retained the interactive hold-to-verify gesture mechanics and green scanning line.
  - Passed `userInfo?.image` (user base64 profile picture) in check-in and check-out requests so a real selfie is captured and saved in the database under `CheckInImage` / `CheckOutImage` fields.
  - Fixed the request parameters in **[api.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Services/api.js)** to send `address` (instead of `checkInAddress` / `checkOutAddress`) to correctly bind location telemetry in the database.

## 7. Layout Padding & Bottom Tab Switch Verification Warning Fixes
- Modified **[App.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/App.js)**:
  - Added dynamic status bar padding (`paddingTop`) on Android to prevent the app from colliding with status bar elements (battery, wifi, and time).
- Removed the deprecated/invalid `isFeather` parameter on bottom navigation tabs to resolve the warning `"umbrella-outline" is not a valid icon name for family "feather"` which was blocking screen switching:
  - Modified **[Activity.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/Activity.js)**
  - Modified **[Attendance.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/Attendance.js)**
  - Modified **[AttendancecheckoutScreen.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/AttendancecheckoutScreen.js)**
  - Modified **[Home.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/Home.js)** (both bottom tabs and ActionButton)
  - Modified **[ManagerHeirarchy.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/ManagerHeirarchy.js)**
  - Modified **[Profile.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/Profile.js)** (removed `isMaterial`)
- Modified **[AttendancecheckoutScreen.js](file:///c:/Users/TanmayRastogi/Desktop/RN/Personal/attendance/Components/AttendancecheckoutScreen.js)**:
  - Replaced the immediate checkout on mount with an interactive **Hold to Verify Check-Out** fingerprint scanning flow to confirm checking out (matching the check-in screen's hold-to-confirm mechanism).
- Modified **[AttendanceRepository.cs](file:///C:/Users/TanmayRastogi/source/repos/PresenceApp/PresenceApp.Repositories/AttendanceRepository.cs)**:
  - Mapped `CheckInLocation` and `CheckOutLocation` database values to use the recorded address text fields instead of GPS coordinates. This ensures the today's timeline correctly displays the exact office name/address instead of latitude/longitude.


