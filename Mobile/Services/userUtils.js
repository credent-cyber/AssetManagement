import { getIstDate } from "../utils/attendanceHelpers";

/**
 * Formats raw user name or email into a clean full display name.
 * e.g., "tanmay.rastogi@credentinfotech.com" -> "Tanmay Rastogi"
 */
export const formatDisplayName = (nameOrEmail) => {
  if (!nameOrEmail || typeof nameOrEmail !== "string") return "User";
  let str = nameOrEmail.trim();
  if (!str) return "User";

  // If email, strip domain
  if (str.includes("@")) {
    str = str.split("@")[0];
  }

  // Replace dots, underscores, hyphens with space
  str = str.replace(/[._\-]/g, " ");

  // Strip trailing/embedded parentheses e.g. "(EMP102)"
  str = str.replace(/\(.*?\)/g, "").trim();

  const words = str.split(/\s+/).filter(Boolean);
  if (words.length === 0) return "User";

  return words
    .map((w) => w.charAt(0).toUpperCase() + w.slice(1).toLowerCase())
    .join(" ");
};

/**
 * Extracts a clean first name from user profile information.
 * Prioritizes firstName, name, displayName, userName, fullName, userEmail, email.
 */
export const getFirstName = (info) => {
  if (!info) return "User";
  let nameStr =
    info.firstName ||
    info.name ||
    info.displayName ||
    info.userName ||
    info.fullName ||
    info.userEmail ||
    info.email ||
    "";

  if (!nameStr) return "User";

  const formatted = formatDisplayName(nameStr);
  const words = formatted.split(/\s+/);
  return words[0] || "User";
};

/**
 * Returns dynamic greeting time ("Good Morning", "Good Afternoon", "Good Evening")
 * computed specifically in Indian Standard Time (IST, UTC+5:30).
 *
 * Boundaries:
 * - Before 12:00 PM IST: "Good Morning"
 * - 12:00 PM to before 5:00 PM IST (hour < 17): "Good Afternoon"
 * - 5:00 PM IST onward: "Good Evening"
 */
export const getGreetingTime = (date = new Date()) => {
  const istDate = getIstDate(date);
  const hour = istDate.getHours();
  if (hour < 12) return "Good Morning";
  if (hour < 17) return "Good Afternoon";
  return "Good Evening";
};

/**
 * Formats user avatar image sources.
 * Handles HTTP/HTTPS URLs, base64 data URIs, raw base64, or generates dynamic initials avatar.
 */
export const getProfileAvatar = (image, name) => {
  if (image && typeof image === "string") {
    const trimmed = image.trim();
    if (
      trimmed.startsWith("http://") ||
      trimmed.startsWith("https://") ||
      trimmed.startsWith("data:image")
    ) {
      return { uri: trimmed.replace(/ /g, "%20") };
    }
    if (trimmed.length > 50) {
      return { uri: `data:image/png;base64,${trimmed}` };
    }
  }

  const cleanName = formatDisplayName(name || "User");
  const initials = encodeURIComponent(cleanName);
  return {
    uri: `https://ui-avatars.com/api/?name=${initials}&background=0B1E4D&color=ffffff&bold=true&size=256`,
  };
};
