using NAudio.CoreAudioApi;

namespace TrackDeck.Windows.Actions;

public sealed class VolumeAction(int deltaPercent) : IAction
{
    public ActionResult Execute()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            var endpoint = device.AudioEndpointVolume;

            float current = endpoint.MasterVolumeLevelScalar;
            float next = Math.Clamp(current + deltaPercent / 100f, 0f, 1f);
            endpoint.MasterVolumeLevelScalar = next;

            if (deltaPercent > 0 && endpoint.Mute)
                endpoint.Mute = false;

            int percent = (int)Math.Round(next * 100f);
            return new ActionResult(true, $"Volume {percent}%", Kind: "volume", Percent: percent);
        }
        catch (Exception ex)
        {
            return new ActionResult(false, $"Volume unavailable: {ex.Message}", Kind: "error");
        }
    }
}
