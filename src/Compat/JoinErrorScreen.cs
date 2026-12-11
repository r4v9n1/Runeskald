using System;
using Runeskald.Core;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Runeskald.Compat
{
    /// <summary>
    /// The "Copy list" button on the main menu's connect-error panel. It is a copy of the panel's own OK button,
    /// placed right above it, and is shown only for a refused join that has a report; other errors look exactly as before.
    /// </summary>
    internal static class JoinErrorScreen
    {
        private const string ButtonName = "Runeskald.CopyList";
        private const string OkMethod = "OnConnectionFailedOk";
        private const string CopyLabel = "Copy list";
        private const string CopiedLabel = "Copied";

        /// <summary>Shows the button when <paramref name="show"/>, creating it the first time; hides it otherwise.</summary>
        internal static void Update(FejdStartup screen, bool show)
        {
            if (screen == null || screen.m_connectionFailedPanel == null) return;
            var panel = screen.m_connectionFailedPanel;
            Button existing = Find(panel);
            if (!show)
            {
                if (existing != null) existing.gameObject.SetActive(false);
                return;
            }
            if (existing == null) existing = Create(panel);
            if (existing == null) return;
            SetLabel(existing, CopyLabel);
            existing.gameObject.SetActive(true);
        }

        private static Button Find(GameObject panel)
        {
            foreach (var b in panel.GetComponentsInChildren<Button>(true))
                if (b != null && b.gameObject.name == ButtonName) return b;
            return null;
        }

        /// <summary>The OK button: the one wired to FejdStartup.OnConnectionFailedOk, else the panel's only button.</summary>
        private static Button FindOk(GameObject panel)
        {
            var buttons = panel.GetComponentsInChildren<Button>(true);
            foreach (var b in buttons)
            {
                if (b == null || b.onClick == null) continue;
                for (int i = 0; i < b.onClick.GetPersistentEventCount(); i++)
                    if (b.onClick.GetPersistentMethodName(i) == OkMethod) return b;
            }
            Button only = null;
            int count = 0;
            foreach (var b in buttons) if (b != null && b.gameObject.name != ButtonName) { only = b; count++; }
            return count == 1 ? only : null;
        }

        private static Button Create(GameObject panel)
        {
            var ok = FindOk(panel);
            if (ok == null)
            {
                Log.WarnOnce("copy-button", "Copy list button not created: the connect-error panel's OK button was not found (the game changed). The list is in the log.");
                return null;
            }
            var go = UnityEngine.Object.Instantiate(ok.gameObject, ok.transform.parent, false);
            go.name = ButtonName;
            foreach (var pad in go.GetComponentsInChildren<UIGamePad>(true)) UnityEngine.Object.Destroy(pad); // the gamepad keeps pressing OK
            foreach (var loc in go.GetComponentsInChildren<Localize>(true)) UnityEngine.Object.Destroy(loc); // would put "OK" back on the label
            var button = go.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent(); // drops the copied OK listener
            button.onClick.AddListener(() => OnClick(button));
            button.interactable = true;
            // A layout group on the panel would move the copy back into the row; it is placed by hand instead.
            var layout = go.GetComponent<LayoutElement>();
            if (layout == null) layout = go.AddComponent<LayoutElement>();
            layout.ignoreLayout = true;
            var okRect = ok.transform as RectTransform;
            var rect = go.transform as RectTransform;
            if (okRect != null && rect != null)
                rect.anchoredPosition = okRect.anchoredPosition + new Vector2(0f, okRect.rect.height + 8f);
            return button;
        }

        private static void OnClick(Button button)
        {
            try
            {
                if (ModCompat.CopyLastRefusal() && button != null) SetLabel(button, CopiedLabel);
            }
            catch (Exception e) { Log.Error("Copy list failed: " + e); }
        }

        private static void SetLabel(Button button, string text)
        {
            var label = button.GetComponentInChildren<TMP_Text>(true);
            if (label != null) label.text = text;
        }
    }
}
