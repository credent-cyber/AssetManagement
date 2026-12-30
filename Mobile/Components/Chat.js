// ============================================================================
// Chat.js
// ----------------------------------------------------------------------------
// Microsoft Teams chat, inside the app.
//
// Two views in one screen: the list of the signed-in user's conversations, and
// the thread once one is opened. Both talk to Microsoft Graph directly through
// Services/teamsChat — Graph does not allow an application token to read or
// send someone's chats, so this can only ever run on the user's own delegated
// token, which lives on the device.
//
// That token comes from MSAL, a native module. In Expo Go there is no such
// module, so the screen shows why rather than an empty list.
//
// ----------------------------------------------------------------------------
// Migrated onto the shared design system.
//
// The private 104pt gradient header is gone; ScreenScaffold's compact AppHeader
// carries the back arrow (thread -> list, list -> goBack, unchanged), the title
// and the notification bell with its badge. The search box rides in the header
// gradient, so it is sticky without costing the body anything.
//
// The three failure states (needs a full build / needs a Microsoft connect /
// could not load) used to replace the entire screen with a 215pt notice. They
// are now one ~64pt banner pinned above the list, so cached conversations stay
// visible and refreshable underneath, and the long explanatory wording is a
// tap-to-expand disclosure rather than five lines of permanent body copy.
//
// The employee directory used to be reachable only by typing a name; it is now
// the second pane of a Segmented control, so it can be browsed.
//
// Conversation and directory rows are 52pt hairline-divided rows inside one
// card instead of 70pt separately-bordered cards, and thread bubbles carry the
// timestamp inline at the end of the last line instead of on their own row.
//
// ScreenScaffold owns the status-bar inset, the keyboard avoidance and the
// bottom gesture/nav inset — this screen previously had none of the three, so
// the composer and the last conversation row sat under the system navigation.
// Chat is not a tab root (App.js renders the shared TabBar only for the five
// tab roots), so it neither draws a bar nor reserves space for one.
// ============================================================================

import React, { useCallback, useEffect, useMemo, useRef, useState } from "react";
import {
  View,
  Text,
  StyleSheet,
  FlatList,
  Pressable,
  TextInput,
  RefreshControl,
  Linking,
  Keyboard,
  Image,
  Platform,
} from "react-native";
import { Ionicons } from "@expo/vector-icons";
import * as DocumentPicker from "expo-document-picker";
import EmojiPicker from "rn-emoji-keyboard";
import { api } from "../Services/api";
import {
  ScreenScaffold,
  Card,
  ListRow,
  Button,
  IconButton,
  Chip,
  Avatar,
  Field,
  Segmented,
  EmptyState,
  Sheet,
  Skeleton,
  Spinner,
  ProgressBar,
  useToast,
} from "./ui";
import {
  scale,
  vs,
  space,
  colors,
  radius,
  type,
  layout,
  motion,
  statusTone,
} from "../src/theme";
import {
  listChats,
  getMessages,
  getMessage,
  sendMessage,
  openDirectChat,
  markChatAsRead,
  stripHtml,
} from "../Services/teamsChat";
import { connectTeamsChat } from "../Services/msal";
import { teamsSignalR } from "../Services/teamsSignalR";
import { registerForPushNotificationsAsync } from "../Services/pushNotifications";
import { useBackInterceptor } from "../src/backHandler";

/** The full wording behind the "admin consent" toast, kept verbatim in a Sheet. */
const CONSENT_DETAIL = {
  title: "Admin consent required",
  message:
    "File sharing requires the 'Files.ReadWrite.All' application permission in Azure AD. " +
    "Please contact your administrator to grant consent.",
};

