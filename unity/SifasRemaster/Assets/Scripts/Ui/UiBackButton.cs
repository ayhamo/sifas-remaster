// The GlobalMenu common scene's back button (level12, library/ui_probe/preview_back.md 2): only
// Canvas/UnSafeArea/BackButtonSafeArea/BackButton is kept (bottom-left, 120x72, sliced ui_globalmenu_btn_footer_1 +
// ui_globalmenu_icon_back_1); the rest of the global menu has no offline meaning and stays hidden.
// GlobalMenuButtonsController.Setup 0x2262830: click -> TryOnBack (the scene's back action) else SceneManager.BackScene();
// RegisterBackKeyHandler 0x226292C makes Esc / Android back press the same button (the screens' Update handles Esc).
// ProductButton coolTime 0.2 s, group 0 (UiSubmitLock, shared with the screens' buttons). No In/Out animation: UnSafeArea's Animator has no controller and null clips (SetupClip 0x31998C0
// from OnChangeScene 0x22553E0); song select and deck use ViewType Default, InAnimation 0x2264EC8 only SetActive()s the button
// (library/ui_probe/remaining_ui.md B).
using System;
using UnityEngine;
using UnityEngine.UI;

public class UiBackButton : MonoBehaviour
{
    public static UiBackButton Create(Action onClick)
    {
        var screen = UiBuilder.LoadScreen("GlobalMenu");
        if (screen == null) { Debug.LogWarning("[UI] GlobalMenu export missing: no back button"); return null; }
        var canvas = UiBuilder.MakeCanvas("GlobalMenu", 3, screen.O("canvas"), UiCams.Screen);
        var tree = UiBuilder.Build(screen, canvas.transform, false);   // no Animators: the button is shown still (they were disabled before)
        var btn = tree.Find("UnSafeArea/BackButtonSafeArea/BackButton");
        if (btn == null) { Debug.LogWarning("[UI] GlobalMenu: no BackButton node"); Destroy(canvas.gameObject); return null; }
        // keep only the chain root .. BackButton
        for (var t = btn.transform; t != null && t != tree.root.transform; t = t.parent)
            foreach (Transform sib in t.parent) if (sib != t) sib.gameObject.SetActive(false);
        var me = canvas.gameObject.AddComponent<UiBackButton>();
        tree.OnClick("UnSafeArea/BackButtonSafeArea/BackButton", () =>
        {
            if (!UiSubmitLock.TryLock()) return;   // ProductButton colleague {group 0, coolTime 0.2} (GlobalMenu.json): the shared lock
            onClick();
        });
        return me;
    }
}
