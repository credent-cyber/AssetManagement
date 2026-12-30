# Microsoft Teams delivery (chat and celebration wishes)

Birthday and work-anniversary wishes, and the daily automated greeting, can reach people inside
Microsoft Teams. This describes what Graph actually permits, which is the thing that decides how
the feature is built.

## The constraint that shapes everything

**Microsoft Graph does not let an application post a Teams chat message.** `POST
/chats/{id}/messages` supports delegated permissions only — `ChatMessage.Send`, `Chat.ReadWrite` —
and application permissions are accepted solely for the Teams *migration* APIs. A server holding a
client id and secret cannot send a chat however many permissions it is granted.

That is why there are two routes and they are not interchangeable:

| Route | Auth | Where it lands | Who can use it |
| --- | --- | --- | --- |
| 1:1 chat message | **Delegated** — a token for the signed-in sender | The recipient's Teams chat list, from that colleague | The mobile app, when the sender consents |
| Activity notification | **Application** — the server's own credentials | The recipient's Teams Activity feed, from the app | Anything server-side, including the nightly greeting job |

A wish takes the first route when the app could get the sender's token, and falls back to the
second. `ExternalUsersController.SendWish` reports which one carried it in the `channel` field, so
the app can say "sent as a Teams chat" rather than guessing.

The nightly greeting job (`AnnouncementNotifier.SendGreetingsAsync`) has no signed-in user by
definition and always uses the activity feed.

## Setting up the activity-feed route

This is the one that needs configuration. Without it, wishes still record in the app and notify
in-app; only the Teams delivery is missing.

1. **Grant the application permission.** In the Entra app registration used for Graph (the same
   Tenant ID / Client ID / secret as SharePoint and mail, set under **Integrations**), add the
   `TeamsActivity.Send` *application* permission and grant admin consent. Add
   `TeamsAppInstallation.ReadWriteForUser.All` too if you want the app installed for recipients
   automatically.
2. **Publish a Teams app** to the organisation's app catalog. Graph will only deliver an activity
   notification through an app the recipient has installed, so this is not optional for this route.
   A minimal manifest with a personal scope is enough — no bot, no tab.
3. **Copy its catalog id** into **Integrations → Microsoft Teams → Teams app catalog ID**. This is
   the id from `appCatalogs/teamsApps`, not the manifest's own `id`.
4. **Check it.** The same panel has *Check Teams delivery*: enter a work email and it resolves the
   person and reports whether the app is installed for them. It sends nothing.

Notifications use the built-in `systemDefault` activity type, so the manifest does not have to
declare an activity type per occasion.

## Setting up the chat route

Nothing is needed server-side — the sender's own token does the work. What is needed is that the
**mobile app's Entra registration carries the delegated `Chat.ReadWrite` permission**, so MSAL can
obtain a token for it.

`Mobile/Services/msal.js` asks silently first and prompts for consent at most once per app session.
If the permissions are not granted, or the person declines, `acquireTeamsChatToken` returns null and
the wish goes over the activity feed instead. Declining is not an error state.

## Chat inside the app

`Mobile/Components/Chat.js` is a conversation list and thread view backed by
`Mobile/Services/teamsChat.js`, which calls Microsoft Graph **directly from the device**:

| What | Endpoint |
| --- | --- |
| List conversations | `GET /me/chats?$expand=members` |
| Read a thread | `GET /chats/{id}/messages` |
| Send | `POST /chats/{id}/messages` |
| Start a 1:1 | `POST /chats` (idempotent — returns the existing thread) |

It does not go through the Asset Management server, and that is deliberate. Every one of those
endpoints is delegated-only, so the call has to carry the signed-in person's own token. Relaying
that token through our backend would add a hop and somewhere for it to rest, and buy nothing.

**Delegated permissions required** on the mobile app's Entra registration: `Chat.ReadWrite` and
`User.Read`. That is the whole list.

`Chat.ReadWrite` alone authorises all four chat calls — list conversations, read a thread, open a
1:1, and send. Microsoft names `Chat.Create` and `ChatMessage.Send` as the least-privileged
alternatives for the last two, but both are strict subsets of `Chat.ReadWrite` and neither permits
reading, which the chat screen has to do. Requesting them as well would be asking an admin to
approve permissions no call uses — and because Entra issues a token for the entire scope set or
none at all, an extra scope missing from the registration would take `Chat.ReadWrite` down with it.

Reached from **Home → Chat** for the list, or the chat icon on anyone's card in Reporting
Structure, which opens straight into the conversation with that person.

Like SSO, this needs a development or release build — `react-native-msal` is native and absent from
Expo Go, so in Expo Go the screen explains that rather than showing an empty list.

## Opening a chat directly

The contact buttons on the Reporting Structure screen do not use Graph at all. They are deep links —
`https://teams.microsoft.com/l/chat/0/0?users={email}` for Teams, plus `tel:` and `mailto:` — which
hand off to the installed app. They work regardless of how any of the above is configured.

## What happens when it is not configured

Nothing breaks. Every failure path returns a message naming the actual obstacle rather than throwing:

- No Graph credentials → "Microsoft Graph is not configured on the server."
- Teams switched off in Integrations → says so.
- No Teams app id → names the app id and the `TeamsActivity.Send` permission.
- Recipient not in the directory → says which address failed to resolve.

The wish itself is recorded in `CelebrationWish` and delivered in-app **before** any Teams attempt,
so a Teams failure never loses a wish. `TeamsDeliveryTests` covers these paths.