export default function ChatScreen({
  navigation,
  unreadCount,
  onNotificationsPress,
  // Set to open straight into a conversation with one person, from elsewhere in the app.
  startWithEmail = null,
  startWithName = "",
  // A suggested opening line, put in the composer rather than sent. Used by the celebration
  // wishes, so the sender sees and can change the words before anyone else does.
  initialDraft = "",
  // When this message is a birthday or anniversary wish: { employeeId, wishType }. The wish is
  // recorded against the celebrant only once the message actually goes, never on merely opening
  // the screen — otherwise backing out would leave them marked as wished.
  wishContext = null,
  usersList = [],
}) {
  const toast = useToast();

  const [me, setMe] = useState(null);
  const [chats, setChats] = useState([]);
  const [loading, setLoading] = useState(true);
  const [refreshing, setRefreshing] = useState(false);
  const [error, setError] = useState(null);
  const [unavailable, setUnavailable] = useState(null);
  const [fetchedUsers, setFetchedUsers] = useState([]);

  // Auto-fetch user directory if usersList prop is empty
  useEffect(() => {
    if (!usersList || usersList.length === 0) {
      api.getUsers()
        .then((data) => {
          if (Array.isArray(data)) setFetchedUsers(data);
        })
        .catch(() => {});
    }
  }, [usersList]);

  const activeUsersList = (usersList && usersList.length > 0) ? usersList : fetchedUsers;
  // Set when the block is a missing Microsoft consent rather than a build that cannot do chat —
  // the difference between something the user can fix with one tap and something they cannot.
  const [canConnect, setCanConnect] = useState(false);
  const [connecting, setConnecting] = useState(false);

  // The conversation being read, or null for the list.
  const [openChat, setOpenChat] = useState(null);
  const openChatRef = useRef(openChat);
  useEffect(() => { openChatRef.current = openChat; }, [openChat]);
  const [messages, setMessages] = useState([]);
  const [messagesLoading, setMessagesLoading] = useState(false);
  const [draft, setDraft] = useState(initialDraft || "");
  const [sending, setSending] = useState(false);

  const [uploadingFile, setUploadingFile] = useState(false);
  const [showEmojiPicker, setShowEmojiPicker] = useState(false);
  const [isFocused, setIsFocused] = useState(true);

  const [searchQuery, setSearchQuery] = useState("");
  const [toastNotification, setToastNotification] = useState(null);
  const threadRef = useRef(null);

  // Which pane of the list view is showing. The directory used to be reachable only by typing a
  // name into the search box, which meant you had to already know who you were looking for.
  const [pane, setPane] = useState("chats");
  // The banner's long explanation, expanded in place rather than always unrolled.
  const [bannerOpen, setBannerOpen] = useState(false);
  // The composer's "+" menu, and the read-only detail sheet a toast can hand off to.
  const [attachSheet, setAttachSheet] = useState(false);
  const [infoSheet, setInfoSheet] = useState(null);

  // The scaffold reserves the bottom gesture inset on its body while `avoidKeyboard` also pads for
  // the keyboard, so with the keyboard up the composer would float one inset above it. The inset is
  // only owed to the system bar, and the system bar is behind the keyboard.
  const [keyboardUp, setKeyboardUp] = useState(false);
  useEffect(() => {
    const showEvent = Platform.OS === "ios" ? "keyboardWillShow" : "keyboardDidShow";
    const hideEvent = Platform.OS === "ios" ? "keyboardWillHide" : "keyboardDidHide";
    const shown = Keyboard.addListener(showEvent, () => {
      setKeyboardUp(true);
      requestAnimationFrame(() => {
        threadRef.current?.scrollToEnd({ animated: true });
      });
    });
    const hidden = Keyboard.addListener(hideEvent, () => setKeyboardUp(false));
    return () => {
      shown.remove();
      hidden.remove();
    };
  }, []);

  useEffect(() => {
    if (me?.email || me?.userPrincipalName) {
      registerForPushNotificationsAsync(me.email || me.userPrincipalName);
    }
  }, [me]);


  useEffect(() => {
    const unsubFocus = navigation?.addListener?.("focus", () => setIsFocused(true));
    const unsubBlur = navigation?.addListener?.("blur", () => {
      setIsFocused(false);
      setShowEmojiPicker(false);
    });
    return () => {
      unsubFocus?.();
      unsubBlur?.();
    };
  }, [navigation]);

  const handleStartUserChat = async (userItem) => {
    const email = userItem.email || userItem.userEmail || userItem.emailId;
    const name = userItem.fullName || userItem.userName || userItem.name || "Employee";
    if (!email) return;

    // Instead of calling openDirectChat immediately and sending a blank nudge to the colleague,
    // we open a pending chat locally. The actual thread will be created when the first message is sent.
    const avatar = userItem.profilePhotoUrl || userItem.profilePhoto || userItem.photo || userItem.image || userItem.avatar;
    setOpenChat({ id: "pending", isPending: true, email: email, title: name, avatar });
    setMessages([]);
    setMessagesLoading(false);
    setError(null);
  };

  /**
   * Splits the searchable universe into the two panes.
   *
   * The query behaviour is unchanged. What is new is that with no query the directory pane lists
   * everyone you do not already have a thread with, instead of being empty until you guess a name.
   */
  const getFilteredItems = useCallback(() => {
    const q = searchQuery.trim().toLowerCase();

    const existingChats = !q
      ? (chats || [])
      : (chats || []).filter((c) => {
        const titleMatch = (c.title || "").toLowerCase().includes(q);
        const emailMatch = (c.otherEmail || "").toLowerCase().includes(q);
        const previewMatch = (c.preview || "").toLowerCase().includes(q);
        return titleMatch || emailMatch || previewMatch;
      });

    const existingChatEmails = new Set(
      (chats || []).map((c) => (c.otherEmail || "").toLowerCase().trim()).filter(Boolean)
    );

    const directoryUsers = (activeUsersList || []).filter((u) => {
      const email = (u.email || u.userEmail || u.emailId || "").toLowerCase().trim();
      const name = (u.fullName || u.userName || u.name || "").toLowerCase();
      const dept = (u.department || u.departmentName || "").toLowerCase();
      const desig = (u.designation || u.role || "").toLowerCase();

      if (email && existingChatEmails.has(email)) return false;
      if (!q) return true;

      return name.includes(q) || email.includes(q) || dept.includes(q) || desig.includes(q);
    });

    return { existingChats, directoryUsers };
  }, [activeUsersList, chats, searchQuery]);

  const { existingChats, directoryUsers } = useMemo(() => getFilteredItems(), [getFilteredItems]);

  const describe = (e) => {
    if (e?.unavailable) {
      setUnavailable(e.message);
      setCanConnect(Boolean(e.needsConnect));
      return;
    }
    setError(e?.message || "Could not reach Microsoft Teams.");
  };

  // The one place in the app that hands off to a Microsoft browser sign-in after login, and it
  // only runs because someone pressed the button.
  const handleConnect = async () => {
    setConnecting(true);
    setError(null);
    try {
      const connected = await connectTeamsChat();
      if (connected) {
        setUnavailable(null);
        setCanConnect(false);
        await loadChats();
      } else {
        setError("Microsoft did not grant access to Teams chat.");
      }
    } catch (e) {
      setError(e?.message || "Could not connect Microsoft Teams.");
    } finally {
      setConnecting(false);
    }
  };

  const loadChats = useCallback(async ({ silent = false } = {}) => {
    if (!silent) setLoading(true);
    setError(null);
    setUnavailable(null);
    try {
      const { me: profile, chats: list } = await listChats();
      setMe(profile);

      const emailPhotoMap = {};
      const namePhotoMap = {};
      if (Array.isArray(activeUsersList)) {
        activeUsersList.forEach((u) => {
          const photo = u.profilePhotoUrl || u.profilePhoto || u.photo || u.image || u.avatar;
          if (photo) {
            const e = u.email || u.userEmail || u.emailId;
            if (e) emailPhotoMap[e.toLowerCase().trim()] = photo;
            const n = u.fullName || u.userName || u.name || u.displayName;
            if (n) namePhotoMap[n.toLowerCase().trim()] = photo;
          }
        });
      }

      const enrichedList = (list || []).map((c) => {
        const emailKey = c.otherEmail ? c.otherEmail.toLowerCase().trim() : "";
        const nameKey = (c.otherName || c.title || "").toLowerCase().trim();
        const foundPhoto = (emailKey && emailPhotoMap[emailKey]) || (nameKey && namePhotoMap[nameKey]) || null;
        return {
          ...c,
          avatar: c.avatar || c.photo || c.profilePhotoUrl || foundPhoto,
        };
      });

      setChats(enrichedList);
    } catch (e) {
      describe(e);
    } finally {
      setLoading(false);
      setRefreshing(false);
    }
  }, [activeUsersList]);

  useEffect(() => {
    loadChats();
  }, [loadChats]);

  // Re-enrich chats with profile photos as soon as activeUsersList/fetchedUsers resolves
  useEffect(() => {
    if (!activeUsersList || activeUsersList.length === 0) return;
    setChats((prevChats) => {
      if (!prevChats || prevChats.length === 0) return prevChats;
      const emailPhotoMap = {};
      const namePhotoMap = {};
      activeUsersList.forEach((u) => {
        const photo = u.profilePhotoUrl || u.profilePhoto || u.photo || u.image || u.avatar;
        if (photo) {
          const e = u.email || u.userEmail || u.emailId;
          if (e) emailPhotoMap[e.toLowerCase().trim()] = photo;
          const n = u.fullName || u.userName || u.name || u.displayName;
          if (n) namePhotoMap[n.toLowerCase().trim()] = photo;
        }
      });
      return prevChats.map((c) => {
        if (c.avatar) return c;
        const emailKey = c.otherEmail ? c.otherEmail.toLowerCase().trim() : "";
        const nameKey = (c.otherName || c.title || "").toLowerCase().trim();
        const foundPhoto = (emailKey && emailPhotoMap[emailKey]) || (nameKey && namePhotoMap[nameKey]) || null;
        return foundPhoto ? { ...c, avatar: foundPhoto } : c;
      });
    });
  }, [activeUsersList]);

  // Opened from a colleague's card elsewhere in the app: go straight to their thread.
  useEffect(() => {
    if (!startWithEmail) return;
    (async () => {
      setMessages([]);
      setMessagesLoading(true);
      try {
        const chatId = await openDirectChat(startWithEmail);
        if (chatId) {
          setOpenChat({ id: chatId, title: startWithName || startWithEmail });
          const fetched = await getMessages(chatId);
          setMessages(fetched || []);
        }
      } catch (e) {
        describe(e);
      } finally {
        setMessagesLoading(false);
      }
    })();
  }, [startWithEmail, startWithName]);

  const openThread = async (chat) => {
    if (chat?.id) {
      markChatAsRead(chat.id);
      setChats((prev) =>
        prev.map((c) => (c.id === chat.id ? { ...c, isUnread: false, unreadCount: 0 } : c))
      );
    }
    setOpenChat(chat);
    setMessages([]);
    setMessagesLoading(true);
    setError(null);
    try {
      const fetched = await getMessages(chat.id);
      setMessages(fetched || []);
    } catch (e) {
      describe(e);
    } finally {
      setMessagesLoading(false);
    }
  };

  // The toast for a message that arrived in another conversation needs the *current* chat list
  // when it is tapped, not the one that existed when the push landed.
  const chatsRef = useRef(chats);
  useEffect(() => { chatsRef.current = chats; }, [chats]);
  const openThreadRef = useRef(openThread);
  useEffect(() => { openThreadRef.current = openThread; });


  const handleSend = async () => {
    const text = draft.trim();
    if (!text || !openChat || sending) return;

    setSending(true);
    setDraft("");
    try {
      let chatId = openChat.id;
      // If this is a new chat, we deferred creating the thread to avoid blank notifications.
      // Create it now before sending the message.
      if (openChat.isPending) {
        chatId = await openDirectChat(openChat.email);
        setOpenChat({ ...openChat, id: chatId, isPending: false });
      }

      const sent = await sendMessage(chatId, text);
      if (sent) {
        setMessages((prev) => [...prev, { ...sent, fromId: me?.id ?? sent.fromId }]);
        requestAnimationFrame(() => threadRef.current?.scrollToEnd({ animated: true }));
      }

      // The message is away, so the wish counts. Recorded after the send and never before:
      // opening the screen and changing your mind should not mark the celebrant as wished.
      // A failure here is not worth interrupting them for — the message did arrive.
      if (wishContext?.employeeId) {
        try {
          await api.sendCelebrationWish(wishContext.employeeId, wishContext.wishType || "birthday");
        } catch (recordError) {
          // console.warn("[Chat] Wish sent but not recorded:", recordError?.message);
        }
      }
    } catch (e) {
      // Put the text back rather than losing what they typed.
      setDraft(text);
      describe(e);
    } finally {
      setSending(false);
    }
  };

  // Start SignalR connection when chat screen is active
  useEffect(() => {
    if (isFocused) {
      teamsSignalR.start();
    }
  }, [isFocused]);

  // Join/leave chat room when openChat changes
  useEffect(() => {
    if (openChat?.id && isFocused) {
      teamsSignalR.joinChat(openChat.id);
    }
    return () => {
      if (openChat?.id) {
        teamsSignalR.leaveChat(openChat.id);
      }
    };
  }, [openChat?.id, isFocused]);

  // Listen for real-time pushed messages via SignalR and handle re-sync on reconnect
  useEffect(() => {
    const unsubMessage = teamsSignalR.onReceiveMessage(async (payload) => {
      try {
        console.log("[DEBUG_SIGNALR] onReceiveMessage fired!");
        console.log("[DEBUG_SIGNALR] Raw payload:", JSON.stringify(payload));

        if (!payload) return;
        const msgChatId = payload.chatId;
        const currentOpenChatId = openChatRef.current?.id;

        console.log(`[DEBUG_SIGNALR] Received msgChatId: ${msgChatId}, Current openChat?.id: ${currentOpenChatId}`);

        // If user is currently in this exact conversation thread
        if (currentOpenChatId && msgChatId === currentOpenChatId) {
          console.log("[DEBUG_SIGNALR] Condition met! Updating messages state for open chat.");
          let pushedMsg = null;

          if (payload.messageId) {
             try {
               pushedMsg = await getMessage(currentOpenChatId, payload.messageId);
             } catch (e) {
               // The webhook often beats Graph API indexing by a few milliseconds.
               console.log("[DEBUG_SIGNALR] Message not found immediately, retrying after delay...");
               await new Promise(r => setTimeout(r, 1500));
               try {
                 pushedMsg = await getMessage(currentOpenChatId, payload.messageId);
               } catch(err) {
                 console.log("[DEBUG_SIGNALR] Message fetch failed on retry:", err.message);
               }
             }
          }

          if (pushedMsg && pushedMsg.id) {
            setMessages((prev) => {
              if (prev.some(m => m.id === pushedMsg.id)) return prev;

              const merged = [...prev, pushedMsg].sort(
                (a, b) => new Date(a.createdAt) - new Date(b.createdAt)
              );
              requestAnimationFrame(() => threadRef.current?.scrollToEnd({ animated: true }));
              return merged;
            });
          }
        } else {
          console.log("[DEBUG_SIGNALR] Condition NOT met. Pushing to toast notification / unread count instead.");
          // Message is for another conversation or user is on Chats list
          const senderName = payload.message?.from?.user?.displayName || payload.senderName || "Teams Contact";
          const rawContent = payload.message?.body?.content || payload.content || "";
          const previewText = rawContent ? stripHtml(rawContent) || "Sent a message" : "Sent a message";

          if (isFocused) {
            setToastNotification({
              chatId: msgChatId,
              senderName,
              text: previewText,
            });
          }

          setChats((prev) => {
            const targetIndex = prev.findIndex((c) => c.id === msgChatId);
            if (targetIndex === -1) {
              loadChats({ silent: true });
              return prev;
            }

            const updated = [...prev];
            const chat = updated[targetIndex];
            const updatedChat = {
              ...chat,
              preview: previewText,
              lastActivity: new Date().toISOString(),
              isUnread: true,
              unreadCount: (chat.unreadCount || 0) + 1,
            };

            updated.splice(targetIndex, 1);
            updated.unshift(updatedChat);
            return updated;
          });
        }
      } catch (e) {
        // Silent error
      }
    });

    const unsubReconnect = teamsSignalR.onReconnected(async () => {
      const currentOpenChatId = openChatRef.current?.id;
      if (currentOpenChatId) {
        try {
          const fresh = await getMessages(currentOpenChatId);
          setMessages(fresh);
        } catch (e) {
          // Silent reconnect error
        }
      }
    });

    return () => {
      unsubMessage();
      unsubReconnect();
    };
  }, [isFocused, loadChats]);

  /**
   * Hands a pushed message preview to the app-wide toast host.
   *
   * This was `Components/InAppToast.js`, a chat-only overlay pinned inside this screen. It is the
   * same trigger (only while focused, only for a conversation other than the open one) and the same
   * tap target — it just uses the host that every other screen already reports through.
   */
  useEffect(() => {
    if (!toastNotification) return;
    const pushed = toastNotification;
    setToastNotification(null);

    // InAppToast's press handler was guarded by `if (toast?.chatId)`. Keep that guard: a SignalR
    // payload without a chatId would otherwise open a thread whose id is undefined, and
    // getMessages(undefined) leaves the user stranded in an empty thread with an error line.
    const openPushed = () => {
      if (!pushed.chatId) return;
      const target =
        (chatsRef.current || []).find((c) => c.id === pushed.chatId)
        || { id: pushed.chatId, title: pushed.senderName };
      openThreadRef.current?.(target);
    };

    toast.show({
      variant: "info",
      title: pushed.senderName,
      message: pushed.text,
      actionLabel: "Open",
      onAction: openPushed,
      onPress: openPushed,
    });
  }, [toast, toastNotification]);

  const handlePickAndSendFile = async () => {
    if (!openChat?.id || uploadingFile) return;
    try {
      const result = await DocumentPicker.getDocumentAsync({
        type: "*/*",
        copyToCacheDirectory: true,
      });

      if (result.canceled || !result.assets || result.assets.length === 0) return;
      const file = result.assets[0];

      if (file.size && file.size > 25 * 1024 * 1024) {
        toast.warning("Please select a file smaller than 25 MB.", { title: "File too large" });
        return;
      }

      setUploadingFile(true);
      setError(null);

      const res = await api.uploadChatFile(openChat.id, file);

      if (res && res.isSuccess) {
        const latestMsgs = await getMessages(openChat.id);
        setMessages(latestMsgs);
        requestAnimationFrame(() => threadRef.current?.scrollToEnd({ animated: true }));
      } else if (res?.code === "PERMISSION_DENIED") {
        // Every word of the original message is kept, one tap away, at no cost in layout.
        toast.show({
          variant: "warning",
          title: CONSENT_DETAIL.title,
          message: "File sharing needs administrator consent in Azure AD.",
          actionLabel: "Details",
          onAction: () => setInfoSheet(CONSENT_DETAIL),
          onPress: () => setInfoSheet(CONSENT_DETAIL),
        });
      } else {
        toast.show({
          variant: "error",
          title: "Upload failed",
          message: res?.message || "Could not share the file.",
          actionLabel: "Retry",
          onAction: handlePickAndSendFile,
        });
      }
    } catch (e) {
      toast.error(e?.message || "Failed to pick file.");
    } finally {
      setUploadingFile(false);
    }
  };

  // The emoji keyboard is an overlay this screen renders itself, so per UI_KIT §3 it has to claim
  // the Android back press while it is open — otherwise back escapes past it and leaves the thread.
  useBackInterceptor(
    showEmojiPicker,
    useCallback(() => {
      setShowEmojiPicker(false);
      return true;
    }, [])
  );

  const toggleEmojiPicker = () => {
    if (showEmojiPicker) {
      setShowEmojiPicker(false);
    } else {
      Keyboard.dismiss();
      setTimeout(() => {
        setShowEmojiPicker(true);
      }, 100);
    }
  };

  // The "+" menu closes before it hands off, so the emoji keyboard's own dismiss-then-open
  // sequence is never racing a sheet that is still on screen.
  const chooseAttachFile = () => {
    setAttachSheet(false);
    setTimeout(handlePickAndSendFile, motion.base);
  };

  const chooseEmoji = () => {
    setAttachSheet(false);
    setTimeout(toggleEmojiPicker, motion.base);
  };

  const inThread = openChat !== null;
  const threadEmail = inThread ? (openChat.email || openChat.otherEmail || "") : "";
  const hasQuery = searchQuery.trim().length > 0;

  /* ------------------------------------------------------------------ banner */

  // Three mutually exclusive failure states, one slot. `canConnect` still decides whether the
  // Microsoft sign-in button renders at all.
  let banner = null;
  if (unavailable && canConnect) {
    banner = {
      tone: "info",
      icon: "logo-microsoft",
      title: "Connect Microsoft Teams",
      body: unavailable,
      actionLabel: "Connect",
      onAction: handleConnect,
      loading: connecting,
    };
  } else if (unavailable) {
    banner = {
      tone: "warning",
      icon: "information-circle-outline",
      title: "Teams chat needs a full build",
      body: unavailable,
    };
  } else if (error && !inThread) {
    banner = {
      tone: "danger",
      icon: "alert-circle-outline",
      title: "Could not load chats",
      body: error,
      actionLabel: "Retry",
      onAction: () => loadChats(),
    };
  }

  /* ------------------------------------------------------------------ list */

  const listItems = pane === "chats" ? existingChats : directoryUsers;

  // The old screen listed matching conversations AND matching colleagues together under two
  // headings, so a query never hid half its own results. Split across two panes, an empty pane has
  // to say where the rest of the matches went instead of claiming there are none.
  const otherPane = pane === "chats" ? "directory" : "chats";
  const otherCount = pane === "chats" ? directoryUsers.length : existingChats.length;
  const otherNoun = otherPane === "directory"
    ? `${otherCount} matching ${otherCount === 1 ? "colleague" : "colleagues"}`
    : `${otherCount} matching ${otherCount === 1 ? "conversation" : "conversations"}`;

  const listEmpty = loading
    ? null
    : hasQuery
      ? (
        <EmptyState
          compact
          icon="search-outline"
          title={otherCount > 0 ? "Nothing in this tab" : "No results"}
          message={
            otherCount > 0
              ? `${otherNoun} in ${otherPane === "directory" ? "Directory" : "Chats"}.`
              : `Nothing matching "${searchQuery.trim()}"`
          }
          actionLabel={
            otherCount > 0
              ? (otherPane === "directory" ? "Show directory" : "Show chats")
              : "Clear search"
          }
          onAction={
            otherCount > 0
              ? () => setPane(otherPane)
              : () => setSearchQuery("")
          }
        />
      )
      : pane === "chats"
        ? (
          <EmptyState
            compact
            icon="chatbubbles-outline"
            title="No conversations yet"
            message="Chats you have in Microsoft Teams will appear here."
            actionLabel="Browse directory"
            onAction={() => setPane("directory")}
          />
        )
        : (
          <EmptyState
            compact
            icon="people-outline"
            title="Nobody to show"
            message="You already have a conversation with everyone in the directory."
          />
        );

  const listView = (
    <View style={styles.pane}>
      <View style={styles.band}>
        <Segmented
          size="sm"
          value={pane}
          onChange={setPane}
          options={[
            { key: "chats", label: "Chats", count: existingChats.length },
            { key: "directory", label: "Directory", count: directoryUsers.length },
          ]}
        />
      </View>

      {banner ? (
        <StatusBanner
          {...banner}
          expanded={bannerOpen}
          onToggle={() => setBannerOpen((v) => !v)}
        />
      ) : null}

      <Card tight style={styles.listCard}>
        {loading ? (
          <View style={styles.skeletonWrap}>
            {[0, 1, 2, 3, 4, 5].map((i) => (
              <View key={i} style={[styles.row, i < 5 && styles.rowDivider]}>
                <Skeleton width={scale(36)} height={scale(36)} radius={radius.pill} delay={i * 90} />
                <View style={styles.rowBody}>
                  <Skeleton width="52%" height={vs(11)} delay={i * 90} />
                  <Skeleton width="78%" height={vs(9)} delay={i * 90 + 60} style={styles.skeletonLine} />
                </View>
              </View>
            ))}
          </View>
        ) : (
          <FlatList
            data={listItems}
            keyExtractor={(item, index) =>
              String(pane === "chats" ? item.id : (item.id || item.employeeId || item.email || index))
            }
            contentContainerStyle={styles.listContent}
            keyboardShouldPersistTaps="handled"
            showsVerticalScrollIndicator={false}
            ListEmptyComponent={listEmpty}
            refreshControl={
              <RefreshControl
                refreshing={refreshing}
                onRefresh={() => {
                  setRefreshing(true);
                  loadChats({ silent: true });
                }}
                colors={[colors.brand]}
                tintColor={colors.brand}
                progressBackgroundColor={colors.card}
              />
            }
            renderItem={({ item, index }) =>
              pane === "chats" ? (
                <ConversationRow
                  chat={item}
                  last={index === listItems.length - 1}
                  onPress={() => openThread(item)}
                />
              ) : (
                <DirectoryRow
                  user={item}
                  last={index === listItems.length - 1}
                  onPress={() => handleStartUserChat(item)}
                />
              )
            }
          />
        )}
      </Card>
    </View>
  );

  /* ------------------------------------------------------------------ thread */

  const threadView = (
    <View style={styles.pane}>
      {banner ? (
        <StatusBanner
          {...banner}
          expanded={bannerOpen}
          onToggle={() => setBannerOpen((v) => !v)}
        />
      ) : null}

      {messagesLoading ? (
        <View style={styles.threadSkeleton}>
          {[0, 1, 2, 3].map((i) => (
            <View key={i} style={[styles.bubbleRow, i % 2 === 1 && styles.bubbleRowMine]}>
              <Skeleton
                width={i % 2 === 1 ? scale(150) : scale(196)}
                height={vs(42)}
                radius={radius.lg}
                delay={i * 110}
              />
            </View>
          ))}
        </View>
      ) : (
        <FlatList
          ref={threadRef}
          data={messages}
          keyExtractor={(m) => m.id}
          contentContainerStyle={styles.threadContent}
          keyboardShouldPersistTaps="handled"
          showsVerticalScrollIndicator={false}
          onContentSizeChange={() => threadRef.current?.scrollToEnd({ animated: false })}
          ListEmptyComponent={
            <EmptyState
              compact
              icon="chatbubble-ellipses-outline"
              title="No messages yet"
              message="Say something to start the conversation."
            />
          }
          renderItem={({ item }) => (
            <MessageBubble item={item} mine={Boolean(me?.id && item.fromId === me.id)} />
          )}
        />
      )}

      {/* Deliberately inline and persistent, not a toast: handleSend puts the typed text back in
          the composer on failure, so the reason has to stay next to the restored draft. */}
      {error ? (
        <View style={styles.inlineError}>
          <Ionicons name="alert-circle" size={scale(13)} color={DANGER.base} />
          <Text style={styles.inlineErrorText} numberOfLines={2}>{error}</Text>
          {draft.trim() ? (
            <Pressable onPress={handleSend} hitSlop={8} accessibilityRole="button">
              <Text style={styles.inlineErrorAction}>Retry</Text>
            </Pressable>
          ) : null}
          <Pressable onPress={() => setError(null)} hitSlop={8} accessibilityLabel="Dismiss">
            <Ionicons name="close" size={scale(14)} color={DANGER.text} />
          </Pressable>
        </View>
      ) : null}

      <View style={styles.composerWrap}>
        {/* The 32pt "Uploading file to Teams..." strip used to push the whole thread up
            mid-upload. A 4pt line says the same thing without moving the conversation. */}
        {uploadingFile ? <ProgressBar indeterminate /> : null}

        <View style={styles.composer}>
          {uploadingFile ? (
            <View style={styles.composerBusy} accessibilityLabel="Uploading file to Teams">
              <Spinner size={scale(18)} strokeWidth={2} />
            </View>
          ) : (
            <IconButton
              icon="add"
              variant="soft"
              tone="brand"
              onPress={() => setAttachSheet(true)}
              disabled={sending}
              accessibilityLabel="Add attachment or emoji"
            />
          )}

          <TextInput
            style={styles.composerInput}
            placeholder="Write a message…"
            placeholderTextColor={colors.faint}
            value={draft}
            onChangeText={setDraft}
            onFocus={() => setShowEmojiPicker(false)}
            multiline
          />

          {sending ? (
            <View style={styles.composerBusy}>
              <Spinner size={scale(18)} strokeWidth={2} />
            </View>
          ) : (
            <IconButton
              icon="send"
              variant="solid"
              tone="onBrand"
              onPress={handleSend}
              disabled={!draft.trim()}
              accessibilityLabel="Send"
            />
          )}
        </View>

        {/* Left exactly as it was: the library renders its own bottom sheet and owns the
            keyboard interplay. Only its palette is wired to the tokens. */}
        <EmojiPicker
          open={showEmojiPicker}
          onClose={() => setShowEmojiPicker(false)}
          onEmojiSelected={(emojiObj) => {
            setDraft((prev) => prev + (emojiObj.emoji || ""));
          }}
          theme={EMOJI_THEME}
        />
      </View>
    </View>
  );

  return (
    <ScreenScaffold
      title={inThread ? openChat.title : "Teams Chat"}
      subtitle={inThread && threadEmail ? threadEmail : undefined}
      onBack={() => (inThread ? setOpenChat(null) : navigation?.goBack())}
      actions={[{
        icon: "notifications-outline",
        onPress: onNotificationsPress,
        badge: unreadCount,
        label: "Notifications",
      }]}
      headerBelow={inThread ? null : (
        <Field
          icon="search-outline"
          placeholder="Search chats or people"
          value={searchQuery}
          onChangeText={setSearchQuery}
          autoCapitalize="none"
          autoCorrect={false}
          right={searchQuery.length > 0 ? (
            <Pressable
              onPress={() => setSearchQuery("")}
              hitSlop={8}
              accessibilityLabel="Clear search"
            >
              <Ionicons name="close-circle" size={layout.iconMd} color={colors.disabled} />
            </Pressable>
          ) : null}
        />
      )}
      scroll={false}
      avoidKeyboard
      contentStyle={keyboardUp ? styles.bodyKeyboardUp : undefined}
    >
      {inThread ? threadView : listView}

      <Sheet
        visible={attachSheet}
        onClose={() => setAttachSheet(false)}
        title="Add to message"
        snap="auto"
        scroll={false}
      >
        <ListRow
          icon="document-attach-outline"
          title="Attach a file"
          subtitle="Shared into this Teams chat, up to 25 MB"
          onPress={chooseAttachFile}
        />
        <ListRow
          icon="happy-outline"
          title="Emoji"
          subtitle="Insert an emoji into your message"
          onPress={chooseEmoji}
          last
        />
      </Sheet>

      <Sheet
        visible={!!infoSheet}
        onClose={() => setInfoSheet(null)}
        title={infoSheet?.title}
        snap="auto"
        scroll={false}
      >
        <Text style={styles.sheetBody}>{infoSheet?.message}</Text>
      </Sheet>
    </ScreenScaffold>
  );
}

