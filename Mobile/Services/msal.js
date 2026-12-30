import PublicClientApplication from "react-native-msal";

// The Asset Management server validates Microsoft ID tokens against its own Azure App ClientId.
// Use the AM Azure App ClientId so the token audience matches what AM's /api/external/auth/microsoft expects.
// Both apps are in the same Azure tenant so the user signs into the same Microsoft account.
const AZURE_CLIENT_ID =
  process.env.EXPO_PUBLIC_AZURE_CLIENT_ID ||
  process.env.AZURE_CLIENT_ID ||
  "ab34deba-f294-4103-995f-0f93546acb2e";

const AZURE_TENANT_ID =
  process.env.EXPO_PUBLIC_AZURE_TENANT_ID ||
  process.env.AZURE_TENANT_ID ||
  "cf92019c-152d-42f6-bbcc-0cf96e6b0108";

const REDIRECT_URI = "msauth://com.credentinfotechsolutions.credenthr/wTtRbLRhKADOVd2V4BBgI8Tdnvo=";

const msalConfig = {
  auth: {
    clientId: AZURE_CLIENT_ID,
    authority: `https://login.microsoftonline.com/${AZURE_TENANT_ID}`,
    redirectUri: REDIRECT_URI,
  },
};

let pcaInstance = null;

/**
 * The MSAL client, constructed and initialized once.
 *
 * The instance is only cached once `init()` has resolved. It used to be assigned first and
 * initialized after, so a failed init left a constructed-but-unusable object in the cache — and
 * because the guard below is `if (!pcaInstance)`, every later attempt took the short circuit,
 * returned that object, and failed with "PublicClientApplication is not initialized". The real
 * reason was reported once, on the first attempt, and then hidden behind that message until the
 * app was restarted.
 */
async function getPcaInstance() {
  if (pcaInstance) return pcaInstance;

  const instance = new PublicClientApplication(msalConfig);

  if (typeof instance.init === "function") {
    try {
      await instance.init();
    } catch (error) {
      // Leave the cache empty so the next attempt retries cleanly rather than inheriting a
      // half-built client, and re-throw the cause rather than the symptom.
      pcaInstance = null;
      throw new Error(describeInitFailure(error));
    }
  }

  pcaInstance = instance;
  return pcaInstance;
}

/**
 * Turns an MSAL init failure into something a person can act on.
 *
 * The common one by far is the native module being absent — react-native-msal is not part of
 * Expo Go, so the bridge is null and the message is an unhelpful "property of null".
 */
function describeInitFailure(error) {
  const message = error?.message || String(error);

  if (/of null|of undefined|null is not an object|createPublicClientApplication/i.test(message)) {
    return (
      "Microsoft sign-in is unavailable in this build. react-native-msal is a native module, so it " +
      "needs a development build or a release build — it does not work in Expo Go. Use work email " +
      "to sign in instead."
    );
  }

  return `Microsoft sign-in could not start: ${message}`;
}

// Delegated Graph permissions needed to read the signed-in user's Teams chats and post a 1:1
// message as them. A server holding only a client secret cannot do this — Microsoft Graph does
// not allow application-only tokens to read or send chat messages — so the sender's own consent
// is what makes a wish arrive as a chat from them rather than as a notification from the app.
//
// Chat.ReadWrite alone authorises all four chat calls this app makes: list conversations
// (GET /me/chats), read a thread (GET /chats/{id}/messages), open a 1:1 (POST /chats) and send
// (POST /chats/{id}/messages). Microsoft lists ChatMessage.Send and Chat.Create only as the
// least-privileged alternatives for the last two; both are strict subsets of Chat.ReadWrite,
// which the chat screen needs anyway because neither of them can read.
//
// So they are deliberately NOT requested. Entra issues a token for the whole scope set or none
// at all, which makes every extra scope a way for the request to fail: a scope missing from the
// app registration takes down the ones that were granted alongside it. Asking only for what is
// used means the one permission an admin has to approve is the one that does the work.
const TEAMS_CHAT_SCOPES = ["Chat.ReadWrite", "User.Read"];

// Once consent has been refused, or the tenant has not granted these permissions to the app
// registration, asking again on every wish would be a popup on every tap. One attempt per app
// session is enough; the wish still goes out over the activity feed either way.
let teamsChatConsentDenied = false;

// The Graph access token from the most recent acquisition, so that opening a chat does not make
// a native MSAL round trip per Graph call — listing conversations alone is several.
let cachedChatToken = null; // { accessToken, expiresAt }

/**
 * Whether a failure is Entra saying "these permissions are not granted" rather than anything
 * else. Used to keep sign-in working on a tenant that has not consented to the chat scopes:
 * that must cost the user their chat, not their login.
 *
 * The declined-scope cases matter as much as the consent ones and do not share their wording.
 * When Entra drops a scope rather than refusing outright, MSAL raises MsalDeclinedScopeException
 * on Android and MSALErrorServerDeclinedScopes on iOS, and a scope absent from the registration's
 * required-resource list gives AADSTS65005. None of those contain the word "consent", so leaving
 * them out meant the retry below never ran and a missing chat permission failed the whole
 * Microsoft sign-in.
 */
