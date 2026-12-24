namespace TrackDeck.Windows.Actions;

public readonly record struct ActionResult(
    bool Success,
    string Message,
    string Kind = "action",
    double? Percent = null,
    bool SuppressHud = false);

public interface IAction
{
    ActionResult Execute();
}

/// <summary>
/// Wraps an action so its success feedback does not trigger the floating HUD pill
/// (used for screenshot chords after hiding the overlay).
/// </summary>
public sealed class SilentAction(IAction inner) : IAction
{
    public ActionResult Execute()
    {
        var r = inner.Execute();
        return r with { SuppressHud = r.Success };
    }
}