/* ==================================================================== pieces */

/**
 * The one banner slot.
 *
 * It sits above the list rather than replacing it, which is the whole point: a transient Graph
 * error used to blank a screen full of perfectly good cached conversations.
 */
function StatusBanner({ tone, icon, title, body, actionLabel, onAction, loading, expanded, onToggle }) {
  const palette = statusTone(tone);
  const long = (body || "").length > 90;

  return (
    <View style={styles.bannerWrap}>
      <Card tight style={styles.banner}>
        <View style={styles.bannerRow}>
          <View style={[styles.bannerIcon, { backgroundColor: palette.soft }]}>
            <Ionicons name={icon} size={layout.iconMd} color={palette.base} />
          </View>

          <View style={styles.bannerText}>
            <Text style={styles.bannerTitle} numberOfLines={1}>{title}</Text>
            {!!body && (
              <Text style={styles.bannerBody} numberOfLines={expanded ? undefined : 2}>
                {body}
              </Text>
            )}
          </View>

          {!!actionLabel && (
            <Button
              title={actionLabel}
              onPress={onAction}
              size="sm"
              variant="soft"
              tone={tone === "info" ? "brand" : tone}
              loading={loading}
              icon={icon === "logo-microsoft" ? "logo-microsoft" : undefined}
            />
          )}
        </View>

        {long ? (
          <Pressable onPress={onToggle} hitSlop={8} style={styles.bannerMore} accessibilityRole="button">
            <Text style={styles.bannerMoreText}>{expanded ? "Hide details" : "Details"}</Text>
            <Ionicons
              name={expanded ? "chevron-up" : "chevron-down"}
              size={scale(12)}
              color={colors.brand}
            />
          </Pressable>
        ) : null}
      </Card>
    </View>
  );
}