function isConsentFailure(error) {
  const message = `${error?.message || ""} ${error?.code || ""}`;
  return /consent|invalid_scope|invalid_grant|declined[_ ]?scope|DeclinedScopes|AADSTS65001|AADSTS65005|AADSTS90094|AADSTS70011/i.test(
    message
  );
}

function rememberChatToken(result) {
  if (!result?.accessToken) return;

  // react-native-msal reports expiry as epoch seconds on one platform and milliseconds on the
  // other; anything below ~2001 in milliseconds is really seconds.
  const raw = result.expiresOn;
  let expiresAt = typeof raw === "number" && Number.isFinite(raw) ? (raw < 1e12 ? raw * 1000 : raw) : 0;

  // An absent or already-past expiry is treated as short-lived rather than permanent — MSAL
  // refreshes silently and cheaply, so the cost of re-asking is far lower than serving a token
  // that Graph will reject.
  if (!expiresAt || expiresAt <= Date.now()) expiresAt = Date.now() + 5 * 60 * 1000;

  cachedChatToken = { accessToken: result.accessToken, expiresAt };
}

function freshCachedChatToken() {
  if (!cachedChatToken) return null;
  // A minute of headroom, so a token cannot lapse between this check and the Graph call it feeds.
  if (cachedChatToken.expiresAt - 60_000 <= Date.now()) return null;
  return cachedChatToken.accessToken;
}

/**
 * Triggers MSAL interactive sign-in to authenticate with Microsoft.
 * @returns {Promise<string>} idToken from Microsoft
 */
export async function signInWithMicrosoft() {
  const TIMEOUT_MS = 60000;
  if (__DEV__) { console.log("[MSAL] signInWithMicrosoft: Starting sign-in flow..."); }

  try {
    const pca = await getPcaInstance();
    if (__DEV__) { console.log("[MSAL] PublicClientApplication initialized. Preparing interactive token request..."); }

    let timeoutId = null;
    const timeoutPromise = new Promise((_, reject) => {
      timeoutId = setTimeout(() => {
        if (__DEV__) { console.warn(`[MSAL] acquireToken timed out after ${TIMEOUT_MS / 1000} seconds`); }
        reject(new Error("Sign-in is taking too long, please try again"));
      }, TIMEOUT_MS);
    });

    const acquireTokenPromise = (async () => {
      if (__DEV__) { console.log("[MSAL] Calling pca.acquireToken (opening browser / awaiting post-redirect token callback)..."); }
      const startTime = Date.now();
      const res = await pca.acquireToken({
        scopes: ["User.Read"],
        promptType: 0, // MSALPromptType.SELECT_ACCOUNT
      });
      if (__DEV__) { console.log(`[MSAL] pca.acquireToken resolved in ${Date.now() - startTime}ms. Has result: ${!!res}, Has idToken: ${!!res?.idToken}`); }
      return res;
    })();

    if (__DEV__) { console.log(`[MSAL] Awaiting acquireToken result or ${TIMEOUT_MS / 1000}s hard timeout...`); }
    const result = await Promise.race([acquireTokenPromise, timeoutPromise]);
    if (timeoutId) clearTimeout(timeoutId);

    rememberChatToken(result);

    if (result && result.idToken) {
      if (__DEV__) { console.log("[MSAL] Successfully obtained ID token from Microsoft."); }
      return result.idToken;
    }

    throw new Error("Microsoft Sign-In did not return an ID token.");
  } catch (error) {
    console.error("[MSAL] signInWithMicrosoft failed:", error?.message || error);
    const errorMessage = error?.message || "Microsoft Sign-In failed or was cancelled.";
    throw new Error(errorMessage);
  }
}

/**
 * Whether MSAL is holding a Microsoft account for this device.
 *
 * False after a work-email sign-in, which never touches MSAL. Teams chat is delegated-only, so
 * that case genuinely needs a Microsoft sign-in — the screen says so and offers a button rather
 * than launching a browser at someone who did not ask for one.
 *
 * @returns {Promise<boolean>}
 */
export async function hasMicrosoftAccount() {
  try {
    const pca = await getPcaInstance();
    if (typeof pca.getAccounts !== "function") return false;
    const accounts = await pca.getAccounts();
    return Array.isArray(accounts) && accounts.length > 0;
  } catch {
    return false;
  }
}

/**
 * Interactive consent for Teams chat, on purpose.
 *
 * Only ever called from a control the user pressed, which is the whole point: the browser hand-off
 * is a thing they chose, not something that happened to them on the way to a chat screen.
 *
 * @returns {Promise<boolean>} whether a usable token was obtained.
 */
