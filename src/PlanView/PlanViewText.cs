namespace KilnShaper.PlanView;

/// <summary>Localized player-facing strings for Plan View. Every lookup passes a literal key to <see cref="ShaperLocale"/>
/// so <c>LocaleGuardTests</c> verifies every key; the English fallback only activates before shared locale files merge.</summary>
internal static class PlanViewText
{
    public static string KeyToggle() =>
        Text(ShaperLocale.Get("plan.keys.toggle"), "plan.keys.toggle", "Toggle Plan View (overhead camera)");

    public static string KeyPanForward() =>
        Text(ShaperLocale.Get("plan.keys.pan_forward"), "plan.keys.pan_forward", "Plan View: pan forward");

    public static string KeyPanBack() =>
        Text(ShaperLocale.Get("plan.keys.pan_back"), "plan.keys.pan_back", "Plan View: pan backward");

    public static string KeyPanLeft() =>
        Text(ShaperLocale.Get("plan.keys.pan_left"), "plan.keys.pan_left", "Plan View: pan left");

    public static string KeyPanRight() =>
        Text(ShaperLocale.Get("plan.keys.pan_right"), "plan.keys.pan_right", "Plan View: pan right");

    public static string KeyTurnLeft() =>
        Text(ShaperLocale.Get("plan.keys.turn_left"), "plan.keys.turn_left", "Plan View: turn left");

    public static string KeyTurnRight() =>
        Text(ShaperLocale.Get("plan.keys.turn_right"), "plan.keys.turn_right", "Plan View: turn right");

    public static string KeyFocus() =>
        Text(ShaperLocale.Get("plan.keys.focus"), "plan.keys.focus", "Plan View: return to selection");

    public static string KeyZoomIn() =>
        Text(ShaperLocale.Get("plan.keys.zoom_in"), "plan.keys.zoom_in", "Plan View: zoom in");

    public static string KeyZoomOut() =>
        Text(ShaperLocale.Get("plan.keys.zoom_out"), "plan.keys.zoom_out", "Plan View: zoom out");

    public static string BadgeTitle() =>
        Text(ShaperLocale.Get("plan.hud.title"), "plan.hud.title", "Plan View");

    public static string BadgeExit(string key) =>
        Text(ShaperLocale.Get("plan.hud.exit", key), "plan.hud.exit", "Exit ({0})", key);

    public static string BadgeCenter(string key) =>
        Text(ShaperLocale.Get("plan.hud.center", key), "plan.hud.center", "Center ({0})", key);

    public static string BadgeEdgePanOn() =>
        Text(ShaperLocale.Get("plan.hud.edge_pan_on"), "plan.hud.edge_pan_on", "Edge pan: On");

    public static string BadgeEdgePanOff() =>
        Text(ShaperLocale.Get("plan.hud.edge_pan_off"), "plan.hud.edge_pan_off", "Edge pan: Off");

    public static string BadgeHeight(int metres) =>
        Text(ShaperLocale.Get("plan.hud.height", metres), "plan.hud.height", "{0} m", metres);

    public static string HintPan() =>
        Text(ShaperLocale.Get("plan.hints.pan"), "plan.hints.pan", "Pan");

    public static string HintTurn() =>
        Text(ShaperLocale.Get("plan.hints.turn"), "plan.hints.turn", "Turn");

    public static string HintZoom() =>
        Text(ShaperLocale.Get("plan.hints.zoom"), "plan.hints.zoom", "Zoom");

    public static string HintCenter() =>
        Text(ShaperLocale.Get("plan.hints.center"), "plan.hints.center", "Center");

    public static string HintExit() =>
        Text(ShaperLocale.Get("plan.hints.exit"), "plan.hints.exit", "Exit Plan View");

    public static string CursorSurface() =>
        Text(ShaperLocale.Get("plan.cursor.surface"), "plan.cursor.surface", "Surface");

    public static string CursorOutsideFace() =>
        Text(ShaperLocale.Get("plan.cursor.outside_face"), "plan.cursor.outside_face", "Face");

    public static string CursorAir(double metres) =>
        Text(ShaperLocale.Get("plan.cursor.air", Math.Round(metres)), "plan.cursor.air", "Air · {0} m", Math.Round(metres));

    public static string ReasonUnavailable() =>
        Text(ShaperLocale.Get("plan.reasons.unavailable"), "plan.reasons.unavailable", "Terrain unavailable here.");

