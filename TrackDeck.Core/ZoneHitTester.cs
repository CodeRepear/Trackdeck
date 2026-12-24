namespace TrackDeck.Core;

public static class ZoneHitTester
{
    /// <summary>
    /// Returns all zones containing normalized coordinate (x, y), ordered by Priority descending
    /// with stable config order for ties.
    /// </summary>
    public static IReadOnlyList<ZoneConfig> HitTest(IReadOnlyList<ZoneConfig> zones, double x, double y)
    {
        List<(ZoneConfig Zone, int Index)>? matches = null;
        for (int i = 0; i < zones.Count; i++)
        {
            var z = zones[i];
            if (z.Rect.Contains(x, y))
            {
                matches ??= [];
                matches.Add((z, i));
            }
        }

        if (matches is null)
            return [];

        if (matches.Count == 1)
            return [matches[0].Zone];

        matches.Sort((a, b) =>
        {
            int cmp = b.Zone.Priority.CompareTo(a.Zone.Priority);
            return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
        });

        var result = new ZoneConfig[matches.Count];
        for (int i = 0; i < matches.Count; i++)
            result[i] = matches[i].Zone;
        return result;
    }

    /// <summary>
    /// True when candidate overlapping zones include slide zones on both axes,
    /// requiring the first 3 mm of movement to disambiguate.
    /// </summary>
    public static bool RequiresAxisDisambiguation(IReadOnlyList<ZoneConfig> candidates)
    {
        bool hasVertical = false;
        bool hasHorizontal = false;
        foreach (var z in candidates)
        {
            if (z.Trigger != ZoneTrigger.Slide)
                continue;
            if (z.Axis == SlideAxis.Vertical)
                hasVertical = true;
            else if (z.Axis == SlideAxis.Horizontal)
                hasHorizontal = true;
        }
        return hasVertical && hasHorizontal;
    }

    /// <summary>
    /// Given overlapping candidate zones and an observed initial movement vector in mm,
    /// selects the highest-priority slide zone whose axis matches the dominant movement direction.
    /// </summary>
    public static ZoneConfig? SelectSlideByAxis(IReadOnlyList<ZoneConfig> candidates, double dxMm, double dyMm)
    {
        var preferredAxis = Math.Abs(dyMm) >= Math.Abs(dxMm)
            ? SlideAxis.Vertical
            : SlideAxis.Horizontal;

        foreach (var z in candidates)
        {
            if (z.Trigger == ZoneTrigger.Slide && z.Axis == preferredAxis)
                return z;
        }

        return null;
    }
}