/** One conversation. 52pt, hairline-divided, inside the list card. */
function ConversationRow({ chat, onPress, last }) {
  const unread = !!chat.isUnread;
  return (
    <Pressable
      onPress={onPress}
      android_ripple={{ color: colors.brandTint }}
      style={({ pressed }) => [
        styles.row,
        !last && styles.rowDivider,
        unread && styles.rowUnread,
        pressed && styles.rowPressed,
      ]}
    >
      <Avatar
        source={chat.avatar || chat.photo || chat.profilePhotoUrl || chat.image}
        name={chat.title}
        size={scale(36)}
      />

      <View style={styles.rowBody}>
        <View style={styles.rowTop}>
          <Text style={[styles.rowTitle, unread && styles.rowTitleUnread]} numberOfLines={1}>
            {chat.title}
          </Text>
          <Text style={[styles.rowTime, unread && styles.rowTimeUnread]} numberOfLines={1}>
            {formatDay(chat.lastActivity)}
          </Text>
        </View>

        <View style={styles.rowBottom}>
          <Text style={[styles.rowPreview, unread && styles.rowPreviewUnread]} numberOfLines={1}>
            {chat.preview || "No messages yet"}
          </Text>

          {chat.chatType === "group" ? (
            <Chip
              icon="people-outline"
              label={String(chat.memberCount ?? "")}
              tone="info"
              variant="soft"
              size="sm"
              style={styles.rowChip}
            />
          ) : null}

          {unread ? (
            <Chip
              label={chat.unreadCount > 9 ? "9+" : String(chat.unreadCount || 1)}
              tone="info"
              variant="solid"
              size="sm"
              style={styles.rowChip}
            />
          ) : null}
        </View>
      </View>
    </Pressable>
  );
}