    public static string ReasonUnavailableIn(string? language) =>
        Text(ShaperLocale.In(language, "plan.reasons.unavailable"), "plan.reasons.unavailable", "Terrain unavailable here.");

    public static string ReasonUnloaded() =>
        Text(ShaperLocale.Get("plan.reasons.unloaded"), "plan.reasons.unloaded", "Terrain isn't loaded here.");

    public static string ReasonUnloadedIn(string? language) =>
        Text(ShaperLocale.In(language, "plan.reasons.unloaded"), "plan.reasons.unloaded", "Terrain isn't loaded here.");

    public static string ReasonQueryBusy() =>
        Text(ShaperLocale.Get("plan.reasons.busy"), "plan.reasons.busy", "Terrain query busy — hold steady.");

    public static string ReasonQueryBusyIn(string? language) =>
        Text(ShaperLocale.In(language, "plan.reasons.busy"), "plan.reasons.busy", "Terrain query busy — hold steady.");

    public static string ReasonOutOfReach(double maxMetres) =>
        Text(ShaperLocale.Get("plan.reasons.out_of_reach", Math.Round(maxMetres)), "plan.reasons.out_of_reach",
            "Out of permitted reach ({0} m max).", Math.Round(maxMetres));

    public static string ReasonOutOfReachIn(string? language, double maxMetres) =>
        Text(ShaperLocale.In(language, "plan.reasons.out_of_reach", Math.Round(maxMetres)), "plan.reasons.out_of_reach",
            "Out of permitted reach ({0} m max).", Math.Round(maxMetres));

    public static string ReasonProtected(string name) =>
        Text(ShaperLocale.Get("plan.reasons.protected", name), "plan.reasons.protected", "Protected: {0}.", name);

    public static string ReasonProtectedIn(string? language, string name) =>
        Text(ShaperLocale.In(language, "plan.reasons.protected", name), "plan.reasons.protected", "Protected: {0}.", name);

    public static string ReasonOutsideViewport() =>
        Text(ShaperLocale.Get("plan.reasons.outside_viewport"), "plan.reasons.outside_viewport", "Cursor is outside the view.");

    public static string ToastEntered(string exitKey) =>
        Text(ShaperLocale.Get("plan.toasts.entered", exitKey), "plan.toasts.entered", "Plan View on — press {0} to exit.", exitKey);

    public static string ToastExited() =>
        Text(ShaperLocale.Get("plan.toasts.exited"), "plan.toasts.exited", "Plan View off — back to crosshair.");

    public static string ToastCameraUnavailable() =>
        Text(ShaperLocale.Get("plan.toasts.camera_unavailable"), "plan.toasts.camera_unavailable", "Plan View needs Kiln's local visual camera on this build.");

    public static string ToastCameraBusy() =>
        Text(ShaperLocale.Get("plan.toasts.camera_busy"), "plan.toasts.camera_busy", "Another camera view is active right now.");

    public static string ToastCameraSuperseded() =>
        Text(ShaperLocale.Get("plan.toasts.camera_superseded"), "plan.toasts.camera_superseded", "Plan View ended because another camera took over.");

    public static string ToastCameraLost() =>
        Text(ShaperLocale.Get("plan.toasts.camera_lost"), "plan.toasts.camera_lost", "Plan View ended because the camera override stopped.");

    public static string ToastNeedsShaperMode() =>
        Text(ShaperLocale.Get("plan.toasts.needs_mode"), "plan.toasts.needs_mode", "Enter Shaper mode first to use Plan View.");

    public static string ToastCentered() =>
        Text(ShaperLocale.Get("plan.toasts.centered"), "plan.toasts.centered", "Plan View centered.");

    public static string OpPlanForwardedIn(string? language, string action) =>
        Text(ShaperLocale.In(language, "plan.ops.forwarded", action), "plan.ops.forwarded", "Plan View: {0}.", action);

    public static string OpPlanBadActionIn(string? language) =>
        Text(ShaperLocale.In(language, "plan.ops.bad_action"), "plan.ops.bad_action", "Use /sh plan [on|off|toggle|center|reset].");

    public static string OpPickBadRayIn(string? language) =>
        Text(ShaperLocale.In(language, "plan.ops.bad_ray"), "plan.ops.bad_ray", "Invalid Plan View cursor ray.");

    private static string Text(string localized, string key, string fallback, params object?[] args) =>
        localized == key ? (args.Length == 0 ? fallback : JsonLocale.Fill(fallback, args)) : localized;
}
