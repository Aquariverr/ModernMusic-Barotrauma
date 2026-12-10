using System;
using System.Collections.Generic;
using System.Linq;
using Barotrauma;
using Microsoft.Xna.Framework.Input;

namespace ModernMusic;

public sealed partial class PlayerUI
{
    private sealed class QueueSelection
    {
        internal readonly HashSet<string> Keys = new(StringComparer.Ordinal);
        internal bool Active { get; private set; }
        private string anchor;

        internal void ToggleMode()
        {
            if (Active) Clear();
            else Active = true;
        }

        internal void Clear()
        {
            Active = false;
            anchor = null;
            Keys.Clear();
        }

        internal bool Click(IReadOnlyList<MusicTrack> tracks, int index)
        {
            string key = tracks[index].Key;
            bool range = PlayerInput.IsShiftDown();
            if (!Active && !range && !QueueSelectionModifier)
            {
                anchor = key;
                return false;
            }
            Active = true;
            if (range && anchor != null)
            {
                for (int i = 0; i < tracks.Count; i++)
                {
                    if (tracks[i].Key != anchor) continue;
                    for (int n = Math.Min(i, index); n <= Math.Max(i, index); n++)
                        Keys.Add(tracks[n].Key);
                    return true;
                }
            }
            if (!Keys.Add(key)) Keys.Remove(key);
            anchor = key;
            return true;
        }

        internal void SelectAll(IEnumerable<MusicTrack> tracks)
        {
            Active = true;
            Keys.UnionWith(tracks.Select(track => track.Key));
        }
    }

    private static bool QueueSelectionModifier => PlayerInput.IsCtrlDown() ||
        PlayerInput.GetKeyboardState.IsKeyDown(Keys.LeftWindows) || PlayerInput.GetKeyboardState.IsKeyDown(Keys.RightWindows);

    private readonly QueueSelection personalSelection = new(), roomSelection = new();
    private PersonalQueue selectionQueue;
    private GUIComponent queueConfirmation;

    private bool ExitQueueSelection()
    {
        var selection = tab == 2 && RoomsClient.Joined ? roomSelection : visibleQueue != null ? personalSelection : null;
        if (selection?.Active != true) return false;
        selection.Clear();
        refresh = true;
        return true;
    }

    private void ShowQueueConfirmation(string title, string queueName, int trackCount, Action confirmed)
    {
        CloseSearchOverlay();
        CloseQueueConfirmation();
        if (window == null) return;
        var overlay = queueConfirmation = Surface(Rect(window, 0, 0, 1, 1), "scrim");
        NativeHit(Rect(overlay, 0, 0, 1, 1), () => CloseQueueConfirmation());
        var card = Surface(Rect(overlay, .19f, .32f, .62f, .36f), "panel");
        TextAt(card, .06f, .08f, .88f, .24f, title, large: true);
        TextAt(card, .06f, .32f, .88f, .16f, "「" + queueName + "」");
        TextAt(card, .06f, .49f, .88f, .14f, $"将移除 {trackCount} 首歌曲。", "muted");
        Button(card, .39f, .70f, .25f, .22f, "取消", () => CloseQueueConfirmation());
        IconButton(card, .68f, .70f, .26f, .22f, "check", "确认", () =>
        {
            if (queueConfirmation != overlay) return;
            CloseQueueConfirmation();
            confirmed();
        }, style: "primary");
    }

    private bool CloseQueueConfirmation()
    {
        if (queueConfirmation == null) return false;
        Detach(queueConfirmation);
        queueConfirmation = null;
        return true;
    }

    private void ShowTrackMenu(GUIComponent anchor, QueueSelection selection, params (string Label, Action Run)[] actions)
    {
        var labels = new[] { selection.Active ? "退出多选" : "多选" }.Concat(actions.Select(action => action.Label)).ToArray();
        ShowChoices(anchor, labels, -1, index =>
        {
            if (index != 0) { actions[index - 1].Run(); return; }
            selection.ToggleMode();
            refresh = true;
        });
    }

    private bool HandleRoomQueueKeys()
    {
        if (tab != 2 || roomQueueList == null) return false;
        if (QueueSelectionModifier && PlayerInput.KeyHit(Keys.A))
        {
            roomSelection.SelectAll(RoomsClient.Queue);
            refresh = true;
        }
        else if (roomSelection.Active && PlayerInput.KeyHit(Keys.Delete))
            ConfirmRoomRemoval(false);
        return true;
    }
}