/** One colleague you do not have a thread with yet. */
function DirectoryRow({ user, onPress, last }) {
  const name = user.fullName || user.userName || user.name || "Employee";
  const photo = user.profilePhotoUrl || user.profilePhoto || user.photo || user.image || user.avatar;
  const subtitle = [user.designation || user.role, user.department || user.departmentName]
    .filter(Boolean)
    .join(" · ");

  return (
    <Pressable
      onPress={onPress}
      android_ripple={{ color: colors.brandTint }}
      style={({ pressed }) => [styles.row, !last && styles.rowDivider, pressed && styles.rowPressed]}
    >
      <Avatar source={photo} name={name} size={scale(36)} />

      <View style={styles.rowBody}>
        <Text style={styles.rowTitle} numberOfLines={1}>{name}</Text>
        <Text style={styles.rowPreview} numberOfLines={1}>
          {subtitle || user.email || "Team Member"}
        </Text>
      </View>

      <Chip
        label="New Chat"
        icon="chatbubble-ellipses-outline"
        tone="success"
        variant="soft"
        size="sm"
      />
    </Pressable>
  );
}

/**
 * One message.
 *
 * The timestamp rides at the end of the last text line instead of on its own row, which is about
 * 15pt back per bubble — roughly a fifth more conversation per screen.
 */
