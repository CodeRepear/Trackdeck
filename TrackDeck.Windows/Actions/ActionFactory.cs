using TrackDeck.Core;

namespace TrackDeck.Windows.Actions;

public static class ActionFactory
{
    public static IAction? Create(ActionConfig? config)
    {
        if (config is null || string.IsNullOrWhiteSpace(config.Type))
            return null;

        return config.Type.Trim().ToLowerInvariant() switch
        {
            "volume" => new VolumeAction(config.Delta ?? 3),
            "brightness" => new BrightnessAction(config.Delta ?? 5),
            "launch" => new LaunchAction(config.Target ?? string.Empty, config.Arguments, config.MaximizeIfRunning),
            "keys" => new KeysAction(config.Chord ?? string.Empty),
            "media" => new MediaAction(config.Command ?? "play_pause"),
            "none" => null,
            _ => null
        };
    }
}
