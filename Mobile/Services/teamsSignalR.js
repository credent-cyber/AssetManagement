import * as signalR from "@microsoft/signalr";
import { API_BASE_URL } from "../src/config";

const ASSET_MGMT_BASE_URL = API_BASE_URL.endsWith("/api") ? API_BASE_URL.slice(0, -4) : API_BASE_URL;
const HUB_URL = `${ASSET_MGMT_BASE_URL}/teamsChatHub`;

class TeamsSignalRService {
  constructor() {
    this.connection = null;
    this.currentChatId = null;
    this.messageListeners = [];
    this.reconnectListeners = [];
  }

  async start() {
    if (this.connection && this.connection.state !== signalR.HubConnectionState.Disconnected) {
      return;
    }

    try {
      this.connection = new signalR.HubConnectionBuilder()
        .withUrl(HUB_URL, {
          skipNegotiation: false,
          transport: signalR.HttpTransportType.WebSockets | signalR.HttpTransportType.LongPolling,
        })
        .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
        .configureLogging(signalR.LogLevel.Warning)
        .build();

      this.connection.on("ReceiveChatMessage", (payload) => {
        // if (__DEV__) {
        //   console.log("[teamsSignalR] Raw Push Message Payload received:", JSON.stringify(payload));
        // }
        this.messageListeners.forEach((fn) => {
          try { fn(payload); } catch (e) { /* console.warn("[teamsSignalR] Listener error:", e); */ }
        });
      });

      this.connection.onreconnected(async (connectionId) => {
        if (this.currentChatId) {
          await this.joinChat(this.currentChatId);
        }
        this.reconnectListeners.forEach((fn) => {
          try { fn(connectionId); } catch (e) { /* console.warn("[teamsSignalR] Reconnect listener error:", e); */ }
        });
      });

      await this.connection.start();
    } catch (e) {
      // if (__DEV__) console.warn("[teamsSignalR] Connection start failed:", e?.message);
    }
  }

  async stop() {
    if (this.connection) {
      try {
        await this.connection.stop();
      } catch (e) {
        // Silent stop error
      }
      this.connection = null;
    }
    this.currentChatId = null;
  }

  async joinChat(chatId) {
    if (!chatId) return;
    this.currentChatId = chatId;
    if (this.connection && this.connection.state === signalR.HubConnectionState.Connected) {
      try {
        await this.connection.invoke("JoinChat", chatId);
      } catch (e) {
        // if (__DEV__) console.warn("[teamsSignalR] JoinChat failed:", e?.message);
      }
    }
  }

  async leaveChat(chatId) {
    if (this.connection && this.connection.state === signalR.HubConnectionState.Connected && chatId) {
      try {
        await this.connection.invoke("LeaveChat", chatId);
      } catch (e) {
        // Silent leave error
      }
    }
    if (this.currentChatId === chatId) {
      this.currentChatId = null;
    }
  }

  onReceiveMessage(callback) {
    this.messageListeners.push(callback);
    return () => {
      this.messageListeners = this.messageListeners.filter((fn) => fn !== callback);
    };
  }

  onReconnected(callback) {
    this.reconnectListeners.push(callback);
    return () => {
      this.reconnectListeners = this.reconnectListeners.filter((fn) => fn !== callback);
    };
  }
}

export const teamsSignalR = new TeamsSignalRService();