export async function connectTeamsChat() {
  try {
    const pca = await getPcaInstance();
    const result = await pca.acquireToken({ scopes: TEAMS_CHAT_SCOPES });
    if (result?.accessToken) {
      teamsChatConsentDenied = false;
      rememberChatToken(result);
      return true;
    }
    return false;
  } catch (error) {
    // if (__DEV__) { console.log("[MSAL] Teams chat connect failed:", error?.message); }
    throw new Error(error?.message || "Could not connect Microsoft Teams.");
  }
}

/**
 * A delegated Microsoft Graph access token for reading and sending Teams chat as the signed-in
 * user. Returns null when one cannot be had — an unconfigured tenant, refused consent, no cached
 * account — which is a normal outcome, not an error: the chat screen offers to connect, and the
 * celebration wish falls back to the activity feed.
 *
 * Interactive by request only. It used to default to true, so merely opening the chat screen
 * could throw a signed-in user out to a browser; that hand-off now belongs to
 * {@link connectTeamsChat}, which is only reachable from a button.
 *
 * @param {boolean} allowInteractive Whether a consent prompt may be shown if the silent path fails.
 * @returns {Promise<string|null>} the access token, or null.
 */
export async function acquireTeamsChatToken(allowInteractive = false) {
  const cached = freshCachedChatToken();
  if (cached) return cached;

  try {
    const pca = await getPcaInstance();

    const accounts = typeof pca.getAccounts === "function" ? await pca.getAccounts() : [];
    const account = Array.isArray(accounts) && accounts.length > 0 ? accounts[0] : null;

    if (account && typeof pca.acquireTokenSilent === "function") {
      try {
        // MSALSilentParams takes the whole account object, not its identifier. Passing
        // `accountIdentifier` left `account` undefined, so the silent call could never succeed
        // and every chat action fell through to a fresh interactive sign-in prompt.
        const silent = await pca.acquireTokenSilent({
          scopes: TEAMS_CHAT_SCOPES,
          account,
        });
        if (silent?.accessToken) {
          rememberChatToken(silent);
          return silent.accessToken;
        }
      } catch (silentError) {
        // Expected whenever the cached consent has lapsed. Since sign-in now consents to these
        // scopes up front, reaching here on a Microsoft-signed-in account is the exception.
        // if (__DEV__) { console.log("[MSAL] Silent Teams chat token unavailable:", silentError?.message); }
      }
    }

    if (!allowInteractive || teamsChatConsentDenied) return null;

    const result = await pca.acquireToken({ scopes: TEAMS_CHAT_SCOPES });
    if (result?.accessToken) {
      rememberChatToken(result);
      return result.accessToken;
    }

    teamsChatConsentDenied = true;
    return null;
  } catch (error) {
    // Most often: the app registration has not been granted the chat permissions, or the person
    // declined. Either way, stop asking for this session.
    teamsChatConsentDenied = true;
    // if (__DEV__) { console.log("[MSAL] Teams chat consent not available:", error?.message); }
    return null;
  }
}

/**
 * Silently acquires a fresh Microsoft ID token for the signed-in account, if available.
 * Does not trigger any browser or interactive UI prompt.
 * @returns {Promise<string|null>} Fresh ID token, or null if silent acquisition is not possible.
 */
export async function acquireMicrosoftIdTokenSilent() {
  try {
    const pca = await getPcaInstance();
    const accounts = typeof pca.getAccounts === "function" ? await pca.getAccounts() : [];
    const account = Array.isArray(accounts) && accounts.length > 0 ? accounts[0] : null;

    if (account && typeof pca.acquireTokenSilent === "function") {
      const silent = await pca.acquireTokenSilent({
        scopes: ["User.Read"],
        account,
      });
      if (silent?.idToken) {
        if (__DEV__) { console.log("[MSAL] acquireMicrosoftIdTokenSilent: Successfully acquired fresh ID token silently."); }
        return silent.idToken;
      }
    }
    return null;
  } catch (error) {
    if (__DEV__) { console.log("[MSAL] acquireMicrosoftIdTokenSilent unavailable:", error?.message); }
    return null;
  }
}

/**
 * Removes cached Microsoft accounts from MSAL so the next login presents a clean sign-in state.
 */
export async function signOutFromMicrosoft() {
  teamsChatConsentDenied = false;
  cachedChatToken = null;
  try {
    const pca = await getPcaInstance();
    if (typeof pca.getAccounts === "function" && typeof pca.removeAccount === "function") {
      const accounts = await pca.getAccounts();
      if (Array.isArray(accounts)) {
        for (const account of accounts) {
          await pca.removeAccount(account);
        }
      }
    }
  } catch (error) {
    // if (__DEV__) { console.warn("[MSAL] Sign-Out / Remove Account Error:", error?.message || error); }
  }
}
