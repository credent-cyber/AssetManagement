import { Platform } from "react-native";
import { API_BASE_URL } from "../src/config";
import { acquireTeamsChatToken, hasMicrosoftAccount } from "./msal";

/**
 * Microsoft Teams chat, read and written straight from the app.
 *
 * Called against Graph directly rather than through the Asset Management server, because Graph
 * does not let an application read or send someone's chats — those endpoints are delegated-only.
 * The token therefore has to be the signed-in person's, and the shortest path for that token is
 * the device that obtained it. Sending it to our own backend to relay would add a hop and a place
 * for it to sit, and buy nothing.
 *
 * Everything here needs a real build. react-native-msal is a native module and is not part of
 * Expo Go, so in Expo Go every call fails with {@link ChatUnavailableError}.
 */

const GRAPH = "https://graph.microsoft.com/v1.0";

/**
 * Thrown when Teams chat cannot work at all here, as opposed to one request failing.
 *
 * `needsConnect` separates the two cases that used to read the same. Signing in with a work
 * email never touches MSAL, so there is no Microsoft account to borrow a token from — that is
 * fixable with one tap, and the screen says so. A build with no MSAL module at all is not.
 */
export class ChatUnavailableError extends Error {
  constructor(message, { needsConnect = false } = {}) {
    super(message);
    this.name = "ChatUnavailableError";
    this.unavailable = true;
    this.needsConnect = needsConnect;
  }
}

async function token() {
  // Silent only. Sending someone to a browser is a decision for the chat screen to offer, not
  // something a data call should do behind their back on the way to loading a list.
  const t = await acquireTeamsChatToken(false);
  if (t) return t;

  if (await hasMicrosoftAccount()) {
    throw new ChatUnavailableError(
      "Teams chat needs permission to read and send your messages. Connect Microsoft Teams to continue.",
      { needsConnect: true }
    );
  }

  throw new ChatUnavailableError(
    "Teams chat runs on your own Microsoft account. Sign in with Microsoft to use chat here — " +
      "signing in with a work email does not grant access to your Teams messages.",
    { needsConnect: true }
  );
}

async function graph(path, { method = "GET", body, accessToken } = {}) {
  const t = accessToken || (await token());

  const res = await fetch(`${GRAPH}${path}`, {
    method,
    headers: {
      Authorization: `Bearer ${t}`,
      "Content-Type": "application/json",
    },
    body: body ? JSON.stringify(body) : undefined,
  });

  const text = await res.text();
  let data = null;
  try {
    data = text ? JSON.parse(text) : null;
  } catch {
    data = { raw: text };
  }

  if (!res.ok) {
    const err = new Error(
      data?.error?.message || `Microsoft Graph returned ${res.status}.`
    );
    err.status = res.status;
    err.code = data?.error?.code;

    // A missing consent reads as a permission problem, not a broken feature — say which.
    if (res.status === 403) {
      err.message =
        "Your account has not consented to read Teams chats. The app registration needs the " +
        "delegated Chat.ReadWrite permission.";
    }
    throw err;
  }

  return data;
}

/** The signed-in user, so their own messages can be told apart from everyone else's. */
export async function getMe(accessToken) {
  const me = await graph("/me?$select=id,displayName,mail,userPrincipalName", { accessToken });
  return {
    id: me?.id,
    name: me?.displayName || "",
    email: me?.mail || me?.userPrincipalName || "",
  };
}

/**
 * The user's recent conversations, newest activity first.
 *
 * Members are expanded in the same call: a one-to-one chat has no topic of its own, so the only
 * way to label it is the other person's name.
 */
import AsyncStorage from "@react-native-async-storage/async-storage";

const READ_STATE_KEY = "TEAMS_CHAT_READ_STATE";

export async function getReadState() {
  try {
    const raw = await AsyncStorage.getItem(READ_STATE_KEY);
    return raw ? JSON.parse(raw) : {};
  } catch {
    return {};
  }
}

export async function markChatAsRead(chatId) {
  if (!chatId) return;
  try {
    const state = await getReadState();
    state[chatId] = new Date().toISOString();
    await AsyncStorage.setItem(READ_STATE_KEY, JSON.stringify(state));
  } catch {
    // Ignore error
  }
}

