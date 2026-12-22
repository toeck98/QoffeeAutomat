namespace QoffeeAutomat.Contracts.Config;

/// <summary>
/// The geometry of monitors in a display profile (PLAN.md S06, S11, D-054, T727). A monitor that is turned by 90° or 270° stands upright,
/// but Windows reports the mode of some rotated monitors in the orientation of the panel (the turned DELL AW2518HF of a real setup reads
/// 1920×1080 at 270°) and of others in the orientation of the desktop (1080×1920 at 270°). The saved width and height are never rewritten,
/// so existing profiles keep working; the layout (preview, overlap checks) uses <see cref="Footprint"/> and the comparison with the live
/// topology uses <see cref="DimensionsMatch"/>.
/// </summary>
public static class DisplayGeometry
{
    /// <summary>The width and height that a monitor covers on the desktop.</summary>
    /// <remarks>
    /// For 90° and 270° the footprint is upright (the larger side is the height), whichever way the size was saved. Known limit: a panel
    /// that is built upright (taller than wide when not rotated) and turned by 90° or 270° lies on its side on the desktop, but a saved
    /// size that is already taller than wide cannot be told apart from the desktop orientation, so it is taken as it is.
    /// </remarks>
    /// <param name="width">The saved width.</param>
    /// <param name="height">The saved height.</param>
    /// <param name="rotation">The rotation in degrees.</param>
    /// <returns>The footprint; upright for 90° and 270° when the saved size is wider than tall, otherwise the saved size.</returns>
    public static (int Width, int Height) Footprint(int width, int height, int rotation)
    {
        return rotation is 90 or 270 && width > height ? (height, width) : (width, height);
    }

    /// <summary>Compares the size of a live monitor with the size that a profile wants.</summary>
    /// <remarks>
    /// For 90° and 270° the size matches in the orientation of the panel and in that of the desktop, because the Windows driver may report
    /// either. For 0° and 180° only the exact size matches. The rotation itself is compared by the caller and stays exact.
    /// </remarks>
    /// <param name="actualWidth">The live width.</param>
    /// <param name="actualHeight">The live height.</param>
    /// <param name="wantedWidth">The width that the profile wants.</param>
    /// <param name="wantedHeight">The height that the profile wants.</param>
    /// <param name="rotation">The rotation in degrees that the profile wants.</param>
    /// <returns>True when the size matches.</returns>
    public static bool DimensionsMatch(int actualWidth, int actualHeight, int wantedWidth, int wantedHeight, int rotation)
    {
        if (actualWidth == wantedWidth && actualHeight == wantedHeight)
        {
            return true;
        }

        return rotation is 90 or 270 && actualWidth == wantedHeight && actualHeight == wantedWidth;
    }
}
