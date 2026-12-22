namespace KilnShaper.PlanView;

/// <summary>What a player reads in Plan View. Every lookup passes a literal key to <see cref="ShaperLocale"/>, so
/// <c>LocaleGuardTests</c> sees it.</summary>
internal static class PlanViewText
{
    public static string KeyToggle() => ShaperLocale.Get("plan.keys.toggle");

    public static string KeyPanForward() => ShaperLocale.Get("plan.keys.pan_forward");

    public static string KeyPanBack() => ShaperLocale.Get("plan.keys.pan_back");

    public static string KeyPanLeft() => ShaperLocale.Get("plan.keys.pan_left");

    public static string KeyPanRight() => ShaperLocale.Get("plan.keys.pan_right");

    public static string KeyTurnLeft() => ShaperLocale.Get("plan.keys.turn_left");

    public static string KeyTurnRight() => ShaperLocale.Get("plan.keys.turn_right");

    public static string KeyFocus() => ShaperLocale.Get("plan.keys.focus");

    public static string KeyZoomIn() => ShaperLocale.Get("plan.keys.zoom_in");

    public static string KeyZoomOut() => ShaperLocale.Get("plan.keys.zoom_out");

    public static string BadgeTitle() => ShaperLocale.Get("plan.hud.title");

    public static string BadgeExit(string key) => ShaperLocale.Get("plan.hud.exit", key);

    public static string BadgeCenter(string key) => ShaperLocale.Get("plan.hud.center", key);

    public static string BadgeEdgePanOn() => ShaperLocale.Get("plan.hud.edge_pan_on");

    public static string BadgeEdgePanOff() => ShaperLocale.Get("plan.hud.edge_pan_off");

    public static string BadgeHeight(int metres) => ShaperLocale.Get("plan.hud.height", metres);

    public static string HintPan() => ShaperLocale.Get("plan.hints.pan");

    public static string HintTurn() => ShaperLocale.Get("plan.hints.turn");

    public static string HintZoom() => ShaperLocale.Get("plan.hints.zoom");

    public static string HintCenter() => ShaperLocale.Get("plan.hints.center");

    public static string HintExit() => ShaperLocale.Get("plan.hints.exit");

    public static string CursorSurface() => ShaperLocale.Get("plan.cursor.surface");

    public static string CursorOutsideFace() => ShaperLocale.Get("plan.cursor.outside_face");

    public static string CursorAir(double metres) => ShaperLocale.Get("plan.cursor.air", Math.Round(metres));

    public static string ReasonUnavailable() => ShaperLocale.Get("plan.reasons.unavailable");

    public static string ReasonUnavailableIn(string? language) => ShaperLocale.In(language, "plan.reasons.unavailable");

    public static string ReasonUnloaded() => ShaperLocale.Get("plan.reasons.unloaded");

    public static string ReasonUnloadedIn(string? language) => ShaperLocale.In(language, "plan.reasons.unloaded");

    public static string ReasonQueryBusy() => ShaperLocale.Get("plan.reasons.busy");

    public static string ReasonQueryBusyIn(string? language) => ShaperLocale.In(language, "plan.reasons.busy");

    public static string ReasonOutOfReach(double maxMetres) => ShaperLocale.Get("plan.reasons.out_of_reach", Math.Round(maxMetres));

    public static string ReasonOutOfReachIn(string? language, double maxMetres) => ShaperLocale.In(language, "plan.reasons.out_of_reach", Math.Round(maxMetres));

    public static string ReasonProtected(string name) => ShaperLocale.Get("plan.reasons.protected", name);

    public static string ReasonProtectedIn(string? language, string name) => ShaperLocale.In(language, "plan.reasons.protected", name);

    public static string ReasonOutsideViewport() => ShaperLocale.Get("plan.reasons.outside_viewport");

    public static string ToastEntered(string exitKey) => ShaperLocale.Get("plan.toasts.entered", exitKey);

    public static string ToastExited() => ShaperLocale.Get("plan.toasts.exited");

    public static string ToastCameraUnavailable() => ShaperLocale.Get("plan.toasts.camera_unavailable");

    public static string ToastCameraBusy() => ShaperLocale.Get("plan.toasts.camera_busy");

    public static string ToastCameraSuperseded() => ShaperLocale.Get("plan.toasts.camera_superseded");

    public static string ToastCameraLost() => ShaperLocale.Get("plan.toasts.camera_lost");

    public static string ToastNeedsShaperMode() => ShaperLocale.Get("plan.toasts.needs_mode");

    public static string ToastCentered() => ShaperLocale.Get("plan.toasts.centered");

    public static string OpPlanForwardedIn(string? language, string action) => ShaperLocale.In(language, "plan.ops.forwarded", action);

    public static string OpPlanBadActionIn(string? language) => ShaperLocale.In(language, "plan.ops.bad_action");

    public static string OpPickBadRayIn(string? language) => ShaperLocale.In(language, "plan.ops.bad_ray");
}
