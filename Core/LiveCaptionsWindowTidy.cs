// DCA forwards the user's collapse action; the independent translator owns Windows caption UI.
internal static class LiveCaptionsWindowTidy
{
    internal static bool TryCollapseNow(out string detail)
    {
        return CaptionBridgeClient.Command("collapse_native", null, false, out detail);
    }
}