function MessageBubble({ item, mine }) {
  const attachment = parseAttachment(item);
  const fileIcon = attachment ? getFileIconInfo(attachment.name) : null;
  const displayText = item.text || "";
  const showText = Boolean(displayText) && (!attachment || !displayText.startsWith("📎"));
  const hasImages = Array.isArray(item.images) && item.images.length > 0;
  const fallbackText = !showText && !attachment && !hasImages;
  const time = formatTime(item.createdAt);
  const inlineTime = showText || fallbackText;

  return (
    <View style={[styles.bubbleRow, mine && styles.bubbleRowMine]}>
      <View style={[styles.bubble, mine ? styles.bubbleMine : styles.bubbleTheirs]}>
        {!mine ? <Text style={styles.bubbleSender} numberOfLines={1}>{item.fromName}</Text> : null}

        {attachment ? (
          <Pressable
            style={[styles.attachment, mine ? styles.attachmentMine : styles.attachmentTheirs]}
            onPress={() => Linking.openURL(attachment.url)}
          >
            <View style={[styles.attachmentIcon, { backgroundColor: fileIcon.bg }]}>
              <Ionicons name={fileIcon.icon} size={layout.iconMd} color={fileIcon.color} />
            </View>
            <View style={styles.attachmentText}>
              <Text style={[styles.attachmentName, mine && styles.attachmentNameMine]} numberOfLines={1}>
                {attachment.name}
              </Text>
              <Text style={[styles.attachmentSize, mine && styles.attachmentSizeMine]} numberOfLines={1}>
                {attachment.size ? `${attachment.size} • ` : ""}{fileIcon.label}
              </Text>
            </View>
            <Ionicons
              name="open-outline"
              size={layout.iconSm}
              color={mine ? colors.onBrandMuted : colors.muted}
            />
          </Pressable>
        ) : null}

        {hasImages ? (
          <View style={styles.stickerWrap}>
            {item.images.map((img, idx) => (
              <Image
                key={idx}
                source={{ uri: img.url }}
                style={styles.sticker}
                resizeMode="contain"
              />
            ))}
          </View>
        ) : null}

        {showText ? (
          <Text style={[styles.bubbleText, mine && styles.bubbleTextMine]}>
            {displayText}
            <Text style={[styles.bubbleTime, mine && styles.bubbleTimeMine]}>{`  ${time}`}</Text>
          </Text>
        ) : fallbackText ? (
          <Text style={[styles.bubbleText, mine && styles.bubbleTextMine]}>
            💬 Message
            <Text style={[styles.bubbleTime, mine && styles.bubbleTimeMine]}>{`  ${time}`}</Text>
          </Text>
        ) : null}

        {!inlineTime ? (
          <Text style={[styles.bubbleTime, styles.bubbleTimeAlone, mine && styles.bubbleTimeMine]}>
            {time}
          </Text>
        ) : null}
      </View>
    </View>
  );
}

