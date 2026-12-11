namespace WhipCursor;

/// <summary>
/// Hides the real mouse pointer system-wide by swapping every standard system cursor
/// for a fully transparent one. Restoring reloads the user's own cursor scheme.
/// The change is not persisted: it lasts until <see cref="Restore"/>, logoff, or the watchdog restores it.
/// </summary>
internal static class CursorHider
{
    // OCR_NORMAL, IBEAM, WAIT, CROSS, UP, SIZENWSE, SIZENESW, SIZEWE, SIZENS, SIZEALL, NO, HAND, APPSTARTING, HELP, PIN, PERSON
    static readonly uint[] CursorIds =
    {
        32512, 32513, 32514, 32515, 32516, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650, 32651, 32671, 32672,
    };

    public static bool IsHidden { get; private set; }

    public static void Hide()
    {
        var andMask = new byte[128];
        var xorMask = new byte[128];
        Array.Fill(andMask, (byte)0xFF); // AND=1, XOR=0 -> screen pixel unchanged (transparent)
        foreach (var id in CursorIds)
        {
            // SetSystemCursor takes ownership of (and destroys) the handle, so each id gets its own copy.
            var blank = Native.CreateCursor(IntPtr.Zero, 0, 0, 32, 32, andMask, xorMask);
            if (blank == IntPtr.Zero) continue;
            if (!Native.SetSystemCursor(blank, id)) Native.DestroyCursor(blank);
        }
        IsHidden = true;
    }

    public static void Restore()
    {
        Native.SystemParametersInfo(Native.SPI_SETCURSORS, 0, IntPtr.Zero, 0);
        IsHidden = false;
    }
}