export async function listChats({ top = 30, accessToken } = {}) {
  const t = accessToken || (await token());
  const me = await getMe(t);
  const readState = await getReadState();

  const data = await graph(
    `/me/chats?$expand=members&$top=${top}&$orderby=lastMessagePreview/createdDateTime desc`,
    { accessToken: t }
  );

  const chats = (data?.value || []).map((c) => {
    const others = (c.members || []).filter((m) => m.userId && m.userId !== me.id);
    const title =
      c.topic ||
      others.map((m) => m.displayName).filter(Boolean).join(", ") ||
      "Chat";

    const rawPreview = c.lastMessagePreview?.body?.content
      ? stripHtml(c.lastMessagePreview.body.content)
      : "";
    const preview = rawPreview || (c.lastMessagePreview?.body?.content?.includes("<img") ? "📷 Sticker" : "");

    const lastMsgTime = c.lastMessagePreview?.createdDateTime;
    const lastMsgSender = c.lastMessagePreview?.from?.user?.id;
    const lastRead = readState[c.id];

    const isUnread = Boolean(
      lastMsgTime &&
      lastMsgSender !== me.id &&
      (!lastRead || new Date(lastMsgTime) > new Date(lastRead))
    );

    return {
      id: c.id,
      chatType: c.chatType,
      title,
      preview,
      lastActivity: lastMsgTime || c.lastUpdatedDateTime || null,
      memberCount: (c.members || []).length,
      otherEmail: others[0]?.email || others[0]?.userPrincipalName || "",
      otherName: others[0]?.displayName || "",
      isUnread,
      unreadCount: isUnread ? 1 : 0,
      lastMessagePreview: c.lastMessagePreview,
    };
  });

  return { me, chats };
}


const TEAMS_EMOJI_MAP = {
  smile: "😀",
  happy: "😊",
  laugh: "😂",
  lol: "😂",
  grin: "😁",
  wink: "😉",
  thumbsup: "👍",
  like: "👍",
  thumbsdown: "👎",
  heart: "❤️",
  love: "❤️",
  surprised: "😮",
  gasp: "😲",
  sad: "🙁",
  cry: "😢",
  crying: "😭",
  angry: "😠",
  mad: "😡",
  party: "🎉",
  celebrate: "🎉",
  clap: "👏",
  fire: "🔥",
  star: "⭐",
  check: "✅",
  yes: "✅",
  cross: "❌",
  no: "❌",
  idea: "💡",
  wave: "👋",
  hi: "👋",
  pray: "🙏",
  thanks: "🙏",
  foldedhands: "🙏",
  folded_hands: "🙏",
  namaste: "🙏",
  respect: "🙏",
  sir: "🙏",
  bow: "🙇",
  man_bowing: "🙇‍♂️",
  person_bowing: "🙇",
  salute: "🫡",
  handshake: "🤝",
  ok: "👌",
  ok_hand: "👌",
  muscle: "💪",
  biceps: "💪",
  highfive: "🙌",
  raised_hands: "🙌",
  raisedhands: "🙌",
  victory: "✌️",
  peace: "✌️",
  poop: "💩",
  cool: "😎",
  sunglasses: "😎",
  thinking: "🤔",
  think: "🤔",
  shrug: "🤷",
  facepalm: "🤦",
  rofl: "🤣",
  hug: "🤗",
  hugs: "🤗",
  kiss: "😘",
  sweat: "😅",
  angel: "😇",
  devil: "😈",
  eyes: "👀",
  rocket: "🚀",
  100: "💯",
  tada: "🎉",
};

export function decodeHtmlEntities(str) {
  if (!str) return "";
  let current = String(str);

  // 2 passes to handle double-encoded entities like &amp;#128512;
  for (let pass = 0; pass < 2; pass++) {
    const prev = current;
    current = current
      .replace(/&amp;#/gi, "&#")
      .replace(/&#x([0-9a-f]+);?/gi, (_, hex) => {
        try {
          return String.fromCodePoint(parseInt(hex, 16));
        } catch {
          return "";
        }
      })
      .replace(/&#([0-9]+);?/g, (_, dec) => {
        try {
          return String.fromCodePoint(parseInt(dec, 10));
        } catch {
          return "";
        }
      })
      .replace(/&nbsp;/gi, " ")
      .replace(/&amp;/gi, "&")
      .replace(/&lt;/gi, "<")
      .replace(/&gt;/gi, ">")
      .replace(/&quot;/gi, '"')
      .replace(/&#39;/gi, "'")
      .replace(/&apos;/gi, "'");

    if (current === prev) break;
  }

  return current;
}

