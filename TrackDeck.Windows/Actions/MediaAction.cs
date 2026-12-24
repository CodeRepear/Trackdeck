namespace TrackDeck.Windows.Actions;

public sealed class MediaAction(string command) : IAction
{
    public const ushort VK_MEDIA_NEXT_TRACK = 0xB0;
    public const ushort VK_MEDIA_PREV_TRACK = 0xB1;
    public const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;

    public ActionResult Execute()
    {
        return command.Trim().ToLowerInvariant() switch
        {
            "play_pause" or "playpause" or "play" or "pause" =>
                KeysAction.SendSingleVirtualKey(VK_MEDIA_PLAY_PAUSE, "Play/Pause", kind: "media"),
            "next" =>
                KeysAction.SendSingleVirtualKey(VK_MEDIA_NEXT_TRACK, "Next Track", kind: "media"),
            "previous" or "prev" =>
                KeysAction.SendSingleVirtualKey(VK_MEDIA_PREV_TRACK, "Previous Track", kind: "media"),
            _ => new ActionResult(false, $"Unknown media command: {command}", Kind: "error")
        };
    }
}