/* ==================================================================== helpers */

function parseAttachment(item) {
  if (!item) return null;

  // Don't treat sticker / hosted content image messages as generic file attachments
  if (item.isSticker || (Array.isArray(item.images) && item.images.length > 0)) {
    return null;
  }

  const content = item.html || item.text || "";

  // Ignore hosted content and $value URLs
  if (content.includes("/hostedContents/") || content.includes("hosted-contents") || content.includes("$value")) {
    return null;
  }

  const match = content.match(/<a\s+href=["']([^"']+)["'][^>]*>(.*?)<\/a>/i);
  if (match) {
    const url = match[1];
    if (url.includes("/hostedContents/") || url.includes("hosted-contents") || url.includes("$value")) {
      return null;
    }
    const name = match[2].replace(/<[^>]+>/g, "").trim();
    const sizeMatch = content.match(/\(([\d.]+\s*(?:KB|MB|GB))\)/i);
    const size = sizeMatch ? sizeMatch[1] : "";
    return { url, name, size };
  }

  const urlMatch = content.match(/https?:\/\/[^\s<]+/i);
  if (urlMatch) {
    const url = urlMatch[0];
    if (url.includes("/hostedContents/") || url.includes("hosted-contents") || url.includes("$value")) {
      return null;
    }
    const fileName = url.split("/").pop().split("?")[0] || "Attachment";
    if (fileName === "$value" || fileName.toLowerCase() === "hostedcontents") {
      return null;
    }
    return { url, name: decodeURIComponent(fileName), size: "" };
  }

  return null;
}

/**
 * Icon, colour, tint and label for a file type.
 *
 * Same `{ icon, color, bg, label }` contract as before — the six hand-picked violet/amber/emerald
 * pairs are now the shared status tones, so a spreadsheet is the same green as an approval.
 */
function getFileIconInfo(fileName = "") {
  const ext = String(fileName).split(".").pop().toLowerCase();
  if (["pdf"].includes(ext)) {
    return { icon: "document-text-outline", color: DANGER.base, bg: DANGER.soft, label: "PDF" };
  }
  if (["doc", "docx"].includes(ext)) {
    return { icon: "document-outline", color: INFO.base, bg: INFO.soft, label: "Word" };
  }
  if (["xls", "xlsx", "csv"].includes(ext)) {
    return { icon: "stats-chart-outline", color: SUCCESS.base, bg: SUCCESS.soft, label: "Excel" };
  }
  if (["png", "jpg", "jpeg", "gif", "webp"].includes(ext)) {
    return { icon: "image-outline", color: colors.accent, bg: colors.accentTint, label: "Image" };
  }
  if (["zip", "rar", "7z", "tar", "gz"].includes(ext)) {
    return { icon: "archive-outline", color: WARNING.base, bg: WARNING.soft, label: "Archive" };
  }
  return { icon: "document-attach-outline", color: NEUTRAL.text, bg: NEUTRAL.soft, label: "File" };
}

function formatTime(iso) {
  if (!iso) return "";
  try {
    return new Date(iso).toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  } catch {
    return "";
  }
}

function formatDay(iso) {
  if (!iso) return "";
  try {
    const d = new Date(iso);
    const today = new Date();
    const sameDay = d.toDateString() === today.toDateString();
    return sameDay
      ? d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" })
      : d.toLocaleDateString([], { month: "short", day: "numeric" });
  } catch {
    return "";
  }
}

/* ==================================================================== styles */

const DANGER = statusTone("danger");
const INFO = statusTone("info");
const SUCCESS = statusTone("success");
const WARNING = statusTone("warning");
const NEUTRAL = statusTone("neutral");

/**
 * The emoji keyboard's palette.
 *
 * The library draws its own bottom sheet, so this is the only way to stop it being the one surface
 * in the app with its own colour language.
 */
const EMOJI_THEME = {
  backdrop: colors.scrim,
  knob: colors.borderStrong,
  container: colors.card,
  header: colors.muted,
  skinTonesContainer: colors.well,
  category: {
    icon: colors.faint,
    iconActive: colors.onBrand,
    container: colors.well,
    containerActive: colors.brand,
  },
  search: {
    text: colors.heading,
    placeholder: colors.faint,
    background: colors.well,
    border: colors.border,
  },
};

