using System;
using Runeskald.Core;
using Runeskald.Pure;
using UnityEngine;

namespace Runeskald.UI
{
    /// <summary>
    /// Short ways to tell the player something, the game's own way. Every call is safe on a dedicated server (it does
    /// nothing there) and before the HUD exists. Center and top-left messages sent while the loading screen covers the HUD
    /// (spawning, respawning, teleporting, sleeping) wait until it is gone, and center messages are shown one after another
    /// for 4 seconds each instead of replacing each other.
    /// </summary>
    public static class GameMessages
    {
        private sealed class Pending { public string Text; public Sprite Icon; public int Amount; }

        private static readonly MessagePacer<Pending> Pacer = new MessagePacer<Pending>();

        internal static void Init()
        {
            // Messages waiting for a world that was left are dropped with it.
            Session.Ended += Pacer.Clear;
        }

        /// <summary>A large message in the middle of the screen (like "You feel rested").</summary>
        public static void Center(string text, Sprite icon = null)
        {
            Queue(MessageSlot.Center, text, icon, 0);
        }

        /// <summary>A small message in the top left corner (like picked-up items).</summary>
        public static void TopLeft(string text, Sprite icon = null, int amount = 0)
        {
            Queue(MessageSlot.TopLeft, text, icon, amount);
        }

        private static void Queue(MessageSlot slot, string text, Sprite icon, int amount)
        {
            // No HUD (dedicated server, main menu): nothing to show, as before.
            if (string.IsNullOrEmpty(text) || MessageHud.instance == null) return;
            if (!Pacer.Add(slot, new Pending { Text = text, Icon = icon, Amount = amount }))
                Log.WarnOnce("msg-drop", "More than " + MessagePacer<Pending>.MaxWaiting + " messages waited for the loading screen; the oldest were dropped.");
            Tick();
        }

        /// <summary>Hands waiting messages to the game once the screen is clear (RuneskaldPlugin.Update and each new message).</summary>
        internal static void Tick()
        {
            if (Pacer.WaitingCount == 0) return;
            if (MessageHud.instance == null) { Pacer.Clear(); return; }
            foreach (var due in Pacer.Due(Time.unscaledTime, ScreenClear()))
            {
                var m = due.Value;
                var type = due.Key == MessageSlot.Center ? MessageHud.MessageType.Center : MessageHud.MessageType.TopLeft;
                try { MessageHud.instance.ShowMessage(type, m.Text, m.Amount, m.Icon); }
                catch (Exception e) { Log.WarnOnce("msg-" + type, type + " message failed: " + e.Message); }
            }
        }

        /// <summary>
        /// The player can see messages: a local player exists and the loading screen is gone (Hud.UpdateBlackScreen turns
        /// it off once its fade-out reached zero).
        /// </summary>
        private static bool ScreenClear()
        {
            Hud hud = Hud.instance;
            if (hud == null || Player.m_localPlayer == null) return false;
            return hud.m_loadingScreen == null || !hud.m_loadingScreen.gameObject.activeSelf;
        }

        /// <summary>
        /// Server: a centre message to every player in the world (the game's own broadcast). On single player it shows locally.
        /// </summary>
        public static void ToEveryone(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (!Session.IsServer) { Log.WarnOnce("msg-all", "GameMessages.ToEveryone is for the server; a client shows it only to itself."); Center(text); return; }
            // MessageAll routes the game's own "ShowMessage" call to every player, the local one included.
            if (MessageHud.instance != null)
            {
                try { MessageHud.instance.MessageAll(MessageHud.MessageType.Center, text); }
                catch (Exception e) { Log.WarnOnce("msg-all2", "Message to everyone failed: " + e.Message); }
            }
            else if (ZRoutedRpc.instance != null)
                ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, "ShowMessage", (int)MessageHud.MessageType.Center, text);
        }

        /// <summary>A line in the local chat window, only for this player.</summary>
        public static void Chat(string text)
        {
            if (string.IsNullOrEmpty(text) || global::Chat.instance == null) return;
            try { global::Chat.instance.AddString(text); }
            catch (Exception e) { Log.WarnOnce("msg-chat", "Chat line failed: " + e.Message); }
        }

        /// <summary>A line in the F5 console.</summary>
        public static void Console(string text)
        {
            if (string.IsNullOrEmpty(text) || global::Console.instance == null) return;
            try { global::Console.instance.Print(text); }
            catch (Exception e) { Log.WarnOnce("msg-con", "Console line failed: " + e.Message); }
        }
    }
}
