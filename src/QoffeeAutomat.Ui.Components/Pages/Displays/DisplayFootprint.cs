namespace QoffeeAutomat.Ui.Components.Pages.Displays;

/// <summary>
/// The area that a monitor covers on the desktop (PLAN.md S11, D-054, T727). A monitor that is turned by 90° or 270° stands upright, but
/// Windows reports the mode of some rotated monitors in the orientation of the panel (the turned DELL AW2518HF of a real setup reads
/// 1920×1080 at 270°). The footprint of a rotated monitor is therefore always the upright one, whichever way its size was saved; the saved
/// width and height stay untouched, so existing profiles keep matching the live topology.
/// </summary>
public static class DisplayFootprint
{
    /// <summary>The width and height that a monitor covers on the desktop.</summary>
    /// <param name="width">The saved width.</param>
    /// <param name="height">The saved height.</param>
    /// <param name="rotation">The rotation in degrees.</param>
    /// <returns>The footprint; upright for 90° and 270°.</returns>
    public static (int Width, int Height) Of(int width, int height, int rotation)
    {
        return rotation is 90 or 270 && width > height ? (height, width) : (width, height);
    }
}