const styles = StyleSheet.create({
  pane: {
    flex: 1,
  },

  // Cancels the scaffold's bottom gesture inset while the keyboard covers the system bar, so the
  // composer sits on the keyboard rather than one inset above it.
  bodyKeyboardUp: {
    paddingBottom: 0,
  },

  // The control band under the header. `scroll={false}` means the scaffold gives the body no
  // gutter, so the panes own their horizontal rhythm — one value, from the token.
  band: {
    paddingHorizontal: space.gutter,
    paddingTop: space.md,
    paddingBottom: space.sm,
  },

  /* ---------------------------------------------------------------- banner */
  bannerWrap: {
    paddingHorizontal: space.gutter,
    paddingBottom: space.sm,
  },
  banner: {
    padding: space.md,
  },
  bannerRow: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
  },
  bannerIcon: {
    width: scale(28),
    height: scale(28),
    borderRadius: radius.sm,
    alignItems: "center",
    justifyContent: "center",
  },
  bannerText: {
    flex: 1,
  },
  bannerTitle: {
    ...type.label,
    color: colors.heading,
    fontWeight: "700",
  },
  bannerBody: {
    ...type.caption,
    marginTop: 1,
    lineHeight: scale(15),
  },
  bannerMore: {
    flexDirection: "row",
    alignItems: "center",
    alignSelf: "flex-start",
    gap: space.xxs,
    marginTop: space.xs,
  },
  bannerMoreText: {
    fontSize: scale(11),
    fontWeight: "700",
    color: colors.brand,
  },

  /* ---------------------------------------------------------------- list */
  listCard: {
    flex: 1,
    padding: 0,
    overflow: "hidden",
    marginHorizontal: space.gutter,
    marginBottom: space.md,
  },
  listContent: {
    paddingHorizontal: space.md,
    flexGrow: 1,
  },
  skeletonWrap: {
    paddingHorizontal: space.md,
  },
  skeletonLine: {
    marginTop: space.sm,
  },

  row: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.md,
    paddingVertical: space.sm,
    minHeight: layout.listRowDense,
  },
  rowDivider: {
    borderBottomWidth: 1,
    borderBottomColor: colors.divider,
  },
  rowUnread: {
    backgroundColor: colors.brandTint,
  },
  rowPressed: {
    opacity: 0.75,
  },
  rowBody: {
    flex: 1,
  },
  rowTop: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
  },
  rowTitle: {
    ...type.label,
    flex: 1,
    color: colors.heading,
    fontWeight: "600",
  },
  rowTitleUnread: {
    fontWeight: "800",
  },
  rowTime: {
    ...type.micro,
    fontWeight: "600",
  },
  rowTimeUnread: {
    color: colors.brand,
  },
  rowBottom: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    marginTop: 1,
  },
  rowPreview: {
    ...type.caption,
    flex: 1,
  },
  rowPreviewUnread: {
    color: colors.body,
    fontWeight: "700",
  },
  rowChip: {
    alignSelf: "center",
  },

  /* ---------------------------------------------------------------- thread */
  threadContent: {
    paddingHorizontal: space.gutter,
    paddingTop: space.md,
    paddingBottom: space.sm,
  },
  threadSkeleton: {
    flex: 1,
    paddingHorizontal: space.gutter,
    paddingTop: space.md,
  },
  bubbleRow: {
    flexDirection: "row",
    marginBottom: space.sm,
  },
  bubbleRowMine: {
    justifyContent: "flex-end",
  },
  bubble: {
    maxWidth: "82%",
    borderRadius: radius.lg,
    paddingHorizontal: space.md,
    paddingVertical: space.sm,
  },
  bubbleTheirs: {
    backgroundColor: colors.card,
    borderWidth: 1,
    borderColor: colors.border,
    borderTopLeftRadius: radius.sm,
  },
  bubbleMine: {
    backgroundColor: colors.brand,
    borderTopRightRadius: radius.sm,
  },
  bubbleSender: {
    ...type.micro,
    color: colors.brand,
    marginBottom: 2,
  },
  bubbleText: {
    fontSize: scale(12.5),
    fontWeight: "500",
    color: colors.body,
    lineHeight: scale(18),
  },
  bubbleTextMine: {
    color: colors.onBrand,
  },
  bubbleTime: {
    fontSize: scale(9),
    fontWeight: "600",
    color: colors.faint,
  },
  bubbleTimeMine: {
    color: colors.onBrandMuted,
  },
  bubbleTimeAlone: {
    alignSelf: "flex-end",
    marginTop: 2,
  },

  attachment: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.sm,
    borderRadius: radius.md,
    padding: space.sm,
    marginBottom: space.xs,
    minWidth: scale(176),
  },
  attachmentMine: {
    backgroundColor: colors.glassFillStrong,
  },
  attachmentTheirs: {
    backgroundColor: colors.well,
  },
  attachmentIcon: {
    width: scale(28),
    height: scale(28),
    borderRadius: radius.sm,
    alignItems: "center",
    justifyContent: "center",
  },
  attachmentText: {
    flex: 1,
  },
  attachmentName: {
    ...type.label,
    color: colors.heading,
    fontWeight: "700",
  },
  attachmentNameMine: {
    color: colors.onBrand,
  },
  attachmentSize: {
    ...type.micro,
  },
  attachmentSizeMine: {
    color: colors.onBrandMuted,
  },

  stickerWrap: {
    marginVertical: space.xs,
    alignItems: "flex-start",
  },
  sticker: {
    width: scale(124),
    height: scale(124),
    borderRadius: radius.sm,
  },

  /* ---------------------------------------------------------------- composer */
  inlineError: {
    flexDirection: "row",
    alignItems: "center",
    gap: space.xs,
    paddingHorizontal: space.gutter,
    paddingVertical: space.xs,
    backgroundColor: DANGER.soft,
    borderTopWidth: 1,
    borderTopColor: DANGER.border,
  },
  inlineErrorText: {
    ...type.caption,
    flex: 1,
    color: DANGER.text,
  },
  inlineErrorAction: {
    fontSize: scale(11),
    fontWeight: "800",
    color: DANGER.text,
    paddingHorizontal: space.xs,
  },
  composerWrap: {
    backgroundColor: colors.card,
    borderTopWidth: 1,
    borderTopColor: colors.border,
  },
  composer: {
    flexDirection: "row",
    alignItems: "flex-end",
    gap: space.sm,
    paddingHorizontal: space.md,
    paddingVertical: space.sm,
  },
  composerInput: {
    flex: 1,
    maxHeight: vs(96),
    minHeight: vs(36),
    backgroundColor: colors.well,
    borderRadius: radius.pill,
    paddingHorizontal: space.lg,
    paddingTop: vs(8),
    paddingBottom: vs(8),
    fontSize: scale(12.5),
    color: colors.heading,
  },
  composerBusy: {
    width: layout.glassBtn,
    height: layout.glassBtn,
    borderRadius: radius.pill,
    backgroundColor: colors.brandTint,
    alignItems: "center",
    justifyContent: "center",
  },

  /* ---------------------------------------------------------------- sheets */
  sheetBody: {
    ...type.body,
    lineHeight: scale(19),
  },
});