export function extractStickersAndImages(html = "", msgDetails = null) {
  const images = [];
  if (!html) return images;

  const baseUrl = API_BASE_URL.endsWith("/api") ? API_BASE_URL.slice(0, -4) : API_BASE_URL;

  const imgRegex = /<img\s+[^>]*src=["']([^"']+)["'][^>]*>/gi;
  let match;
  while ((match = imgRegex.exec(html)) !== null) {
    let src = match[1];
    const fullTag = match[0];

    const altMatch = fullTag.match(/alt=["']([^"']+)["']/i);
    const alt = altMatch ? altMatch[1] : "Sticker";

    const isDirectEmoji = alt && /[\u{1F300}-\u{1F9FF}\u{2600}-\u{26FF}\u{2700}-\u{27BF}]/u.test(alt);
    const isHostedContent = src.includes("/hostedContents/") || src.includes("$value");

    if (isHostedContent) {
      let chatId = msgDetails?.chatId || msgDetails?.chat_id;
      let messageId = msgDetails?.id || msgDetails?.messageId;
      let contentId = null;

      const hcMatch = src.match(/hostedContents[/(](['"]?)([^/'"\s()]+)\1[)]?[\/$value]*/i);
      if (hcMatch && hcMatch[2]) {
        contentId = hcMatch[2];
      }

      if (!chatId) {
        const cMatch = src.match(/chats[/(](['"]?)([^/'"\s()]+)\1[)]?/i);
        if (cMatch && cMatch[2]) chatId = cMatch[2];
      }

      if (!messageId) {
        const mMatch = src.match(/messages[/(](['"]?)([^/'"\s()]+)\1[)]?/i);
        if (mMatch && mMatch[2]) messageId = mMatch[2];
      }

      if (chatId && messageId && contentId) {
        src = `${baseUrl}/api/external/users/chats/${encodeURIComponent(chatId)}/messages/${encodeURIComponent(messageId)}/hosted-contents/${encodeURIComponent(contentId)}`;
        images.push({ url: src, alt: alt || "Sticker" });
      } else if (src && !src.startsWith("data:")) {
        images.push({ url: src, alt });
      }
    } else if (src && !src.startsWith("data:") && !isDirectEmoji && (src.includes("sticker") || src.includes("cdn") || !alt || alt === "Sticker")) {
      images.push({ url: src, alt });
    }
  }
  return images;
}

export function formatChatMessage(m) {
  if (!m) return null;
  const rawHtml = m.body?.content || m.html || "";
  const contentType = m.body?.contentType || m.contentType || "html";
  const images = extractStickersAndImages(rawHtml, m);
  let text = stripHtml(rawHtml);

  if (!text && rawHtml && images.length === 0) {
    text = decodeHtmlEntities(rawHtml.replace(/<[^>]+>/g, "").trim());
  }

  // If the message has sticker images, check if text is just the sticker's alt/caption text
  if (images.length > 0 && text) {
    const trimmedText = text.trim().toLowerCase();
    const isAltText = images.some((img) => {
      const altLower = (img.alt || "").trim().toLowerCase();
      return (
        altLower &&
        (trimmedText === altLower ||
          altLower.includes(trimmedText) ||
          trimmedText.includes(altLower) ||
          trimmedText.includes("sticker") ||
          trimmedText.includes("emoji kitchen"))
      );
    });
    if (isAltText || trimmedText.includes("sticker") || trimmedText.includes("emoji kitchen")) {
      text = "";
    }
  }

  // if (__DEV__) {
  //   console.log(`[TRACE formatChatMessage] ID: ${m.id} | contentType: ${contentType} | rawHtml: ${JSON.stringify(rawHtml)} | text: ${JSON.stringify(text)} | images: ${images.length}`);
  // }

  return {
    id: m.id,
    text: text,
    html: rawHtml,
    contentType: contentType,
    images: images,
    isSticker: images.length > 0,
    createdAt: m.createdDateTime || m.createdAt || new Date().toISOString(),
    fromId: m.from?.user?.id || m.fromId || null,
    fromName: m.from?.user?.displayName || m.fromName || "Unknown",
  };
}


export function processIncomingMessage(m) {
  return formatChatMessage(m);
}

/**
 * Messages in a conversation, oldest first so the list reads top to bottom.
 *
 * Graph only orders this endpoint newest-first, so the reversal happens here rather than being
 * asked for.
 */
export async function getMessages(chatId, { top = 30, accessToken } = {}) {
  // if (__DEV__) {
  //   console.log(`[TRACE getMessages] Fetching initial messages for chatId: ${chatId}`);
  // }
  const t = accessToken || (await token());
  const data = await graph(`/chats/${encodeURIComponent(chatId)}/messages?$top=${top}`, {
    accessToken: t,
  });

  const formatted = (data?.value || [])
    .filter((m) => m.messageType === "message" && !m.deletedDateTime)
    .map(formatChatMessage)
    .filter(Boolean)
    .reverse();

  // if (__DEV__) {
  //   console.log(`[TRACE getMessages] Formatted ${formatted.length} messages for chatId ${chatId}:`, formatted.map((m) => ({ id: m.id, text: m.text })));
  // }

  return formatted;
}

export async function getMessage(chatId, messageId, { accessToken } = {}) {
  const t = accessToken || (await token());
  const data = await graph(`/chats/${encodeURIComponent(chatId)}/messages/${encodeURIComponent(messageId)}`, {
    accessToken: t,
  });
  return formatChatMessage(data);
}



/** Posts a message. Plain text is HTML-escaped so a stray angle bracket cannot become markup. */
export async function sendMessage(chatId, text, { accessToken } = {}) {
  const trimmed = String(text || "").trim();
  if (!trimmed) return null;

  const sent = await graph(`/chats/${encodeURIComponent(chatId)}/messages`, {
    method: "POST",
    accessToken,
    body: { body: { contentType: "html", content: escapeHtml(trimmed) } },
  });

  return formatChatMessage(sent) || {
    id: sent?.id,
    text: trimmed,
    createdAt: sent?.createdDateTime || new Date().toISOString(),
    fromId: sent?.from?.user?.id || null,
    fromName: sent?.from?.user?.displayName || "You",
  };
}

/**
 * Finds or opens the one-to-one chat with somebody.
 *
 * Creating a oneOnOne chat is idempotent in Graph — it returns the existing thread between the two
 * people rather than opening a second one — so there is no separate lookup step.
 */
export async function openDirectChat(recipientEmail, { accessToken } = {}) {
  const email = String(recipientEmail || "").trim();
  if (!email) throw new Error("No email address to start a chat with.");

  const t = accessToken || (await token());
  const myProfile = await getMe(t);

  const chat = await graph("/chats", {
    method: "POST",
    accessToken: t,
    body: {
      chatType: "oneOnOne",
      members: [
        member(`https://graph.microsoft.com/v1.0/users('${myProfile.id}')`),
        member(`https://graph.microsoft.com/v1.0/users('${email.replace(/'/g, "''")}')`),
      ],
    },
  });

  return chat?.id || null;
}

function member(odataId) {
  return {
    "@odata.type": "#microsoft.graph.aadUserConversationMember",
    roles: ["owner"],
    "user@odata.bind": odataId,
  };
}

const EMOJI_REGEX = /(\p{Extended_Pictographic}|[\u{1F300}-\u{1FAFF}\u{2600}-\u{27BF}\u{1F000}-\u{1FFFF}\u{200D}\u{FE0F}])/u;

function processEmojiTags(html) {
  if (!html) return "";

  // 1. Convert <img ...> emoji tags to text/emoji
  let result = String(html).replace(/<img\s+[^>]*>/gi, (imgTag) => {
    const altMatch = imgTag.match(/alt=["']([^"']+)["']/i);
    const titleMatch = imgTag.match(/title=["']([^"']+)["']/i);
    const ariaMatch = imgTag.match(/aria-label=["']([^"']+)["']/i);
    const itemIdMatch = imgTag.match(/itemid=["']([^"']+)["']/i);
    const srcMatch = imgTag.match(/src=["']([^"']+)["']/i);

    const alt = altMatch ? altMatch[1] : "";
    const title = titleMatch ? titleMatch[1] : "";
    const aria = ariaMatch ? ariaMatch[1] : "";
    const itemId = itemIdMatch ? itemIdMatch[1] : "";
    const src = srcMatch ? srcMatch[1] : "";

    const isHostedContent = src.includes("/hostedContents/") || src.includes("hosted-contents") || src.includes("$value");
    const isSticker = isHostedContent || src.toLowerCase().includes("sticker") || alt.toLowerCase().includes("sticker") || title.toLowerCase().includes("sticker");

    // If it's a sticker or hosted content image, do not inject alt text into stripped plain text
    if (isSticker && !EMOJI_REGEX.test(alt)) {
      return "";
    }

    // Direct Unicode emoji in alt, title, or aria-label
    const directEmoji = [alt, title, aria].find(
      (val) => val && EMOJI_REGEX.test(val)
    );
    if (directEmoji) {
      const match = directEmoji.match(EMOJI_REGEX);
      if (match && match[0]) return ` ${match[0]} `;
    }

    // Shortcode / Emoticon name lookup in TEAMS_EMOJI_MAP
    const candidates = [alt, title, aria, itemId, src].filter(Boolean);
    for (const cand of candidates) {
      const lower = cand.toLowerCase();
      const match = lower.match(/(?:emoji|emoticon|emoticons)[_-]?([a-z0-9_]+)/i) || lower.match(/([a-z0-9_]+)/i);
      if (match && match[1]) {
        const key = match[1].toLowerCase();
        if (TEAMS_EMOJI_MAP[key]) {
          return ` ${TEAMS_EMOJI_MAP[key]} `;
        }
      }
    }

    // Fallback: alt/title/aria text if non-empty and not a URL and not a sticker
    const fallbackText = alt || title || aria;
    if (!isSticker && fallbackText && fallbackText.trim() && !fallbackText.toLowerCase().startsWith("http")) {
      return ` ${fallbackText.trim()} `;
    }

    return "";
  });

  // 2. Convert <span alt="😀">, <span type="emoji">😀</span>, and <emoji alt="😀"> tags
  result = result.replace(/<(span|emoji|p|div|b|i|strong|font)\b[^>]*>(.*?)<\/\1>/gi, (fullTag, tagName, innerContent) => {
    const altMatch = fullTag.match(/alt=["']([^"']+)["']/i);
    const titleMatch = fullTag.match(/title=["']([^"']+)["']/i);
    const ariaMatch = fullTag.match(/aria-label=["']([^"']+)["']/i);

    const alt = altMatch ? altMatch[1] : "";
    const title = titleMatch ? titleMatch[1] : "";
    const aria = ariaMatch ? ariaMatch[1] : "";

    const emojiChar = [alt, title, aria, innerContent].find(
      (val) => val && EMOJI_REGEX.test(val)
    );
    if (emojiChar && EMOJI_REGEX.test(emojiChar)) {
      const match = emojiChar.match(EMOJI_REGEX);
      if (match && match[0]) return ` ${match[0]} `;
    }

    return fullTag;
  });


  return result;
}

/** Graph returns message bodies as HTML; the list and previews want something readable. */
// Exported because Chat.js imports it to build notification previews. It was module-private, so
// that import bound `undefined` and every incoming-message preview threw a TypeError.
export function stripHtml(html) {
  if (!html) return "";

  // 1. Decode HTML entities first so &#128512;, &#x1F600;, &amp;#... become real Unicode emoji chars before processEmojiTags
  let decoded = decodeHtmlEntities(String(html));

  let processed = decoded
    .replace(/<br\s*\/?>/gi, "\n")
    .replace(/<\/(p|div)>/gi, "\n");

  // 2. Process emoji tags (<img ...>, <emoji ...>, <span ...>)
  processed = processEmojiTags(processed);

  // 3. Strip all remaining HTML tags
  processed = processed.replace(/<[^>]+>/g, "");

  // 4. Final pass to decode any remaining or double-encoded entities and trim
  const decodedFinal = decodeHtmlEntities(processed).replace(/\n{3,}/g, "\n\n").trim();
  return decodedFinal;
}


function escapeHtml(text) {
  return String(text)
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/\n/g, "<br>");
}
